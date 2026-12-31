using System.Security.Cryptography;
using System.Text.Json;
using Vice;

static class Integration
{
    sealed record DirectoryInput(string Key, string Token);
    sealed record Input(Guid City, Guid Person, string CityKey, string PassKey, string NewsKey, string Player, string Pass);
    sealed record Reply(string News, string? Blocked, bool Renew = false);
    static T Read<T>() => JsonSerializer.Deserialize<T>(Console.ReadLine()!, JsonSerializerOptions.Web)!;

    public static void Servers()
    {
        var input = Read<DirectoryInput>();
        using var pin = Signed.Public(input.Key);
        var list = Signed.Read<ServerList>(pin, "servers", input.Token);
        Console.WriteLine(JsonSerializer.Serialize(list.Items, JsonSerializerOptions.Web));
    }

    public static void Run()
    {
        var input = Read<Input>();
        using var passKey = Signed.Public(input.PassKey);
        using var newsKey = Signed.Public(input.NewsKey);
        using var player = ECDsa.Create();
        player.ImportPkcs8PrivateKey(Convert.FromBase64String(input.Player), out _);
        var gate = new CityGate(input.City, input.CityKey, passKey, newsKey);

        Guid Join()
        {
            var challenge = gate.Begin();
            var proof = CityGate.Prove(player, challenge.Nonce, input.CityKey);
            var verified = challenge.Admit(input.Pass, proof);
            if (verified != input.Person) throw new InvalidOperationException("unexpected person");
            return verified;
        }

        Join();
        Console.WriteLine(gate.Ask());
        var reply = Read<Reply>();
        gate.Apply(reply.News);
        if (gate.Blocked(input.Person) != reply.Blocked) throw new InvalidOperationException("unexpected restriction");
        var expected = reply.Renew ? "pass-renew" : reply.Blocked;
        try { Console.WriteLine(CityNumber.Bits(Join()).ToString("x32", System.Globalization.CultureInfo.InvariantCulture)); }
        catch (FormatException e) when (e.Message == expected) { return; }
        if (expected != null) throw new InvalidOperationException("stale or blocked pass admitted");
    }
}
