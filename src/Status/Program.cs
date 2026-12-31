using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using Vice;

var json = new JsonSerializerOptions(JsonSerializerDefaults.Strict)
{
    PropertyNamingPolicy = JsonNamingPolicy.CamelCase
};

try
{
    using var key = ECDsa.Create();
    long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
    switch (args)
    {
        case ["issue", var secret, var draft, var output]:
            key.ImportFromPem(File.ReadAllText(secret));
            var bulletin = JsonSerializer.Deserialize<Bulletin>(File.ReadAllBytes(draft), json)
                ?? throw new FormatException();
            var token = StatusFile.Issue(key, bulletin, now);
            using (var file = new StreamWriter(output, new FileStreamOptions
            { Mode = FileMode.CreateNew, Access = FileAccess.Write }))
                file.Write(token);
            break;
        case ["check", var pin, var issuer, var input, var serial, var build, .. var argsLeft]
            when argsLeft.Length <= 1:
            key.ImportFromPem(File.ReadAllText(pin));
            if (new FileInfo(input).Length > 128 * 1024) throw new FormatException();
            var b = StatusFile.Read(key, issuer, long.Parse(serial, CultureInfo.InvariantCulture), File.ReadAllText(input), now);
            Console.WriteLine(JsonSerializer.Serialize(new
            {
                b.Serial,
                b.Expires,
                b.Message,
                b.Maintenance,
                update = b.RequiresUpdate(int.Parse(build, CultureInfo.InvariantCulture)),
                blocked = argsLeft.Length == 1 && b.Blocks(Guid.Parse(argsLeft[0]))
            }, json));
            break;
        default:
            Console.Error.WriteLine("issue private.pem draft.json output.jws");
            Console.Error.WriteLine("check public.pem issuer input.jws lastSerial build [cityGuid]");
            return 2;
    }
    return 0;
}
catch (Exception e) when (e is IOException or UnauthorizedAccessException or FormatException or
    ArgumentException or OverflowException or CryptographicException or JsonException)
{
    Console.Error.WriteLine("Status rejected. Check key, file, issuer, serial, time and arguments.");
    return 1;
}
