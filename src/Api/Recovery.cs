using System.Diagnostics.CodeAnalysis;
using Npgsql;

sealed class Recovery(Secrets keys)
{
    internal sealed record Entry(long Seq, long Epoch, string Previous, string Body, string Mac)
    {
        internal static Entry Read(NpgsqlDataReader r) =>
            new(r.GetInt64(0), r.GetInt64(1), r.GetString(2), r.GetString(3), r.GetString(4));

        internal Task Save(Sql main, bool sent) => main.Exec("""
            insert into head values(true,$1,$2,$3,$4,$5,$6)
            on conflict(singleton) do update set seq=$1,epoch=$2,previous=$3,body=$4,mac=$5,sent=$6
            """, Seq, Epoch, Previous, Body, Mac, sent);

        internal Task Append(Sql sink) => sink.Exec(
            "insert into journal values($1,$2,$3,$4,$5)", Seq, Epoch, Previous, Body, Mac);
    }

    readonly JournalKeys signers = new(keys);

    Entry Create(long seq, long epoch, string previous, string body) =>
        new(seq, epoch, previous, body, signers.Sign(keys, signers.Current, seq, epoch, previous, body));

    static void Require([DoesNotReturnIf(false)] bool valid)
    {
        if (!valid) throw new InvalidOperationException("Database and journal do not match");
    }

    void Verify(Entry row) => Require(row.Mac == signers.Sign(keys, signers.Generation(row.Mac),
        row.Seq, row.Epoch, row.Previous, row.Body));

    public async Task<Entry> Activate(Sql main, Entry head)
    {
        Require(signers.Current > 0);
        if (signers.Generation(head.Mac) == signers.Current) return head;
        var next = Create(checked(head.Seq + 1), head.Epoch, head.Mac, "[]");
        await next.Save(main, false);
        return next;
    }

    static async Task Validate(Sql main, Sql sink)
    {
        // Existing pooled sessions can outlive ALTER DATABASE ... ALLOW_CONNECTIONS false.
        Require(await main.Scalar<bool>("""
            select datallowconn and to_regclass('public.journal') is null and not exists(select from changes)
            from pg_database where datname=current_database()
            """));
        Require(await sink.Scalar<bool>("""
            select datallowconn and to_regclass('public.head') is null
            from pg_database where datname=current_database()
            """));
    }

    async Task<(Entry Head, bool Sent, Entry? Tip)> Inspect(Sql main, Sql sink)
    {
        var (head, sent) = (await main.Rows("select seq,epoch,previous,body,mac,sent from head",
            r => (Entry.Read(r), r.GetBoolean(5)))).Single();
        Verify(head);
        var tip = (await sink.Rows("select * from journal order by seq desc limit 1", Entry.Read)).SingleOrDefault();
        if (tip != null) Verify(tip);
        return (head, sent, tip);
    }

    public async Task<long?> ConfirmedEpoch(Sql main, Sql sink)
    {
        await Validate(main, sink);
        var (head, sent, tip) = await Inspect(main, sink);
        if (!sent) return null;
        Require(head == tip && signers.Generation(head.Mac) == signers.Current);
        return head.Epoch;
    }

    public async Task<Entry> Align(Sql main, Sql sink, string mode)
    {
        await Validate(main, sink);
        if (mode == "init")
        {
            Require(signers.Current == 0);
            Require(!await main.Scalar<bool>("select exists(select from head)"));
            Require(!await sink.Scalar<bool>("select exists(select from journal)"));
            var first = Create(1, 1, Tokens.New(), "[]");
            await first.Save(main, false);
            return first;
        }

        bool restore = mode == "restore";
        var (head, sent, tip) = await Inspect(main, sink);
        tip = await ConfirmPending(sink, head, sent, tip);
        Require(tip == head || restore && tip.Seq > head.Seq);
        var generation = signers.Generation(tip.Mac);
        Require(generation == signers.Current || mode == "activate" && generation == signers.Current - 1);
        if (mode is "check" or "activate" || restore)
            await VerifyAndReplay(main, sink, head, tip);
        if (!restore)
        {
            if (!sent) await main.Exec("update head set sent=true");
            return head;
        }

        var next = Create(checked(tip.Seq + 1), checked(tip.Epoch + 1), tip.Mac, "[]");
        await next.Append(sink);
        await main.Exec("truncate sessions,heartbeats,changes");
        await next.Save(main, true);
        return next;
    }

    static async Task<Entry> ConfirmPending(Sql sink, Entry head, bool sent, Entry? tip)
    {
        if (head.Seq == (tip?.Seq ?? 0) + 1)
        {
            Require(!sent);
            Require(tip == null ? head.Seq == 1 : head.Previous == tip.Mac && head.Epoch == tip.Epoch);
            await head.Append(sink);
            return head;
        }
        Require(tip != null);
        return tip;
    }

    async Task VerifyAndReplay(Sql main, Sql sink, Entry head, Entry tip)
    {
        Entry? last = null;
        do
        {
            var batch = await sink.Rows("select * from journal where seq>$1 order by seq limit 256",
                Entry.Read, last?.Seq ?? 0);
            Require(batch.Count > 0);
            foreach (var row in batch)
            {
                Verify(row);
                Require(row.Seq == (last?.Seq ?? 0) + 1);
                Require(last == null ? row.Epoch == 1 : row.Previous == last.Mac &&
                    (row.Epoch == last.Epoch || row.Epoch == last.Epoch + 1));
                if (row.Seq == head.Seq) Require(row == head);
                if (row.Seq > head.Seq) await main.Exec("select replay($1::jsonb)", row.Body);
                last = row;
            }
        } while (last != tip);
    }

    public async Task<Entry> Stage(Db db, Entry head)
    {
        var body = await db.Scalar<string>("select jsonb_agg(delta order by ord)::text from changes");
        if (body == null && !db.SessionChange) return head;
        var next = Create(checked(head.Seq + 1), head.Epoch, head.Mac, body ?? "[]");
        await db.Exec("delete from changes");
        await next.Save(db, false);
        return next;
    }
}
