using System.Security.Cryptography;
using Xunit;

namespace Vice.Checks;

public sealed class StatusTests : IDisposable
{
    const long Now = 1_800_000_000;
    readonly ECDsa signer = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    readonly ECDsa pin;
    readonly Bulletin draft = new("test", 10, Now, Now + 3600, 123, true, "Back soon", [Guid.NewGuid()]);

    public StatusTests() => pin = Signed.Public(Convert.ToBase64String(signer.ExportSubjectPublicKeyInfo()));
    public void Dispose()
    {
        signer.Dispose();
        pin.Dispose();
    }

    Bulletin Read(string token, long serial = 9, long now = Now) =>
        StatusFile.Read(pin, draft.Issuer, serial, token, now);

    [Fact]
    public void AppliesPolicyThroughLastValidSecond()
    {
        var token = StatusFile.Issue(signer, draft, Now);
        var b = Read(token, now: draft.Expires - 1);
        Assert.True(b.RequiresUpdate(122));
        Assert.False(b.RequiresUpdate(123));
        Assert.False(b.RequiresUpdate(124));
        Assert.True(b.Maintenance);
        Assert.True(b.Blocks(draft.Blocked[0]));
        Assert.False(b.Blocks(Guid.NewGuid()));
        Assert.Equal(draft.Message, b.Message);
        Assert.Equal(draft.Serial, b.Serial);
        foreach (var time in new[] { Now - 1, draft.Expires })
            Assert.Equal("outside-validity", Assert.Throws<FormatException>(() => Read(token, now: time)).Message);
        foreach (var serial in new[] { 10, 11 })
            Assert.Equal("not-newer", Assert.Throws<FormatException>(() => Read(token, serial)).Message);
    }

    [Fact]
    public void RejectsModifiedOrUnrelatedDocuments()
    {
        using var foreign = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var token = StatusFile.Issue(signer, draft, Now);
        var i = token.LastIndexOf('.') + 1;
        Assert.Throws<FormatException>(() => Read(token[..i] + (token[i] == 'A' ? 'B' : 'A') + token[(i + 1)..]));
        Assert.Throws<FormatException>(() => Read(token[..^1]));
        Assert.Throws<FormatException>(() => Read(StatusFile.Issue(foreign, draft, Now)));
        Assert.Throws<FormatException>(() => Read(Signed.Sign(signer, "news", draft)));
        var other = StatusFile.Issue(signer, draft with { Issuer = "other" }, Now);
        Assert.Equal("foreign-issuer", Assert.Throws<FormatException>(() => Read(other)).Message);
        var incomplete = new
        {
            draft.Issuer,
            draft.Serial,
            draft.Issued,
            draft.Expires,
            draft.MinBuild,
            draft.Message,
            draft.Blocked
        };
        Assert.Throws<FormatException>(() => Read(Signed.Sign(signer, "status", incomplete)));
    }

    [Fact]
    public void EnforcesLimitsOnBothIssueAndRead()
    {
        var cities = Enumerable.Range(1, 1000).Select(i => new Guid(i, 0, 0, new byte[8])).ToArray();
        var max = draft with { Issuer = new('i', 128), Message = new('m', 1024), MinBuild = 0, Blocked = cities };
        var accepted = StatusFile.Issue(signer, max, Now);
        Assert.Equal(cities, StatusFile.Read(pin, max.Issuer, 9, accepted, Now).Blocked);

        void Invalid(Bulletin b, string reason = "invalid-status")
        {
            Assert.Equal(reason, Assert.Throws<FormatException>(() => StatusFile.Issue(signer, b, Now)).Message);
            Assert.Equal(reason, Assert.Throws<FormatException>(() => Read(Signed.Sign(signer, "status", b))).Message);
        }
        Invalid(draft with { Issuer = " " });
        Invalid(max with { Issuer = max.Issuer + "x" });
        Invalid(max with { Message = max.Message + "x" });
        Invalid(max with { Blocked = [.. cities, Guid.NewGuid()] });
        Invalid(draft with { Blocked = [Guid.Empty] });
        Invalid(draft with { Blocked = [.. draft.Blocked, .. draft.Blocked] });
        Invalid(draft with { Serial = 0 });
        Invalid(draft with { MinBuild = -1 });
        Invalid(draft with { Issued = 0 }, "outside-validity");
        Assert.Throws<FormatException>(() => StatusFile.Issue(signer, draft with { Message = null! }, Now));
        Assert.Throws<FormatException>(() => StatusFile.Issue(signer, draft with { Blocked = null! }, Now));
    }
}
