using Npgsql;

sealed class Store(string primary, string journal, Secrets keys) : IDisposable
{
    readonly Recovery history = new(keys);
    readonly Admission shared = new(8);
    readonly Admission writer = new(1);
    long retries;

    public object Activity() => new
    {
        shared = shared.Snapshot(),
        writer = writer.Snapshot(),
        retriedAsWriter = Interlocked.Read(ref retries)
    };

    readonly NpgsqlDataSource game = NpgsqlDataSource.Create(primary);
    readonly NpgsqlDataSource journalDb = NpgsqlDataSource.Create(new NpgsqlConnectionStringBuilder(journal)
    {
        Multiplexing = false,
        NoResetOnClose = false,
        Enlist = false
    }.ConnectionString);

    public void Dispose()
    {
        game.Dispose();
        journalDb.Dispose();
        shared.Dispose();
        writer.Dispose();
    }

    public Task<object> CommitLogins(Func<Db, Task<object>> action) => Execute("login", action);

    public Task<object> Run(HttpContext h, Func<Db, Task<object>> action) =>
        Execute("request", action, h.Bearer(), h.RequestAborted);

    public Task<object> Read(HttpContext h, Func<Db, Task<object>> action) =>
        ReadOrWrite(h, async (db, _) => await action(db));

    public Task<object> Heartbeat(HttpContext h, Func<Db, Task<object>> action) =>
        Shared(h, async (db, _) => await action(db), heartbeat: true);

    public Task<object> ReadOrWrite(HttpContext h, Func<Db, bool, Task<object?>> action) =>
        Shared(h, action, heartbeat: false);

    async Task<object> Shared(HttpContext h, Func<Db, bool, Task<object?>> action, bool heartbeat)
    {
        await shared.Enter(h.RequestAborted);
        try
        {
            var result = await TryShared(h.Bearer(), action, heartbeat);
            if (result != null) return result;
        }
        finally { shared.Release(); }

        // Release both shared locks before retrying the entire operation as a writer.
        Interlocked.Increment(ref retries);
        return await Run(h, async db => await action(db, true)
            ?? throw new InvalidOperationException("Writer returned no result"));
    }

    async Task<object?> TryShared(string bearer, Func<Db, bool, Task<object?>> action, bool heartbeat)
    {
        await using var db = await game.OpenConnectionAsync();
        await using var log = await journalDb.OpenConnectionAsync();
        var main = new Sql(db);
        var sink = new Sql(log);
        await using var journalTx = await log.BeginTransactionAsync(System.Data.IsolationLevel.ReadCommitted);
        await sink.Exec("set transaction read only; select pg_advisory_xact_lock_shared(482107)");
        await using var tx = await db.BeginTransactionAsync(System.Data.IsolationLevel.ReadCommitted);
        await main.Exec(heartbeat
            ? "select pg_advisory_xact_lock_shared(482108)"
            : "set transaction read only; select pg_advisory_xact_lock_shared(482108)");
        var epoch = await history.ConfirmedEpoch(main, sink);
        if (epoch == null) return null;

        var now = await main.Scalar<long>("select game_time()");
        if (await Deletion.HasExpired(main, now)) return null;
        var context = new Db(db, keys, bearer, epoch.Value, now);
        var result = await action(context, false);
        // Heartbeats may update only the unlogged table. Durable changes require the writer.
        if (heartbeat && (context.SessionChange || await main.Scalar<bool>("select exists(select from changes)")))
            throw new InvalidOperationException("Durable change during heartbeat");
        await tx.CommitAsync();
        await journalTx.CommitAsync();
        return result;
    }

    public Task<object> Maintain(string mode) => mode is "init" or "restore" or "check" or "activate"
        ? Execute(mode) : throw new ArgumentException("Unknown maintenance command");

    public Task<object> Sweep(Func<Db, Task<object>> action, CancellationToken stop) =>
        Execute("sweep", action, waiting: stop);

    async Task<object> Execute(string mode, Func<Db, Task<object>>? action = null,
        string bearer = "", CancellationToken waiting = default)
    {
        // Cancellation stops at the first database command. A disconnected caller must not interrupt journal confirmation.
        await writer.Enter(waiting);
        try
        {
            await using var db = await game.OpenConnectionAsync(waiting);
            await using var log = await journalDb.OpenConnectionAsync(waiting);
            var sink = new Sql(log);
            bool completed = false;
            try
            {
                await sink.Exec("set synchronous_commit=on; select pg_advisory_lock(482107)");
                var result = await Commit(db, sink, mode, action, bearer);
                completed = true;
                return result;
            }
            finally { await Unlock(sink, completed); }
        }
        finally { writer.Release(); }
    }

    async Task Unlock(Sql sink, bool completed)
    {
        try
        {
            if (!await sink.Scalar<bool>("select pg_advisory_unlock(482107)"))
                throw new InvalidOperationException("Lost journal lock");
        }
        catch
        {
            // Discard the pooled session. Preserve any original commit or connection failure.
            journalDb.Clear();
            if (completed) throw;
        }
    }

    async Task<object> Commit(NpgsqlConnection connection, Sql sink, string mode,
        Func<Db, Task<object>>? action, string bearer)
    {
        var main = new Sql(connection);
        await using var tx = await connection.BeginTransactionAsync();
        await main.Exec("set local synchronous_commit=on; select pg_advisory_xact_lock(482108)");
        var head = await history.Align(main, sink, mode);
        var next = mode == "activate" ? await history.Activate(main, head) : head;
        object result = new { next.Seq, next.Epoch };
        if (action != null)
        {
            var now = await main.Scalar<long>("select game_time()");
            var db = new Db(connection, keys, bearer, head.Epoch, now);
            await Deletion.Expire(db);
            result = await action(db);
            next = await history.Stage(db, head);
        }
        await tx.CommitAsync();
        if (mode == "init" || next != head)
        {
            await next.Append(sink);
            if (await main.Exec("update head set sent=true where not sent and mac=$1", next.Mac) != 1)
                throw new InvalidOperationException("Lost journal acknowledgement");
        }
        return result;
    }
}
