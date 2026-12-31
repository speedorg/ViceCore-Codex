using System.Security.Cryptography;

namespace Vice;

public sealed record Bulletin(string Issuer, long Serial, long Issued, long Expires,
    int MinBuild, bool Maintenance, string Message, Guid[] Blocked)
{
    public bool RequiresUpdate(int build) => build < MinBuild;
    public bool Blocks(Guid city) => Blocked.Contains(city);
}

public static class StatusFile
{
    public static string Issue(ECDsa privateKey, Bulletin draft, long now)
    {
        Validate(draft, now);
        return Signed.Sign(privateKey, "status", draft);
    }

    public static Bulletin Read(ECDsa publicKey, string issuer, long lastSerial, string token, long now)
    {
        var bulletin = Signed.Read<Bulletin>(publicKey, "status", token);
        Validate(bulletin, now);
        if (bulletin.Issuer != issuer) throw new FormatException("foreign-issuer");
        if (bulletin.Serial <= lastSerial) throw new FormatException("not-newer");
        return bulletin;
    }

    private static void Validate(Bulletin b, long now)
    {
        if (string.IsNullOrWhiteSpace(b.Issuer) || b.Issuer.Length > 128 ||
            b.Serial <= 0 || b.MinBuild < 0 || b.Message is null or { Length: > 1024 } ||
            b.Blocked is null or { Length: > 1000 } || b.Blocked.Contains(Guid.Empty) ||
            b.Blocked.Distinct().Count() != b.Blocked.Length)
            throw new FormatException("invalid-status");
        if (b.Issued <= 0 || b.Issued > now || b.Expires <= now)
            throw new FormatException("outside-validity");
    }
}
