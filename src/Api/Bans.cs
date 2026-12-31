static class Bans
{
    public sealed record Ban(Guid RequestId, Guid Target, string Actor, string Reason, long? Until = null);
    public sealed record Lift(Guid RequestId, Guid Target, Guid Ban, string Actor);

    public static void Map(WebApplication app)
    {
        app.MapPost("/v1/staff/ban", (HttpContext h, Ban body, Store store) =>
            store.Run(h.RequireActor(body.Actor), db => Add(db, body)));
        app.MapPost("/v1/staff/unban", (HttpContext h, Lift body, Store store) =>
            store.Run(h.RequireActor(body.Actor), db => Remove(db, body)));
    }

    static async Task<object> Add(Db db, Ban body)
    {
        HttpPolicy.CheckCode(body.Reason);
        var input = new { action = "ban", body };
        if (await db.Repeat(body.RequestId, input) is Guid previous)
            return new { ban = previous, repeated = true };
        if (body.Until <= db.Now) throw new Fault("bad-request");
        string fp = await db.Scalar<string>("""
            select fingerprint from accounts where id=$1
            union all select fingerprint from retained where account=$1
            """, body.Target) ?? throw new Fault("no-such-account", 404);
        var ban = Guid.NewGuid();
        await db.Exec("""
            insert into bans(id,target,fingerprint,actor,reason,until_at) values($1,$2,$3,$4,$5,$6)
            """, ban, body.Target, fp, body.Actor, body.Reason, body.Until);
        await db.Exec("""
            delete from sessions s using accounts a where s.account=a.id and a.fingerprint=$1
            """, fp);
        await Publish(db, fp);
        await db.Remember(body.RequestId, input, ban);
        return new { ban, repeated = false };
    }

    static async Task<object> Remove(Db db, Lift body)
    {
        var input = new { action = "unban", body };
        if (await db.Repeat(body.RequestId, input) is Guid previous)
            return new { ban = previous, repeated = true };
        var fp = await db.Scalar<string>("""
            update bans set lifted_by=$3 where id=$1 and target=$2 and lifted_by is null
                and (until_at is null or until_at>$4) returning fingerprint
            """, body.Ban, body.Target, body.Actor, db.Now) ?? throw new Fault("no-such-ban", 404);
        await Publish(db, fp);
        await db.Remember(body.RequestId, input, body.Ban);
        return new { ban = body.Ban, repeated = false };
    }

    static async Task Publish(Db db, string fp)
    {
        var account = await db.Scalar<Guid>("select id from accounts where fingerprint=$1", fp);
        if (account == Guid.Empty) return;
        var active = await db.Rows("select until_at from active_bans where fingerprint=$1",
            r => r.IsDBNull(0) ? (long?)null : r.GetInt64(0), fp);
        await Passes.Notify(db, account, active.Count > 0 ? "banned" : "unbanned", active.SingleOrDefault());
    }
}
