using System.Globalization;
using System.Threading.RateLimiting;

static class Traffic
{
    static int Setting(string name, int fallback, int max)
    {
        var value = Environment.GetEnvironmentVariable(name);
        if (value == null) return fallback;
        if (int.TryParse(value, out int n) && n > 0 && n <= max) return n;
        throw new InvalidOperationException($"{name} must be between 1 and {max}");
    }

    public static void Add(WebApplicationBuilder builder)
    {
        var logins = Setting("VICE_LOGIN_LIMIT", 180, 1_000_000);
        var requests = Setting("VICE_REQUEST_LIMIT", 600, 1_000_000);
        var seconds = Setting("VICE_WINDOW_SECONDS", 10, 3600);
        var maxInFlight = Setting("VICE_MAX_INFLIGHT", 128, 100_000);
        builder.Services.AddRateLimiter(options =>
        {
            var capacity = PartitionedRateLimiter.Create<HttpContext, string>(_ =>
                RateLimitPartition.GetConcurrencyLimiter("public", _ => new()
                {
                    PermitLimit = maxInFlight,
                    QueueLimit = 0
                }));
            var windows = PartitionedRateLimiter.Create<HttpContext, (bool Login, int Peer)>(h =>
            {
                var ip = h.Connection.RemoteIpAddress;
                if (ip?.IsIPv4MappedToIPv6 == true) ip = ip.MapToIPv4();
                // Bound memory under peer churn. Colliding addresses share a budget.
                var peer = HashCode.Combine(ip) & 0x3fff;
                var login = (h.GetEndpoint() as RouteEndpoint)?.RoutePattern.RawText is "/v1/token" or "/v1/refresh";
                return RateLimitPartition.GetFixedWindowLimiter((login, peer), _ => new()
                {
                    PermitLimit = login ? logins : requests,
                    Window = TimeSpan.FromSeconds(seconds),
                    QueueLimit = 0
                });
            });
            options.GlobalLimiter = PartitionedRateLimiter.CreateChained(capacity, windows);
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            options.OnRejected = async (context, stop) =>
            {
                var response = context.HttpContext.Response;
                var retry = context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var delay)
                    ? Math.Max(1, (int)Math.Ceiling(delay.TotalSeconds)) : 1;
                response.Headers.RetryAfter = retry.ToString(CultureInfo.InvariantCulture);
                await response.WriteAsJsonAsync(new { error = "slow-down" }, stop);
            };
        });
    }

    public static void Use(WebApplication app, int staff) =>
        app.UseWhen(h => h.Connection.LocalPort != staff, branch => branch.UseRateLimiter());
}
