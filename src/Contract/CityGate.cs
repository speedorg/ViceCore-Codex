using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;

namespace Vice;

public sealed record CityRule(long BanUntil = 0, Guid? Deletion = null, bool Gone = false);

public sealed record CityState(Guid City, long Epoch, long Cursor, long Time,
    ImmutableDictionary<Guid, CityRule> Rules)
{
    public long TrustedTime { get; init; } = Time;
}

public sealed class CityGate
{
    static readonly CityRule Empty = new();
    readonly Lock sync = new();
    readonly string cityKey;
    readonly ECDsa passKey, newsKey;
    readonly TimeProvider clock;
    CityState state;
    long since, anchor, trusted, askedAt;
    string? ask;

    public CityGate(Guid city, string cityKey, ECDsa passKey, ECDsa newsKey,
        CityState? saved = null, TimeProvider? clock = null)
    {
        using var validated = Signed.Public(cityKey);
        this.cityKey = cityKey;
        this.passKey = passKey;
        this.newsKey = newsKey;
        this.clock = clock ?? TimeProvider.System;
        state = saved ?? new(city, 0, 0, 0, ImmutableDictionary<Guid, CityRule>.Empty);
        if (state.City != city || state.Rules is null || state.Cursor < 0 || state.Epoch < 0 ||
            state.TrustedTime < 0 || state.TrustedTime > state.Time)
            throw new FormatException("bad-state");
        trusted = state.TrustedTime;
        anchor = Math.Max(state.Time, this.clock.GetUtcNow().ToUnixTimeSeconds());
        since = this.clock.GetTimestamp();
    }

    long Elapsed(long timestamp) => clock.GetElapsedTime(since, timestamp).Ticks / TimeSpan.TicksPerSecond;
    long TrustedAt(long age) => trusted == 0 ? 0 : trusted + age;
    long Now => anchor + Elapsed(clock.GetTimestamp());
    static string Nonce() => Convert.ToHexString(RandomNumberGenerator.GetBytes(32));

    public CityState Snapshot()
    {
        lock (sync)
        {
            var age = Elapsed(clock.GetTimestamp());
            return state with { Time = anchor + age, TrustedTime = TrustedAt(age) };
        }
    }

    public string Ask()
    {
        lock (sync)
        {
            askedAt = clock.GetTimestamp();
            return ask = Nonce();
        }
    }

    public void Apply(string token) => ApplyPage(token);

    public int ApplyPage(string token)
    {
        lock (sync)
        {
            var page = Signed.Read<News>(newsKey, "news", token);
            if (ask == null || page.Ask != ask || clock.GetElapsedTime(askedAt) >= TimeSpan.FromMinutes(1))
                throw new FormatException("stale-answer");
            if (page.City != state.City || page.Time <= 0 || page.Epoch < state.Epoch)
                throw new FormatException("wrong-news");
            if (page.After != state.Cursor) throw new FormatException("orders-missing");
            var cursor = page.After;
            var rules = state.Rules.ToBuilder();
            foreach (var item in page.Items)
            {
                if (item == null || item.Cursor <= cursor || item.Person == Guid.Empty)
                    throw new FormatException("broken-text");
                cursor = item.Cursor;
                var updated = ApplyRule(rules.GetValueOrDefault(item.Person, Empty), item);
                if (updated == Empty) rules.Remove(item.Person);
                else rules[item.Person] = updated;
            }
            if (page.Next != cursor) throw new FormatException("orders-missing");
            Publish(new(state.City, page.Epoch, cursor, page.Time, rules.ToImmutable()), null, anchor + Elapsed(askedAt));
            return page.Items.Length;
        }
    }

    static CityRule ApplyRule(CityRule old, Notice item) => item.Kind switch
    {
        "banned" => old with { BanUntil = item.Until ?? long.MaxValue },
        "unbanned" => old with { BanUntil = 0 },
        "locked" when item.Deletion.HasValue => old with { Deletion = item.Deletion },
        "deletion-cancelled" when old.Deletion == item.Deletion => old with { Deletion = null },
        "deletion-cancelled" => old,
        "gone" => new CityRule(Gone: true),
        _ => throw new FormatException("broken-text")
    };

    public string? Blocked(Guid person)
    {
        lock (sync)
        {
            if (!state.Rules.TryGetValue(person, out var rule)) return null;
            if (rule.Gone) return "gone";
            if (rule.Deletion != null) return "being-settled";
            return rule.BanUntil > Now ? "banned" : null;
        }
    }

    public Challenge Begin() => new(this, clock.GetTimestamp());

    public sealed class Challenge
    {
        readonly CityGate gate;
        readonly long start;
        bool spent;
        public string Nonce { get; } = CityGate.Nonce();

        internal Challenge(CityGate gate, long start) => (this.gate, this.start) = (gate, start);

        internal void Consume(CityGate owner)
        {
            if (owner != gate || spent || gate.clock.GetElapsedTime(start) >= TimeSpan.FromMinutes(1))
                throw new FormatException("challenge-over");
            spent = true;
        }

        public Guid Admit(string token, byte[] proof) => gate.Admit(this, token, proof);
    }

    public Guid Admit(Challenge challenge, string token, byte[] proof, Action<CityState>? persist = null)
    {
        lock (sync)
        {
            challenge.Consume(this);
            var pass = Validate(token, proof, challenge.Nonce);
            var next = Snapshot() with { Epoch = pass.Epoch };
            persist?.Invoke(next);
            state = next;
            if (pass.Expires <= Now) throw new FormatException("pass-old");
            return pass.Person;
        }
    }

    // Save a complete, verified news poll before making it visible.
    public void AcceptSnapshot(CityState next, Action<CityState> persist, long? requestedAt = null)
    {
        lock (sync)
        {
            if (next.City != state.City || next.Epoch < state.Epoch || next.Cursor < state.Cursor ||
                next.Time <= 0 || next.Rules is null) throw new FormatException("wrong-news");
            Publish(next, persist, requestedAt);
        }
    }

    void Publish(CityState next, Action<CityState>? persist, long? requestedAt)
    {
        var received = clock.GetTimestamp();
        var age = Elapsed(received);
        var current = anchor + age;
        // A slow reply cannot undo elapsed time. Only an initially fast wall clock may be corrected.
        var floor = requestedAt is long start && next.Time >= start ? current : TrustedAt(age);
        var accepted = Math.Max(next.Time, floor);
        next = next with { Time = accepted, TrustedTime = accepted };
        persist?.Invoke(next);
        if (accepted != current)
        {
            anchor = accepted;
            since = received;
        }
        trusted = anchor;
        state = next;
        ask = null;
    }

    // The client takes the key from the authenticated connection to the city.
    public static byte[] ProofPayload(string nonce, string observedCityKey)
    {
        if (nonce is not { Length: 64 } || !nonce.All(char.IsAsciiHexDigit))
            throw new FormatException("bad-challenge");
        using var validated = Signed.Public(observedCityKey);
        return Encoding.UTF8.GetBytes($"vice-entry-v1\n{nonce}\n{observedCityKey}");
    }

    public static byte[] Prove(ECDsa player, string nonce, string observedCityKey) =>
        player.SignData(ProofPayload(nonce, observedCityKey), HashAlgorithmName.SHA256,
            DSASignatureFormat.IeeeP1363FixedFieldConcatenation);

    Pass Validate(string token, byte[] proof, string nonce)
    {
        var pass = Signed.Read<Pass>(passKey, "pass", token);
        if (pass.City != state.City || pass.CityKey != cityKey) throw new FormatException("pass-other-server");
        if (pass.Epoch < state.Epoch) throw new FormatException("pass-renew");
        if (pass.Person == Guid.Empty || pass.Issued <= 0 || pass.Expires - pass.Issued != Pass.LifetimeSeconds)
            throw new FormatException("pass-bad");
        if (pass.Issued > Now) throw new FormatException("pass-early");
        if (pass.Expires <= Now) throw new FormatException("pass-old");
        using var player = Signed.Public(pass.PlayerKey);
        if (proof is not { Length: 64 } || !player.VerifyData(ProofPayload(nonce, cityKey), proof,
                HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation))
            throw new FormatException("pass-not-holder");
        if (Blocked(pass.Person) is string reason) throw new FormatException(reason);
        return pass;
    }
}
