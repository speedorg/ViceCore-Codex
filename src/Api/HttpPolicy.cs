using Npgsql;

static class HttpPolicy
{
    public static string Bearer(this HttpContext h)
    {
        var auth = h.Request.Headers.Authorization.ToString();
        return auth.StartsWith("Bearer ", StringComparison.Ordinal) ? auth[7..] : "";
    }

    public static void UseApiErrors(this WebApplication app, int staff, Secrets keys)
    {
        var authenticate = StaffDirectory.Load(keys);
        app.Use(async (h, next) =>
        {
            h.Response.Headers.CacheControl = "no-store";
            try
            {
                bool admin = h.Connection.LocalPort == staff;
                if (h.Request.Path.StartsWithSegments("/v1/staff") != admin)
                    throw new Fault("forbidden", 403);
                if (admin) h.Items[typeof(StaffDirectory)] = authenticate(h.Bearer());
                await next();
            }
            catch (OperationCanceledException) when (h.RequestAborted.IsCancellationRequested)
            {
                return;
            }
            catch (Fault e)
            {
                h.Response.StatusCode = e.Status;
                await h.Response.WriteAsJsonAsync(new { error = e.Message, detail = e.Detail });
            }
            catch (Exception e) when (e is NpgsqlException or InvalidOperationException or TimeoutException)
            {
                app.Logger.LogError("Unavailable {Type} {Code}", e.GetType().Name, (e as PostgresException)?.SqlState);
                h.Response.StatusCode = 503;
                h.Response.Headers.RetryAfter = "2";
                await h.Response.WriteAsJsonAsync(new { error = "try-again" });
            }
        });

        app.UseStatusCodePages(context =>
        {
            var response = context.HttpContext.Response;
            var error = response.StatusCode switch
            {
                404 => "not-found",
                405 => "method-not-allowed",
                413 => "too-large",
                415 => "unsupported-media-type",
                _ => "bad-request"
            };
            return response.WriteAsJsonAsync(new { error });
        });
    }
}
