sealed class LoginQueue(Store store)
{
    sealed class Request(string id, CancellationToken stop)
    {
        public readonly TaskCompletionSource<object> Reply = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public object? Result;
        public Fault? Refusal;

        public async Task Apply(Db db, bool grouped)
        {
            if (stop.IsCancellationRequested)
            {
                Reply.TrySetCanceled(stop);
                return;
            }
            if (grouped) await db.Exec("savepoint login");
            try { Result = await Accounts.Login(db, id); }
            catch (Fault e)
            {
                if (grouped) await db.Exec("rollback to login");
                Refusal = e;
            }
        }

        public void Finish(Exception? failure)
        {
            if ((failure ?? Refusal) is Exception error) Reply.TrySetException(error);
            else if (Result != null) Reply.TrySetResult(Result);
        }
    }

    readonly Queue<Request> pending = new();
    bool running;

    public int Pending { get { lock (pending) return pending.Count; } }

    public Task<object> Enqueue(string id, CancellationToken stop)
    {
        var request = new Request(id, stop);
        lock (pending)
        {
            pending.Enqueue(request);
            if (running) return request.Reply.Task;
            running = true;
        }
        _ = Drain();
        return request.Reply.Task;
    }

    // Never delay a lone caller. Only coalesce logins already waiting behind a write.
    async Task Drain()
    {
        var group = new List<Request>(16);
        while (true)
        {
            group.Clear();
            lock (pending)
            {
                if (pending.Count == 0)
                {
                    running = false;
                    return;
                }
                while (group.Count < 16 && pending.TryDequeue(out var item)) group.Add(item);
            }

            Exception? failure = null;
            try
            {
                await store.CommitLogins(async db =>
                {
                    foreach (var item in group) await item.Apply(db, group.Count > 1);
                    return group.Count;
                });
            }
            catch (Exception error) { failure = error; }
            foreach (var item in group) item.Finish(failure);
        }
    }
}
