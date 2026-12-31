using System.Text.Json;
using Vice;

static class Keysets
{
    sealed record Sample(string Root, string Previous, string Active, string OtherRoot, string[] Old, string[] Fresh);

    static void Refuse(Action verify)
    {
        try { verify(); }
        catch (FormatException) { return; }
        throw new InvalidOperationException("Accepted retired or untrusted material");
    }

    public static void Run()
    {
        var s = JsonSerializer.Deserialize<Sample>(Console.ReadLine()!, JsonSerializerOptions.Web)!;
        var history = SigningHistory.Verify(s.Root, s.Active, s.Previous);
        Refuse(() => SigningHistory.Verify(s.Root, s.Previous, s.Active));
        Refuse(() => SigningHistory.Verify(s.OtherRoot, s.Active));
        Refuse(() => SigningHistory.Verify(s.Root, s.Active + "x"));
        var pins = history.Current;
        using var pass = Signed.Public(pins.Pass);
        using var news = Signed.Public(pins.News);
        using var servers = Signed.Public(pins.Servers);
        _ = Signed.Read<Pass>(pass, "pass", s.Fresh[0]);
        _ = Signed.Read<News>(news, "news", s.Fresh[1]);
        _ = Signed.Read<ServerList>(servers, "servers", s.Fresh[2]);
        Refuse(() => Signed.Read<Pass>(pass, "pass", s.Old[0]));
        Refuse(() => Signed.Read<News>(news, "news", s.Old[1]));
        Refuse(() => Signed.Read<ServerList>(servers, "servers", s.Old[2]));
        Console.WriteLine("PASS signed key history, stale and foreign pins, retired pass/news/directory");
    }
}
