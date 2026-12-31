using System.Globalization;

static class Accounts
{
    public sealed record TestLogin(string SteamId);
    public sealed record Renewal(string RefreshToken);
    sealed record Session(Guid Account, string Token, long Expires, string RefreshToken,
        long RefreshExpires, Guid? Deletion, long? Due);

    const long AccessLifetime = 15 * 60;
    const long SessionLifetime = 30 * 86400;

    public static void Map(WebApplication app)
    {
        app.MapPost("/v1/token", (HttpContext h, TestLogin body, LoginQueue logins) =>
            logins.Enqueue(body.SteamId, h.RequestAborted));
        app.MapPost("/v1/refresh", (HttpContext h, Renewal body, Store store) =>
            store.Run(h, db => Refresh(db, body.RefreshToken)));
        app.MapPost("/v1/me", (HttpContext h, Store store) =>
            store.Read(h, async db => new { account = await db.Player(true) }));
        app.MapPost("/v1/logout", (HttpContext h, Store store) =>
            store.Run(h, db => Logout(db, false)));
        app.MapPost("/v1/logout-all", (HttpContext h, Store store) =>
            store.Run(h, db => Logout(db, true)));
    }

    internal static async Task<object> Login(Db db, string steamId)
    {
        if (!ulong.TryParse(steamId, NumberStyles.None, CultureInfo.InvariantCulture, out var number) ||
            number == 0 || number.ToString(CultureInfo.InvariantCulture) != steamId)
            throw new Fault("ticket-bad");
        var fp = db.Fingerprint(steamId);
        var ban = (await db.Rows("select id,until_at from active_bans where fingerprint=$1",
            r => new { ban = r.GetGuid(0), until = r.IsDBNull(1) ? (long?)null : r.GetInt64(1) }, fp))
            .SingleOrDefault();
        if (ban != null) throw new Fault("banned", 403, ban);

        var existing = (await db.Rows("select id,deletion,due from accounts where fingerprint=$1",
            r => new
            {
                Id = r.GetGuid(0),
                Deletion = r.IsDBNull(1) ? (Guid?)null : r.GetGuid(1),
                Due = r.IsDBNull(2) ? (long?)null : r.GetInt64(2)
            }, fp)).SingleOrDefault();
        var account = existing?.Id ?? Guid.NewGuid();
        if (existing == null)
            await db.Exec("insert into accounts(id,fingerprint) values($1,$2)", account, fp);
        var token = Tokens.New();
        var refreshToken = Tokens.New();
        long expires = db.Now + AccessLifetime, refreshExpires = db.Now + SessionLifetime;
        await db.Exec("""
            insert into sessions(access_hash,account,expires,refresh_hash,refresh_expires)
            values($1,$2,$3,$4,$5)
            """, Tokens.Hash(token), account, expires, Tokens.Hash(refreshToken), refreshExpires);
        db.SessionChange = true;
        return new Session(account, token, expires, refreshToken, refreshExpires, existing?.Deletion, existing?.Due);
    }

    static async Task<object> Refresh(Db db, string previous)
    {
        var token = Tokens.New();
        var refreshToken = Tokens.New();
        var session = (await db.Rows("""
            update sessions s set access_hash=$2,refresh_hash=$3,expires=least(refresh_expires,$4)
            from accounts a where s.refresh_hash=$1 and s.refresh_expires>$5 and s.account=a.id
              and not exists(select from blocked where account=a.id)
            returning a.id,s.expires,s.refresh_expires,a.deletion,a.due
            """, r => new Session(r.GetGuid(0), token, r.GetInt64(1), refreshToken, r.GetInt64(2),
                r.IsDBNull(3) ? null : r.GetGuid(3), r.IsDBNull(4) ? null : r.GetInt64(4)),
                Tokens.Hash(previous), Tokens.Hash(token), Tokens.Hash(refreshToken),
                db.Now + AccessLifetime, db.Now)).SingleOrDefault();
        if (session == null) throw new Fault("session-over", 401);
        db.SessionChange = true;
        return session;
    }

    static async Task<object> Logout(Db db, bool all)
    {
        var account = await db.Player(true);
        if (all) await db.Exec("delete from sessions where account=$1", account);
        else await db.Exec("delete from sessions where access_hash=$1", Tokens.Hash(db.Bearer));
        db.SessionChange = true;
        return new { ended = true };
    }
}
