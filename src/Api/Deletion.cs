static class Deletion
{
    public sealed record Wish(Guid RequestId);
    public sealed record Stay(Guid RequestId, Guid Deletion);
    public sealed record StaffCommand(Guid RequestId, Guid Target, string Actor, Guid? Deletion = null);

    public static void Map(WebApplication app)
    {
        app.MapPost("/v1/me/delete", (HttpContext h, Wish body, Store store) =>
            store.Run(h, db => Lock(db, body.RequestId)));
        app.MapPost("/v1/me/stay", (HttpContext h, Stay body, Store store) =>
            store.Run(h, async db => await Cancel(db, await db.Player(true), body, null)));
        app.MapPost("/v1/staff/delete", (HttpContext h, StaffCommand body, Store store) =>
            store.Run(h.RequireActor(body.Actor), db => DeleteNow(db, body)));
        app.MapPost("/v1/staff/stay", (HttpContext h, StaffCommand body, Store store) =>
            store.Run(h.RequireActor(body.Actor), db => Cancel(db, body.Target, new Stay(body.RequestId,
                body.Deletion ?? throw new Fault("bad-request")), body.Actor)));
    }

    static async Task<object> Lock(Db db, Guid requestId)
    {
        var account = await db.Player(true);
        var input = new { action = "lock", account };
        if (await db.Repeat(requestId, input) is Guid previous)
        {
            var original = await db.Scalar<long>("select due from requests where id=$1", requestId);
            return new { deletion = previous, due = original, repeated = true };
        }
        var owned = await db.Rows("select id from cities where owner=$1 and not closed", r => r.GetGuid(0), account);
        if (owned.Count > 0) throw new Fault("owns-community", 409, owned);

        var deletion = await db.Scalar<Guid>("select deletion from accounts where id=$1", account);
        var repeated = deletion != Guid.Empty;
        if (!repeated)
        {
            deletion = Guid.NewGuid();
            await db.Exec("update accounts set deletion=$2,due=$3 where id=$1",
                account, deletion, db.Now + 7 * 86400);
            await Passes.Notify(db, account, "locked", deletion: deletion);
        }
        var due = await db.Scalar<long>("select due from accounts where id=$1", account);
        await db.Remember(requestId, input, deletion, due);
        return new { deletion, due, repeated };
    }

    static async Task<object> Cancel(Db db, Guid account, Stay body, string? staff)
    {
        var input = new { action = "stay", account, body, staff };
        if (await db.Repeat(body.RequestId, input) is Guid previous)
            return new { cancelled = previous, repeated = true };
        if (await db.Exec("""
            update accounts set deletion=null,due=null where id=$1 and deletion=$2 and due>$3
            """, account, body.Deletion, db.Now) != 1)
            throw new Fault("no-such-deletion", 409);
        await Passes.Notify(db, account, "deletion-cancelled", deletion: body.Deletion);
        await db.Remember(body.RequestId, input, body.Deletion);
        return new { cancelled = body.Deletion, repeated = false };
    }

    static async Task<object> DeleteNow(Db db, StaffCommand body)
    {
        var input = new { action = "erase", body };
        if (await db.Repeat(body.RequestId, input) is Guid previous)
            return new { removed = previous, repeated = true };
        var deletion = await db.Scalar<Guid>("select deletion from accounts where id=$1", body.Target);
        if (deletion == Guid.Empty) deletion = Guid.NewGuid();
        await Erase(db, body.Target, deletion);
        await db.Remember(body.RequestId, input, deletion);
        return new { removed = deletion, repeated = false };
    }

    static async Task Erase(Db db, Guid account, Guid deletion)
    {
        if (await db.Exec("""
            insert into retained select id,fingerprint,$2 from accounts where id=$1
            """, account, db.Now + 30 * 86400) == 0)
            throw new Fault("no-such-account", 404);
        await Passes.Notify(db, account, "gone", deletion: deletion);
        await db.Exec("delete from heartbeats where city in (select id from cities where owner=$1)", account);
        await db.Exec("update cities set owner=null,closed=true,secret='' where owner=$1", account);
        await db.Exec("delete from player_keys where account=$1", account);
        await db.Exec("delete from members where account=$1", account);
        await db.Exec("delete from accounts where id=$1", account);
    }

    public static Task<bool> HasExpired(Sql sql, long now) => sql.Scalar<bool>("""
        select exists(select from accounts where due<=$1)
            or exists(select from retained r where keep_until<=$1 and not exists
                (select from active_bans b where b.fingerprint=r.fingerprint))
        """, now);

    public static async Task Expire(Db db)
    {
        var due = await db.Rows("select id,deletion from accounts where due<=$1 order by id",
            r => (Id: r.GetGuid(0), Deletion: r.GetGuid(1)), db.Now);
        foreach (var row in due) await Erase(db, row.Id, row.Deletion);
        await db.Exec("""
            delete from retained r where keep_until<=$1 and not exists
            (select from active_bans b where b.fingerprint=r.fingerprint)
            """, db.Now);
    }
}

sealed partial class Cleanup(Store store, ILogger<Cleanup> log) : BackgroundService
{
    [LoggerMessage(Level = LogLevel.Warning, Message = "Cleanup deferred: {Type}")]
    partial void Deferred(string type);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(30));
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                await store.Sweep(async db =>
                {
                    await db.Exec("delete from sessions where coalesce(refresh_expires,expires)<=$1", db.Now);
                    return await db.Exec("delete from bans where until_at<=$1 or lifted_by is not null", db.Now);
                }, stoppingToken);
            }
            catch (Exception e) { Deferred(e.GetType().Name); }
        }
    }
}
