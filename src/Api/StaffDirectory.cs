using System.Security.Cryptography;
using System.Text;

static class StaffDirectory
{
    public static Func<string, string> Load(Secrets keys)
    {
        var path = Path.Combine(Environment.GetEnvironmentVariable("VICE_KEYS")!, "staff.d");
        var mode = Environment.GetEnvironmentVariable("VICE_STAFF_MODE");
        if (mode is not (null or "named")) throw new InvalidOperationException("Unknown staff mode");
        string[] files;
        try { files = Directory.GetFiles(path); }
        catch (DirectoryNotFoundException) when (mode == null)
        {
            return bearer => keys.Staff(bearer) ? "" : throw new Fault("forbidden", 403);
        }

        var people = new Dictionary<string, byte[]>();
        foreach (var file in files)
        {
            var actor = Path.GetFileName(file);
            HttpPolicy.CheckCode(actor);
            var digest = Convert.FromHexString(File.ReadAllText(file).Trim());
            if (digest.Length != 32 || people.Values.Any(d => d.SequenceEqual(digest)))
                throw new InvalidOperationException("Invalid or duplicate staff credential");
            people.Add(actor, digest);
        }
        if (people.Count == 0) throw new InvalidOperationException("Empty staff directory");

        return bearer =>
        {
            if (bearer.Length is >= 43 and <= 128)
            {
                var presented = SHA256.HashData(Encoding.UTF8.GetBytes(bearer));
                foreach (var (actor, digest) in people)
                    if (CryptographicOperations.FixedTimeEquals(digest, presented)) return actor;
            }
            throw new Fault("forbidden", 403);
        };
    }

    public static HttpContext RequireActor(this HttpContext h, string actor)
    {
        if (h.Items[typeof(StaffDirectory)] is not string identity || identity != "" && identity != actor)
            throw new Fault("forbidden", 403);
        HttpPolicy.CheckCode(actor);
        return h;
    }
}
