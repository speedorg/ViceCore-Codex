using System.Diagnostics;

sealed class Admission(int capacity) : IDisposable
{
    readonly SemaphoreSlim slots = new(capacity, capacity);
    int waiting;
    long waitTicks;

    public async Task Enter(CancellationToken stop)
    {
        if (slots.Wait(0, stop)) return;
        Interlocked.Increment(ref waiting);
        long start = Stopwatch.GetTimestamp();
        try { await slots.WaitAsync(stop); }
        finally
        {
            Interlocked.Add(ref waitTicks, Stopwatch.GetTimestamp() - start);
            Interlocked.Decrement(ref waiting);
        }
    }

    public void Dispose() => slots.Dispose();
    public void Release() => slots.Release();

    public object Snapshot() => new
    {
        capacity,
        active = capacity - slots.CurrentCount,
        waiting = Volatile.Read(ref waiting),
        waitMilliseconds = Interlocked.Read(ref waitTicks) * 1000d / Stopwatch.Frequency
    };
}
