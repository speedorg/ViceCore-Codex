using System.Security.Cryptography;
using Vice;

using var signer = ECDsa.Create(ECCurve.NamedCurves.nistP256);
using var pin = Signed.Public(Convert.ToBase64String(signer.ExportSubjectPublicKeyInfo()));
using var foreign = ECDsa.Create(ECCurve.NamedCurves.nistP256);
var city = Guid.NewGuid();
const long now = 1_800_000_000;
var draft = new Bulletin("test", 10, now, now + 3600, 123, true, "Back soon", [city]);
var token = StatusFile.Issue(signer, draft, now);
Bulletin Read(string text, long serial = 9, long time = now) =>
    StatusFile.Read(pin, "test", serial, text, time);
var b = Read(token);
if (!b.RequiresUpdate(122) || b.RequiresUpdate(123) || b.RequiresUpdate(124) ||
    !b.Maintenance || !b.Blocks(city) || b.Blocks(Guid.NewGuid()) ||
    b.Message != draft.Message || b.Serial != 11)
    throw new Exception("INTENTIONAL negative control: expected a different status serial");

static void Reject(string test, Action check)
{
    try { check(); }
    catch (FormatException) { return; }
    throw new Exception("Accepted " + test);
}

var i = token.LastIndexOf('.') + 1;
Reject("changed", () => Read(token[..i] + (token[i] == 'A' ? 'B' : 'A') + token[(i + 1)..]));
Reject("truncated", () => Read(token[..^1]));
Reject("older", () => Read(token, 11));
Reject("same", () => Read(token, 10));
Reject("foreign key", () => Read(StatusFile.Issue(foreign, draft, now)));
Reject("foreign issuer", () => Read(StatusFile.Issue(signer, draft with { Issuer = "other" }, now)));
Reject("foreign kind", () => Read(Signed.Sign(signer, "news", draft)));
Reject("expired", () => Read(token, time: draft.Expires));
Reject("early", () => Read(token, time: now - 1));
Reject("missing field", () => Read(Signed.Sign(signer, "status", new
{
    b.Issuer,
    b.Serial,
    b.Issued,
    b.Expires,
    b.MinBuild,
    b.Message,
    b.Blocked
})));
Reject("invalid policy", () => Read(Signed.Sign(signer, "status", draft with { MinBuild = -1 })));
Reject("duplicates", () => StatusFile.Issue(signer, draft with { Blocked = [city, city] }, now));
Console.WriteLine("Status passed: update, maintenance, message, block list and 12 rejection cases");
