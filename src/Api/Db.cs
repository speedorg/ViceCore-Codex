using Npgsql;
using System.Text.Json;

sealed class Fault(string error, int status = 400, object? detail = null) : Exception(error)
{
    public int Status => status;
    public object? Detail => detail;
}

class Sql(NpgsqlConnection connection)
{
    NpgsqlCommand Command(string sql, object?[] args)
    {
        var cmd = new NpgsqlCommand(sql, connection);
        foreach (var value in args)
            cmd.Parameters.Add(new NpgsqlParameter { Value = value ?? DBNull.Value });
        return cmd;
    }

    public async Task<int> Exec(string sql, params object?[] args)
    {
        await using var cmd = Command(sql, args);
        return await cmd.ExecuteNonQueryAsync();
    }

    public async Task<T?> Scalar<T>(string sql, params object?[] args)
    {
        await using var cmd = Command(sql, args);
        var value = await cmd.ExecuteScalarAsync();
        return value is null or DBNull ? default : (T)value;
    }

    public async Task<List<T>> Rows<T>(string sql, Func<NpgsqlDataReader, T> map, params object?[] args)
    {
        await using var cmd = Command(sql, args);
        await using var reader = await cmd.ExecuteReaderAsync();
        var rows = new List<T>();
        while (await reader.ReadAsync()) rows.Add(map(reader));
        return rows;
    }
}

sealed class Db(NpgsqlConnection connection, Secrets keys, string bearer, long epoch, long now) : Sql(connection)
{
    public long Now => now;
    public long Epoch => epoch;
    public string Bearer => bearer;
    public string Fingerprint(string login) => keys.Mac("steam:" + login);
    public string Sign(string kind, object payload) => keys.Sign(kind, payload);
    public bool SessionChange { get; set; }

    public async Task<Guid> Player(bool allowLocked = false)
    {
        var rows = await Rows("""
            select a.id,a.deletion,a.due from sessions s join accounts a on a.id=s.account
            where s.access_hash=$1 and s.expires>$2
              and not exists(select from blocked where account=a.id)
            """, r => (Id: r.GetGuid(0), Deletion: r.GetValue(1), Due: r.GetValue(2)),
            Tokens.Hash(Bearer), Now);
        if (rows.Count == 0) throw new Fault("session-over", 401);
        var player = rows.Single();
        if (!allowLocked && player.Deletion is Guid deletion)
            throw new Fault("being-settled", 403, new { deletion, due = player.Due });
        return player.Id;
    }

    static string Digest(object input) => Tokens.Hash(JsonSerializer.Serialize(input));

    public async Task<Guid?> Repeat(Guid requestId, object input)
    {
        if (requestId == Guid.Empty) throw new Fault("bad-request");
        var rows = await Rows("select digest,result from requests where id=$1",
            r => (Digest: r.GetString(0), Result: r.GetGuid(1)), requestId);
        if (rows.Count == 0) return null;
        if (rows[0].Digest != Digest(input)) throw new Fault("bad-request", 409);
        return rows[0].Result;
    }

    public Task Remember(Guid requestId, object input, Guid result, long? due = null) =>
        Exec("insert into requests values($1,$2,$3,$4)", requestId, Digest(input), result, due);
}
