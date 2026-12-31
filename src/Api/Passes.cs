using Vice;

static class Passes
{
    public record Visit(Guid City, string PlayerKey);

    public static void Map(WebApplication app)
    {
        app.MapPost("/v1/pass", (HttpContext h, Visit body, Store store) =>
            store.ReadOrWrite(h, (db, canWrite) => Issue(db, body, canWrite)));
        app.MapGet("/v1/news", (HttpContext h, Guid city, long after, string ask, Store store) =>
            store.Read(h, db => Page(db, city, after, ask)));
    }

    static async Task<object?> Issue(Db db, Visit body, bool canWrite)
    {
        var account = await db.Player();
        Communities.ValidateKey(body.PlayerKey);
        var cityKey = await db.Scalar<string>("select city_key from cities where id=$1 and not closed", body.City)
            ?? throw new Fault("no-such-community", 404);

        var person = await db.Scalar<Guid>("""
            select person from members where account=$1 and city=$2 and player_key=$3
            """, account, body.City, body.PlayerKey);
        if (person == Guid.Empty)
        {
            if (!canWrite) return null;
            if (await db.Scalar<bool>("""
                select exists(select from player_keys where player_key=$1 and (account<>$2 or city<>$3))
                """, body.PlayerKey, account, body.City))
                throw new Fault("key-used-elsewhere");

            person = await db.Scalar<Guid>("""
                insert into members(account,city,person,player_key) values($1,$2,$3,$4)
                on conflict(account,city) do update set player_key=$4
                returning person
                """, account, body.City, Guid.NewGuid(), body.PlayerKey);
            await db.Exec("""
                insert into player_keys(player_key,account,city) values($1,$2,$3) on conflict do nothing
                """, body.PlayerKey, account, body.City);
        }

        var ticket = new Pass(body.City, person, body.PlayerKey, cityKey, db.Epoch, db.Now, db.Now + 72 * 3600);
        return new { pass = db.Sign("pass", ticket), cityKey, person };
    }

    static async Task<object> Page(Db db, Guid city, long after, string ask)
    {
        await Communities.Authenticate(db, city);
        if (after < 0 || ask.Length is < 1 or > 128 || ask.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '-' && c != '_'))
            throw new Fault("bad-request");
        if (after != 0 && !await db.Scalar<bool>("select exists(select from news where city=$1 and cursor=$2)", city, after))
            throw new Fault("orders-missing");

        var items = await db.Rows("""
            select cursor,person,kind,until_at,deletion from news
            where city=$1 and cursor>$2 order by cursor limit 500
            """, r => new Notice(r.GetInt64(0), r.GetGuid(1), r.GetString(2),
                r.IsDBNull(3) ? null : r.GetInt64(3), r.IsDBNull(4) ? null : r.GetGuid(4)), city, after);
        var next = items.Count == 0 ? after : items[^1].Cursor;
        return new { news = db.Sign("news", new News(city, db.Epoch, after, next, ask, db.Now, items.ToArray())) };
    }
}
