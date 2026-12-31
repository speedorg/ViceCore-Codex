using System.Globalization;
using System.Net;
using System.Text.Json;
using Npgsql;

static class Program
{
    static string Setting(string name) => Environment.GetEnvironmentVariable(name)
        ?? throw new InvalidOperationException($"Missing {name}");

    static async Task<int> Main(string[] args)
    {
        try
        {
            if (args is ["root", var file])
            {
                Rotation.Root(file);
                return 0;
            }
            var path = Setting("VICE_KEYS");
            if (args is ["keygen"])
            {
                Secrets.Generate(path);
                return 0;
            }
            using var keys = new Secrets(path);
            if (args is ["rotate", var root, var output])
            {
                Rotation.Prepare(path, keys, root, output);
                return 0;
            }
            using var store = new Store(Setting("VICE_DB"), Setting("VICE_JOURNAL"), keys);
            if (args is ["init" or "restore" or "check" or "activate"])
            {
                Console.WriteLine(JsonSerializer.Serialize(await store.Maintain(args[0])));
                return 0;
            }
            if ((args.Length != 0 && args is not ["preview"]) || Setting("VICE_MODE") != "stand-in")
                throw new InvalidOperationException("This build only supports VICE_MODE=stand-in");
            await store.Maintain("check");
            Serve(store, keys, args is ["preview"]);
            return 0;
        }
        catch (InvalidOperationException e)
        {
            Console.Error.WriteLine(e.Message);
            return 1;
        }
        catch (Exception e) when (e is NpgsqlException or IOException or FormatException or
            System.Security.Cryptography.CryptographicException or ArgumentException)
        {
            Console.Error.WriteLine($"Check database and key configuration ({e.GetType().Name}).");
            return 1;
        }
    }

    static void Serve(Store store, Secrets keys, bool preview)
    {
        var builder = WebApplication.CreateBuilder();
        int port = int.Parse(Setting("VICE_PORT"), CultureInfo.InvariantCulture);
        int staff = int.Parse(Setting("VICE_STAFF_PORT"), CultureInfo.InvariantCulture);
        if (port == staff) throw new InvalidOperationException("Separate player and staff ports required");
        builder.WebHost.ConfigureKestrel(k =>
        {
            if (preview) k.Listen(IPAddress.Any, port);
            else
            {
                k.Listen(IPAddress.Loopback, port);
                k.Listen(IPAddress.Loopback, staff);
            }
            k.AddServerHeader = false;
            k.Limits.MaxRequestBodySize = 16_384;
        });
        builder.Services.ConfigureHttpJsonOptions(o =>
        {
            o.SerializerOptions.AllowDuplicateProperties = false;
            o.SerializerOptions.RespectRequiredConstructorParameters = true;
            o.SerializerOptions.RespectNullableAnnotations = true;
        });
        builder.Services.AddSingleton(store);
        builder.Services.AddSingleton<LoginQueue>();
        builder.Services.AddHostedService<Cleanup>();
        builder.Logging.SetMinimumLevel(LogLevel.Warning);
        Traffic.Add(builder);
        var app = builder.Build();
        Monitoring.Use(app);
        app.UseApiErrors(staff, keys);
        Traffic.Use(app, staff);
        MapRoutes(app, keys);
        app.Run();
    }

    static void MapRoutes(WebApplication app, Secrets keys)
    {
        app.MapGet("/v1/keys", (HttpContext h, Store s) => s.Read(h, _ => Task.FromResult<object>(keys.PublicKeys)));
        app.MapGet("/v1/keyset", (HttpContext h, Store s) => s.Read(h, _ =>
            Task.FromResult<object>(new { keyset = keys.Document ?? throw new Fault("not-found", 404) })));
        app.MapGet("/", (HttpContext h, Store s) => s.Read(h, db => Task.FromResult<object>(new
        {
            service = "ViceCore API",
            mode = "stand-in",
            epoch = db.Epoch,
            time = db.Now,
            health = "/v1/well",
            servers = "/v1/servers",
            publicKeys = "/v1/keys"
        })));
        app.MapGet("/v1/well", (HttpContext h, Store s) =>
            s.Read(h, db => Task.FromResult<object>(new { epoch = db.Epoch, time = db.Now })));
        Accounts.Map(app);
        Communities.Map(app);
        Passes.Map(app);
        Bans.Map(app);
        Deletion.Map(app);
    }
}
