static class Bans
{
    public record Ban(Guid RequestId, Guid Target, string Actor, string Reason, long? Until = null);
    public record Lift(Guid RequestId, Guid Target, Guid Ban, string Actor);

    public static void Map(WebApplication app)
    {
        app.MapPost("/v1/staff/ban", (HttpContext h, Ban body, Store store) =>
            store.Run(h.RequireActor(body.Actor), db => Add(db, body)));
        app.MapPost("/v1/staff/unban", (HttpContext h, Lift body, Store store) =>
            store.Run(h.RequireActor(body.Actor), db => Remove(db, body)));
    }

    public static void CheckCode(string value)
    {
        if (value is not { Length: >= 1 and <= 64 } ||
            !value.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_'))
            throw new Fault("bad-request");
    }

    static async Task<object> Add(Db db, Ban body)
    {
        CheckCode(body.Actor);
        CheckCode(body.Reason);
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
        CheckCode(body.Actor);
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
        await Notify(db, account, active.Count > 0 ? "banned" : "unbanned", active.SingleOrDefault());
    }

    public static Task Notify(Db db, Guid account, string kind, long? until = null, Guid? deletion = null) =>
        db.Exec("""
            insert into news(cursor,city,person,kind,until_at,deletion)
            select (select coalesce(max(cursor),0) from news) + row_number() over (order by city),
                city,person,$2,$3,substr(encode(sha256(uuid_send(person) || uuid_send($4::uuid)),'hex'),1,32)::uuid
            from members where account=$1
            """, account, kind, until, deletion);
}
