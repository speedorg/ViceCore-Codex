using System.Diagnostics;

sealed class Monitoring
{
    const string Path = "/v1/staff/metrics";
    readonly long started = Stopwatch.GetTimestamp();
    readonly Lock sync = new();
    readonly Dictionary<int, long> byStatus = new() { [429] = 0, [503] = 0 };
    int inFlight;
    long completed;
    double totalMilliseconds, maxMilliseconds;

    public static void Use(WebApplication app)
    {
        var counters = new Monitoring();
        app.Use(counters.Measure);
        app.MapGet(Path, counters.Snapshot);
    }

    async Task Measure(HttpContext h, RequestDelegate next)
    {
        if (h.Request.Path.StartsWithSegments(Path))
        {
            await next(h);
            return;
        }

        var start = Stopwatch.GetTimestamp();
        lock (sync) inFlight++;
        int status = 500;
        try
        {
            await next(h);
            status = h.RequestAborted.IsCancellationRequested ? 499 : h.Response.StatusCode;
        }
        finally
        {
            double elapsed = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            lock (sync)
            {
                inFlight--;
                completed++;
                byStatus[status] = byStatus.GetValueOrDefault(status) + 1;
                totalMilliseconds += elapsed;
                maxMilliseconds = Math.Max(maxMilliseconds, elapsed);
            }
        }
    }

    object Snapshot(Store store, LoginQueue logins)
    {
        lock (sync)
            return new
            {
                uptimeSeconds = Stopwatch.GetElapsedTime(started).TotalSeconds,
                database = store.Activity(),
                queuedLogins = logins.Pending,
                inFlight,
                completed,
                totalMilliseconds,
                maxMilliseconds,
                byStatus = new Dictionary<int, long>(byStatus)
            };
    }
}
