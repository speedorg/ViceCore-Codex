using System.Security.Cryptography;
using Vice;

static class Rotation
{
    public static void Root(string file)
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
        if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        using var writer = new StreamWriter(new FileStream(file, options));
        writer.Write(key.ExportPkcs8PrivateKeyPem());
        Console.WriteLine(Convert.ToBase64String(key.ExportSubjectPublicKeyInfo()));
    }

    public static void Prepare(string path, Secrets old, string rootFile, string output)
    {
        using var signer = ECDsa.Create();
        signer.ImportFromPem(File.ReadAllText(rootFile));
        var pin = Convert.ToBase64String(signer.ExportSubjectPublicKeyInfo());
        if (old.History != null && old.History.Root != pin)
            throw new InvalidOperationException("Wrong offline root");

        if (Directory.Exists(output) || Path.GetFullPath(output).StartsWith(
            Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar,
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
            throw new InvalidOperationException("Use a new sibling directory");
        var stage = output + ".partial-" + Guid.NewGuid().ToString("N");
        Secrets.Generate(stage);
        foreach (var name in new[] { "master", "staff" })
            File.Copy(Path.Join(path, name), Path.Join(stage, name), true);
        var operators = Path.Join(path, "staff.d");
        if (Directory.Exists(operators))
        {
            Directory.CreateDirectory(Path.Join(stage, "staff.d"));
            foreach (var file in Directory.GetFiles(operators))
                File.Copy(file, Path.Join(stage, "staff.d", Path.GetFileName(file)));
        }

        var next = new Secrets(stage);
        PublicPins[] earlier = old.History?.Generations ?? [old.Pins];
        var history = new SigningHistory(pin, [.. earlier, next.Pins]);
        var document = Signed.Sign(signer, "keyset", history);
        SigningHistory.Verify(pin, document, old.Document);
        File.WriteAllText(Path.Join(stage, "root.pub"), pin);
        File.WriteAllText(Path.Join(stage, "keyset.jws"), document);
        Directory.Move(stage, output);
    }
}
