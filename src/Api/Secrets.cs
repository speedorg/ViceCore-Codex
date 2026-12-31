using Vice;
using System.Security.Cryptography;
using System.Text;
using System.Buffers.Text;

static class Tokens
{
    public static string New() => Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));
    public static string Hash(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
}

sealed class Secrets : IDisposable
{
    static readonly string[] Kinds = ["pass", "news", "servers"];
    readonly Dictionary<string, ECDsa> signers = [];
    readonly byte[] master;
    readonly byte[] staff;
    public IReadOnlyDictionary<string, string> PublicKeys { get; }

    public PublicPins Pins => new(PublicKeys["pass"], PublicKeys["news"], PublicKeys["servers"]);
    public SigningHistory? History { get; }
    public string? Document { get; }

    public string Sign(string kind, object payload)
    {
        var key = signers[kind];
        lock (key) return Vice.Signed.Sign(key, kind, payload);
    }

    public static void Generate(string directory)
    {
        if (Directory.Exists(directory)) throw new IOException("Choose an unused secret directory");
        Directory.CreateDirectory(directory);
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(directory, UnixFileMode.UserRead |
            UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        foreach (var kind in Kinds)
        {
            using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            File.WriteAllText(Path.Join(directory, kind + ".pem"), key.ExportPkcs8PrivateKeyPem());
        }
        foreach (var name in new[] { "master", "staff" })
            File.WriteAllText(Path.Join(directory, name), Tokens.New());
    }

    public Secrets(string directory)
    {
        master = Base64Url.DecodeFromChars(File.ReadAllText(Path.Join(directory, "master")));
        staff = Base64Url.DecodeFromChars(File.ReadAllText(Path.Join(directory, "staff")));
        if (master.Length != 32 || staff.Length != 32 || master.SequenceEqual(staff))
            throw new ArgumentException("Invalid secrets");
        foreach (var kind in Kinds)
        {
            var key = ECDsa.Create();
            key.ImportFromPem(File.ReadAllText(Path.Join(directory, kind + ".pem")));
            _ = Vice.Signed.Sign(key, kind, new { });
            signers.Add(kind, key);
        }
        PublicKeys = signers.ToDictionary(
            x => x.Key, x => Convert.ToBase64String(x.Value.ExportSubjectPublicKeyInfo()));
        if (PublicKeys.Values.Distinct().Count() != Kinds.Length) throw new ArgumentException("Repeated signer");
        var document = Path.Join(directory, "keyset.jws");
        var root = Path.Join(directory, "root.pub");
        if (File.Exists(document) || File.Exists(root))
        {
            Document = File.ReadAllText(document);
            History = SigningHistory.Verify(File.ReadAllText(root), Document);
            if (History.Current != Pins) throw new InvalidOperationException("Signer mismatch");
        }
    }

    public void Dispose()
    {
        foreach (var key in signers.Values) key.Dispose();
    }

    public bool Staff(string token) => CryptographicOperations.FixedTimeEquals(
        Encoding.ASCII.GetBytes(Base64Url.EncodeToString(staff)), Encoding.UTF8.GetBytes(token));

    public string Mac(string text) =>
        Convert.ToHexString(HMACSHA256.HashData(master, Encoding.UTF8.GetBytes(text)));
}
