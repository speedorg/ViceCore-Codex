using System.Net;
using Vice;

static class Communities
{
    public record Register(Guid RequestId, string Name, string CityKey);
    public record Rotate(Guid RequestId, Guid City, string CityKey);
    public record Close(Guid RequestId, Guid City);
    public record Heartbeat(Guid City, int Port, int Players = 0, string Region = "");

    public static void Map(WebApplication app)
    {
        app.MapPost("/v1/communities/register", (HttpContext h, Register body, Store store) =>
            store.Run(h, db => RegisterCity(db, body)));
        app.MapPost("/v1/communities/new-key", (HttpContext h, Rotate body, Store store) =>
            store.Run(h, db => Edit(db, body.RequestId, body.City, body.CityKey, false)));
        app.MapPost("/v1/communities/close", (HttpContext h, Close body, Store store) =>
            store.Run(h, db => Edit(db, body.RequestId, body.City, null, true)));
        app.MapPost("/v1/alive", (HttpContext h, Heartbeat body, Store store) =>
            store.Heartbeat(h, db => Alive(db, body, h.Connection.RemoteIpAddress)));
        app.MapGet("/v1/servers", (HttpContext h, Store store) => store.Read(h, List));
    }

    public static void ValidateKey(string? key)
    {
        if (string.IsNullOrEmpty(key) || key.Length > 256) throw new Fault("bad-key");
        try { Signed.Public(key).Dispose(); }
        catch (FormatException) { throw new Fault("bad-key"); }
    }

    public static async Task Authenticate(Db db, Guid city)
    {
        if (!await db.Scalar<bool>("select exists(select from cities where id=$1 and secret=$2 and not closed)",
                city, Tokens.Hash(db.Bearer)))
            throw new Fault("bad-key", 403);
    }

    static async Task<object> RegisterCity(Db db, Register body)
    {
        var owner = await db.Player();
        if (string.IsNullOrWhiteSpace(body.Name) || body.Name.Length > 40 || body.Name.Any(char.IsControl))
            throw new Fault("bad-name");
        ValidateKey(body.CityKey);
        var input = new { action = "register", owner, body };
        if (await db.Repeat(body.RequestId, input) is Guid existing)
            return new { city = existing, repeated = true, secret = (string?)null };

        if (await db.Scalar<long>("select count(*) from cities where owner=$1 and not closed", owner) >= 3)
            throw new Fault("too-many");
        var city = Guid.NewGuid();
        var secret = Tokens.New();
        await db.Exec("insert into cities(id,owner,name,city_key,secret) values($1,$2,$3,$4,$5)",
            city, owner, body.Name.Trim(), body.CityKey, Tokens.Hash(secret));
        await db.Remember(body.RequestId, input, city);
        return new { city, repeated = false, secret };
    }

    static async Task<object> Edit(Db db, Guid requestId, Guid city, string? cityKey, bool close)
    {
        var owner = await db.Player();
        var input = new { action = close ? "close" : "new-key", owner, city, cityKey };
        if (await db.Repeat(requestId, input) is Guid previous)
            return new { city = previous, repeated = true, secret = (string?)null };

        string? secret = null;
        int changed;
        if (close)
            changed = await db.Exec("update cities set owner=null,closed=true,secret='' where id=$1 and owner=$2 and not closed",
                city, owner);
        else
        {
            ValidateKey(cityKey);
            secret = Tokens.New();
            changed = await db.Exec("update cities set city_key=$3,secret=$4 where id=$1 and owner=$2 and not closed",
                city, owner, cityKey, Tokens.Hash(secret));
        }
        if (changed == 0) throw new Fault("not-yours", 403);
        await db.Exec("delete from heartbeats where city=$1", city);
        await db.Remember(requestId, input, city);
        return new { city, repeated = false, secret };
    }

    static async Task<object> Alive(Db db, Heartbeat body, IPAddress? ip)
    {
        await Authenticate(db, body.City);
        if (ip is null || body.Port is < 1 or > 65535 || body.Players is < 0 or > 65535 ||
            body.Region is null || body.Region.Length > 32 || body.Region.Any(char.IsControl))
            throw new Fault("bad-request");
        var address = "ip:" + new IPEndPoint(ip.IsIPv4MappedToIPv6 ? ip.MapToIPv4() : ip, body.Port);
        await db.Exec("""
            insert into heartbeats(city,seen,address,players,region) values($1,$2,$3,$4,$5)
            on conflict(city) do update set seen=$2,address=$3,players=$4,region=$5
            where heartbeats.seen <= excluded.seen
            """, body.City, db.Now, address, body.Players, body.Region);
        return new { interval = 30 };
    }

    static async Task<object> List(Db db)
    {
        var items = await db.Rows("""
            select c.id,c.name,c.city_key,h.address,h.players,h.region
            from cities c join heartbeats h on h.city=c.id
            where not c.closed and h.seen>$1 and not exists(select from blocked where account=c.owner)
            order by h.players desc,c.id limit 1000
            """, r => new Listing(r.GetGuid(0), r.GetString(1), r.GetString(2), r.GetString(3),
                r.GetInt32(4), r.GetString(5)), db.Now - 90);
        return new { servers = db.Sign("servers", new ServerList(db.Now, db.Epoch, items.ToArray())) };
    }
}
