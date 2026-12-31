using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using Vice;
if (args is ["keysets"]) { Keysets.Run(); return; }
if (args is ["servers"]) { Integration.Servers(); return; }
if (args is ["verify"]) { Integration.Run(); return; }

static string Public(ECDsa key) => Convert.ToBase64String(key.ExportSubjectPublicKeyInfo());
static ECDsa Key() => ECDsa.Create(ECCurve.NamedCurves.nistP256);

static void Check(bool result)
{
    if (!result) throw new InvalidOperationException("unexpected result");
}

static void Reject(Action attempt)
{
    try { attempt(); }
    catch (FormatException) { return; }
    throw new InvalidOperationException("invalid input accepted");
}

var sample = Guid.Parse("00112233-4455-6677-8899-aabbccddeeff");
Check(CityNumber.Bits(sample).ToString("x32", System.Globalization.CultureInfo.InvariantCulture) == "00112233445566778899aabbccddeeff");
Check(CityNumber.Id(CityNumber.Bits(sample)) == sample);

using var authority = Key();
using var passKey = Signed.Public(Public(authority));
using var foreign = Key();
using var otherCurve = ECDsa.Create(ECCurve.NamedCurves.nistP384);
Reject(() => Signed.Public(Public(otherCurve)));
Reject(() => Signed.Public(Public(authority) + " "));
Reject(() => Signed.Public(new string('X', 124)));
Reject(() => Signed.Public(null!));

var text = Signed.Sign(authority, "news", new Payload(7));
Payload Read(string token) => Signed.Read<Payload>(passKey, "news", token);
Check(Read(text).Id == 7);
Reject(() => Signed.Read<Payload>(foreign, "news", text));
Reject(() => Signed.Read<Payload>(passKey, "pass", text));
Reject(() => Read(text + "="));
Reject(() => Read(text[..^2] + (text[^2] == 'a' ? 'b' : 'a') + text[^1]));
Reject(() => Read(".."));
Reject(() => Read(new string('X', 1_400_001)));
Reject(() => Read(null!));

string Raw(string json, string? header = null)
{
    var input = (header ?? text.Split('.')[0]) + "." + Base64Url.EncodeToString(Encoding.UTF8.GetBytes(json));
    return input + "." + Base64Url.EncodeToString(authority.SignData(Encoding.ASCII.GetBytes(input), HashAlgorithmName.SHA256));
}

Reject(() => Read(Raw("""{"id":7,"id":8}""")));
Reject(() => Read(Raw("""{"id":7,"x":1,"x":2}""")));
Reject(() => Read(Raw("""{"Id":7}""")));
Reject(() => Read(Raw("""{"id":7}""", Base64Url.EncodeToString("""{"alg":"none","typ":"news"}"""u8))));
Check(Read(Raw("""{"id":7,"x":true}""")).Id == 7);
Console.WriteLine("PASS JWS signature, P-256, purpose, canonical encoding and JSON shape");

using var player = Key();
using var citySecret = Key();
using var newsSigner = Key();
using var newsKey = Signed.Public(Public(newsSigner));
var city = Guid.NewGuid();
var person = Guid.NewGuid();
var cityKey = Public(citySecret);
var time = new FakeClock();
var now = time.GetUtcNow().ToUnixTimeSeconds();
var pass = new Pass(city, person, Public(player), cityKey, 1, now, now + 72 * 3600);
var ticket = Signed.Sign(authority, "pass", pass);
var gate = new CityGate(city, cityKey, passKey, newsKey, clock: time);

Guid Enter(string token, ECDsa who, string observed)
{
    var challenge = gate.Begin();
    var proof = CityGate.Prove(who, challenge.Nonce, observed);
    return challenge.Admit(token, proof);
}

Check(Enter(ticket, player, cityKey) == person);
Reject(() => Enter(ticket, foreign, cityKey));
Reject(() => Enter(ticket, player, Public(foreign)));
Reject(() => Enter(Signed.Sign(authority, "pass", pass with { City = Guid.NewGuid() }), player, cityKey));
Reject(() => Enter(Signed.Sign(authority, "pass", pass with { CityKey = Public(foreign) }), player, cityKey));
Reject(() => Enter(Signed.Sign(authority, "pass", pass with { Expires = pass.Expires + 1 }), player, cityKey));
var challenge = gate.Begin();
var proof = CityGate.Prove(player, challenge.Nonce, cityKey);
Check(challenge.Admit(ticket, proof) == person);
Reject(() => challenge.Admit(ticket, proof));
Reject(() => gate.Begin().Admit(ticket, proof));
var late = gate.Begin();
time.Advance(60);
Reject(() => late.Admit(ticket, CityGate.Prove(player, late.Nonce, cityKey)));
Console.WriteLine("PASS offline city binding, proof of possession, one-time challenge and lifetime");

News Page(params Notice[] items)
{
    var saved = gate.Snapshot();
    return new(city, saved.Epoch, saved.Cursor, items.LastOrDefault()?.Cursor ?? saved.Cursor,
        gate.Ask(), time.GetUtcNow().ToUnixTimeSeconds(), items);
}

void Apply(News page) => gate.Apply(Signed.Sign(newsSigner, "news", page));
var ban = new Notice(3, person, "banned", now + 120, null);
var page = Page(ban);
Reject(() => Apply(page with { City = Guid.NewGuid() }));
Reject(() => Apply(page with { Ask = "other" }));
Reject(() => Apply(page with { After = 1 }));
Reject(() => Apply(page with { Next = 4 }));
Reject(() => Apply(page with { Items = [ban, ban] }));
Reject(() => Apply(page with { Items = [ban, null!] }));
Reject(() => gate.Apply(Signed.Sign(foreign, "news", page)));
Check(gate.Snapshot().Cursor == 0 && gate.Blocked(person) == null);
Apply(page);
Reject(() => Apply(page));
Reject(() => Enter(ticket, player, cityKey));
Check(gate.Blocked(person) == "banned" && gate.Snapshot().Cursor == 3);

var json = System.Text.Json.JsonSerializer.Serialize(gate.Snapshot());
var restored = System.Text.Json.JsonSerializer.Deserialize<CityState>(json);
gate = new CityGate(city, cityKey, passKey, newsKey, restored, time);
Check(gate.Blocked(person) == "banned" && gate.Snapshot().Cursor == 3);
time.Advance(60);
Check(Enter(ticket, player, cityKey) == person);

var deletion = Guid.NewGuid();
var locked = new Notice(9, person, "locked", null, deletion);
var cancel = locked with { Cursor = 12, Kind = "deletion-cancelled" };
Apply(Page(ban with { Cursor = 5, Until = null }, locked, cancel with { Cursor = 10, Deletion = Guid.NewGuid() }));
Check(gate.Blocked(person) == "being-settled");
Reject(() => Enter(ticket, player, cityKey));
Apply(Page(cancel));
Check(gate.Blocked(person) == "banned");
Apply(Page(ban with { Cursor = 13, Kind = "unbanned" }));
Check(Enter(ticket, player, cityKey) == person);
Console.WriteLine("PASS news ordering, scope, atomic rejection, restart, bans and deletion locking");

var stale = Page();
time.Advance(60);
Reject(() => Apply(stale));
Apply(Page() with { Epoch = 2 });
Reject(() => Enter(ticket, player, cityKey));
Reject(() => Apply(Page() with { Epoch = 1 }));
var fresh = Signed.Sign(authority, "pass", pass with { Epoch = 2 });
Check(Enter(fresh, player, cityKey) == person);
Apply(Page(locked with { Cursor = 18, Kind = "gone" }));
Reject(() => Enter(fresh, player, cityKey));
Check(gate.Blocked(person) == "gone");
var returned = pass with { Epoch = 2, Person = Guid.NewGuid() };
var newTicket = Signed.Sign(authority, "pass", returned);
Check(Enter(newTicket, player, cityKey) == returned.Person);
time.Advance(72 * 3600 - 181);
Check(Enter(newTicket, player, cityKey) == returned.Person);
time.Advance(1);
Reject(() => Enter(newTicket, player, cityKey));
Console.WriteLine("PASS restore epoch, gone versus fresh identity, exact 72 hour cutoff");

time = new FakeClock { Offset = 3600 };
gate = new CityGate(city, cityKey, passKey, newsKey, clock: time);
Apply(Page() with { Time = now, Epoch = 1 });
Check(gate.Snapshot().Time == now);
var nearExpiry = Signed.Sign(authority, "pass", pass with { Issued = now - 72 * 3600 + 2, Expires = now + 2 });
var slow = Page() with { Time = now };
time.Advance(3);
Reject(() => Enter(nearExpiry, player, cityKey));
Apply(slow);
Check(gate.Snapshot().Time == now + 3);
Reject(() => Enter(nearExpiry, player, cityKey));
gate.AcceptSnapshot(gate.Snapshot() with { Time = now + 6 }, _ => time.Advance(5));
Check(gate.Snapshot().Time == now + 11);
var restart = gate.Snapshot();
gate = new CityGate(city, cityKey, passKey, newsKey, restart, time);
Apply(Page() with { Time = now + 4 });
Check(gate.Snapshot().Time == now + 11);
var duringWrite = gate.Begin();
var ending = Signed.Sign(authority, "pass", pass with { Issued = now - 72 * 3600 + 12, Expires = now + 12 });
Reject(() => gate.Admit(duringWrite, ending, CityGate.Prove(player, duringWrite.Nonce, cityKey), _ => time.Advance(2)));
Check(gate.Snapshot().Time == now + 13);
Console.WriteLine("PASS signed clock correction, delayed answers, persistence time and trusted restart floor");

sealed record Payload(int Id);

sealed class FakeClock : TimeProvider
{
    long elapsed;
    public long Offset { get; init; }
    public override long TimestampFrequency => 1;
    public override long GetTimestamp() => elapsed;
    public override DateTimeOffset GetUtcNow() => DateTimeOffset.FromUnixTimeSeconds(1800000000 + elapsed + Offset);
    public void Advance(long seconds) => elapsed += seconds;
}
