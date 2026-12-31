using System.Security.Cryptography;
using System.Text.Json;
using CsCheck;
using Xunit;

namespace Vice.Checks;

public sealed class GateTests : IDisposable
{
    const long Now = 1_800_000_000;
    const int Lifetime = 72 * 3600;
    static ECDsa Key() => ECDsa.Create(ECCurve.NamedCurves.nistP256);
    static string Public(ECDsa key) => Convert.ToBase64String(key.ExportSubjectPublicKeyInfo());
    static void Reject(string reason, Action call) => Assert.Equal(reason, Assert.Throws<FormatException>(call).Message);

    sealed class Clock : TimeProvider
    {
        long elapsed;
        public long Offset { get; set; }
        public override long TimestampFrequency => 1;
        public override long GetTimestamp() => elapsed;
        public override DateTimeOffset GetUtcNow() => DateTimeOffset.FromUnixTimeSeconds(Now + elapsed + Offset);
        public void Advance(long seconds) => elapsed += seconds;
    }

    readonly Clock time = new();
    readonly ECDsa authority = Key(), news = Key(), player = Key();
    readonly ECDsa passPin, newsPin;
    readonly Guid city = Guid.NewGuid(), person = Guid.NewGuid();
    readonly Pass pass;
    CityGate gate;

    public GateTests()
    {
        using var server = Key();
        passPin = Signed.Public(Public(authority));
        newsPin = Signed.Public(Public(news));
        pass = new Pass(city, person, Public(player), Public(server), 1, Now, Now + Lifetime);
        gate = Start();
    }

    public void Dispose()
    {
        foreach (var key in new[] { authority, news, player, passPin, newsPin }) key.Dispose();
    }

    CityGate Start(CityState? state = null) => new(city, pass.CityKey, passPin, newsPin, state, time);
    string Ticket(Pass value) => Signed.Sign(authority, "pass", value);
    byte[] Proof(CityGate.Challenge c) => CityGate.Prove(player, c.Nonce, pass.CityKey);
    Guid Enter(Pass? value = null, ECDsa? who = null, string? observed = null)
    {
        var challenge = gate.Begin();
        return challenge.Admit(Ticket(value ?? pass),
            CityGate.Prove(who ?? player, challenge.Nonce, observed ?? pass.CityKey));
    }

    News Page(params Notice[] items)
    {
        var saved = gate.Snapshot();
        return new(city, Math.Max(1, saved.Epoch), saved.Cursor, items.LastOrDefault()?.Cursor ?? saved.Cursor,
            gate.Ask(), time.GetUtcNow().ToUnixTimeSeconds(), items);
    }

    int Apply(News page) => gate.ApplyPage(Signed.Sign(news, "news", page));

    [Fact]
    public void BindsCityPlayerAndOneUseChallenge()
    {
        using var other = Key();
        Assert.Equal(person, Enter());
        Reject("pass-not-holder", () => Enter(who: other));
        Reject("pass-not-holder", () => Enter(observed: Public(other)));
        Reject("pass-other-server", () => Enter(pass with { City = Guid.NewGuid() }));
        Reject("pass-other-server", () => Enter(pass with { CityKey = Public(other) }));
        Reject("pass-bad", () => Enter(pass with { Expires = pass.Expires + 1 }));
        Reject("pass-bad", () => Enter(pass with { Person = Guid.Empty }));
        Reject("pass-early", () => Enter(pass with { Issued = Now + 1, Expires = pass.Expires + 1 }));
        var challenge = gate.Begin();
        var proof = Proof(challenge);
        var ticket = Ticket(pass);
        Assert.Equal(person, challenge.Admit(ticket, proof));
        Reject("challenge-over", () => challenge.Admit(ticket, proof));
        Reject("pass-not-holder", () => gate.Begin().Admit(ticket, proof));
        var late = gate.Begin();
        time.Advance(60);
        Reject("challenge-over", () => late.Admit(ticket, Proof(late)));
    }

    [Fact]
    public void RejectsWholePageAndCanRetryTheOriginal()
    {
        var ban = new Notice(3, person, "banned", Now + 60, null);
        var page = Page(ban);
        Reject("wrong-news", () => Apply(page with { City = Guid.NewGuid() }));
        Reject("wrong-news", () => Apply(page with { Time = 0 }));
        Reject("stale-answer", () => Apply(page with { Ask = "other" }));
        Reject("orders-missing", () => Apply(page with { After = 1 }));
        Reject("orders-missing", () => Apply(page with { Next = 4 }));
        foreach (var bad in new Notice?[] { ban, null, ban with { Cursor = 5, Person = Guid.Empty },
            ban with { Cursor = 5, Kind = "unknown" }, ban with { Cursor = 5, Kind = "locked" } })
            Reject("broken-text", () => Apply(page with { Items = [ban, bad!] }));
        Reject("wrong-key", () => gate.Apply(Signed.Sign(player, "news", page)));
        Assert.Equal(0, gate.Snapshot().Cursor);
        Assert.Null(gate.Blocked(person));
        Assert.Equal(1, Apply(page));
        Reject("stale-answer", () => Apply(page));
        Reject("banned", () => Enter());

        var saved = JsonSerializer.Serialize(gate.Snapshot());
        gate = Start(JsonSerializer.Deserialize<CityState>(saved));
        Assert.Equal("banned", gate.Blocked(person));
        Assert.Equal(3, gate.Snapshot().Cursor);
        time.Advance(60);
        Assert.Equal(person, Enter());
    }

    [Fact]
    public void FullPageLeavesPreviousSnapshotImmutable()
    {
        var items = Enumerable.Range(1, 500).Select(i =>
            new Notice(i, Guid.NewGuid(), "banned", null, null)).ToArray();
        Assert.Equal(500, Apply(Page(items)));
        var before = gate.Snapshot();
        var lift = items[0] with { Cursor = 501, Kind = "unbanned" };
        Reject("broken-text", () => Apply(Page(lift, lift)));
        Assert.Same(before.Rules, gate.Snapshot().Rules);
        Apply(Page(lift));
        Assert.Equal(500, before.Rules.Count);
        Assert.Equal(499, gate.Snapshot().Rules.Count);
        Assert.Null(gate.Blocked(lift.Person));
    }

    [Fact]
    public void CancellationMatchesOneDeletionAndPreservesBan()
    {
        var locked = new Notice(9, person, "locked", null, Guid.NewGuid());
        var cancel = locked with { Cursor = 12, Kind = "deletion-cancelled" };
        Apply(Page(new(5, person, "banned", null, null), locked, cancel with { Cursor = 10, Deletion = Guid.NewGuid() }));
        Reject("being-settled", () => Enter());
        Apply(Page(cancel));
        Reject("banned", () => Enter());
        Apply(Page(new Notice(13, person, "unbanned", null, null)));
        Assert.Empty(gate.Snapshot().Rules);
        Assert.Equal(person, Enter());
    }

    [Fact]
    public void RestoredEpochFencesOldPassAndGoneDoesNotFollowNewIdentity()
    {
        var stale = Page();
        time.Advance(60);
        Reject("stale-answer", () => Apply(stale));
        Apply(Page() with { Epoch = 2 });
        Reject("pass-renew", () => Enter());
        Reject("wrong-news", () => Apply(Page() with { Epoch = 1 }));
        var fresh = pass with { Epoch = 2 };
        Assert.Equal(person, Enter(fresh));
        Apply(Page(new Notice(18, person, "gone", null, Guid.NewGuid())));
        Reject("gone", () => Enter(fresh));
        var returned = fresh with { Person = Guid.NewGuid() };
        Assert.Equal(returned.Person, Enter(returned));
        time.Advance(Lifetime - 61);
        Assert.Equal(returned.Person, Enter(returned));
        time.Advance(1);
        Reject("pass-old", () => Enter(returned));
    }

    [Fact]
    public void SnapshotMustAdvanceOrMatchAndPersistBeforePublication()
    {
        Apply(Page(new Notice(5, person, "banned", null, null)));
        var before = gate.Snapshot();
        foreach (var bad in new[] { before with { City = Guid.NewGuid() }, before with { Epoch = 0 },
            before with { Cursor = 4 }, before with { Time = 0 }, before with { Rules = null! } })
            Reject("wrong-news", () => gate.AcceptSnapshot(bad, _ => Assert.Fail("Invalid state persisted")));
        var next = before with { Epoch = 2, Cursor = 6 };
        Assert.Throws<IOException>(() => gate.AcceptSnapshot(next, _ => throw new IOException()));
        Assert.Equal(before, gate.Snapshot());
        CityState? saved = null;
        gate.AcceptSnapshot(next, s => saved = s);
        Assert.Equal(next, saved);
        Assert.Equal(next, gate.Snapshot());
        Reject("pass-renew", () => Enter());
    }

    [Fact]
    public void FirstSlowAnswerIncludesTimeSpentWaiting()
    {
        var first = Page();
        time.Advance(4);
        Apply(first);
        Assert.Equal(Now + 4, gate.Snapshot().Time);
    }

    [Fact]
    public void CorrectsFastClockButPreservesTrustedTimeAcrossDelayAndRestart()
    {
        time.Offset = 3600;
        gate = Start();
        time.Advance(2000);
        const long corrected = Now + 2000;
        Apply(Page() with { Time = corrected });
        Assert.Equal(corrected, gate.Snapshot().Time);
        Pass Ending(long seconds) => pass with { Issued = corrected + seconds - Lifetime, Expires = corrected + seconds };
        var slow = Page() with { Time = corrected };
        time.Advance(3);
        Reject("pass-old", () => Enter(Ending(2)));
        Apply(slow);
        Assert.Equal(corrected + 3, gate.Snapshot().Time);
        Reject("pass-old", () => Enter(Ending(2)));
        gate.AcceptSnapshot(gate.Snapshot() with { Time = corrected + 6 }, _ => time.Advance(5));
        Assert.Equal(corrected + 11, gate.Snapshot().Time);
        gate = Start(gate.Snapshot());
        Apply(Page() with { Time = corrected + 4 });
        Assert.Equal(corrected + 11, gate.Snapshot().Time);
        var duringWrite = gate.Begin();
        Reject("pass-old", () => gate.Admit(duringWrite, Ticket(Ending(12)), Proof(duringWrite), _ => time.Advance(2)));
        Assert.Equal(corrected + 13, gate.Snapshot().Time);
    }

    [Fact]
    public void PagingAndRestartsPreserveTheResultOfOrderedNews()
    {
        var other = Guid.NewGuid();
        var deletion = Guid.NewGuid();
        Notice Event(int code, int i)
        {
            var who = code < 5 ? person : other;
            string[] kinds = ["banned", "unbanned", "locked", "deletion-cancelled", "gone"];
            var kind = kinds[code % kinds.Length];
            return new((i + 1) * 2, who, kind, null, kind is "locked" or "deletion-cancelled" ? deletion : null);
        }
        Gen.Select(Gen.Int[0, 9].Array[1, 20], Gen.Int[1, 6]).Sample((codes, size) =>
        {
            var events = codes.Select(Event).ToArray();
            gate = Start();
            Assert.Equal(events.Length, Apply(Page(events)));
            var expected = gate.Snapshot();
            gate = Start();
            foreach (var batch in events.Chunk(size))
            {
                Assert.Equal(batch.Length, Apply(Page(batch)));
                gate = Start(gate.Snapshot());
            }
            Assert.Equal(expected.Cursor, gate.Snapshot().Cursor);
            Assert.Equal(expected.Rules, gate.Snapshot().Rules);
        }, iter: 64, threads: 1);
    }
}
