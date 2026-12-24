using System.Net;
using System.Text.Json.Serialization;
using Yorikado.Server;

// Maintenance cannot fall through to Kestrel or use the implicit working data directory.
if (args.Any(OfflineBackup.IsCommand)) return OfflineBackup.Run(args);

int port = 5077;
string directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
    "Yorikado", "Server", "0.6");
string[]? requestedIds = null;
bool setup = false, setupStations = false, stopOnEof = false;
for (int i = 0; i < args.Length; i++)
{
    if (args[i] == "--setup-operator" && !setup && !setupStations)
        setup = true;
    else if (args[i] == "--setup-stations" && !setupStations && !setup)
        setupStations = true;
    else if (args[i] == "--station-ids" && requestedIds == null && i + 1 < args.Length)
        requestedIds = args[++i].Split(',');
    else if (args[i] == "--stop-on-stdin-close" && !stopOnEof && Console.IsInputRedirected)
        stopOnEof = true;
    else if (args[i] == "--port" && i + 1 < args.Length && int.TryParse(args[i + 1], out int p) && p is >= 0 and <= 65535)
    {
        port = p;
        i++;
    }
    else if (args[i] == "--data-dir" && i + 1 < args.Length && !string.IsNullOrWhiteSpace(args[i + 1]))
        directory = Path.GetFullPath(args[++i]);
    else
    {
        Console.Error.WriteLine("Usage: Yorikado.Server [--setup-operator | --setup-stations [--station-ids 07,08,09,10,11]] [--port 5077] [--data-dir PATH]");
        Console.Error.WriteLine(OfflineBackup.Usage);
        return 2;
    }
}

if (requestedIds != null && !setupStations)
{
    Console.Error.WriteLine("--station-ids is only valid during offline --setup-stations.");
    return 2;
}

OperatorAccount account;
StationSet stationSet;
try
{
    if (setup) return OperatorAccount.Setup(directory);
    account = OperatorAccount.Load(directory);
    if (setupStations)
    {
        var ids = StationRoster.Normalize(requestedIds ?? StationRoster.DefaultPair);
        StationSet.Setup(directory, TimeProvider.System, ids);
        Console.WriteLine($"Stations {string.Join(", ", ids)} configured. Keep the files in profiles private.");
        return 0;
    }
    stationSet = new StationSet(directory, TimeProvider.System);
}
catch (ArgumentException) when (setupStations)
{
    Console.Error.WriteLine("Provide 2 to 5 distinct two-digit IDs from 01 to 99, including 07. Example: --station-ids 07,08,09,10,11");
    return 2;
}
catch (Exception error) when (error is IOException or UnauthorizedAccessException or
    System.Text.Json.JsonException or FormatException or InvalidDataException)
{
    Console.Error.WriteLine("Check the data folder, operator setup and station files. Stop other writers before setup. For a new folder use --setup-operator.");
    return 3;
}

using var stations = stationSet;
var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions
{
    ContentRootPath = AppContext.BaseDirectory, EnvironmentName = Environments.Production, Args = []
});
// Use only the explicit IPv4 loopback endpoint, including when ASPNETCORE_URLS is set.
builder.Configuration.Sources.Clear();
builder.Configuration.AddInMemoryCollection();
builder.Logging.ClearProviders();
builder.Services.AddOperatorAccess(account);
if (stations.Accounts != null) builder.Services.AddStationAccess(stations.Accounts);
builder.WebHost.PreferHostingUrls(false);
builder.WebHost.UseSetting(WebHostDefaults.ServerUrlsKey, "");
builder.WebHost.ConfigureKestrel(options =>
{
    options.AddServerHeader = false;
    options.Limits.MaxRequestBodySize = 4096;
    options.Listen(IPAddress.Loopback, port);
});
builder.Services.ConfigureHttpJsonOptions(options =>
    options.SerializerOptions.UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow);

await using var app = builder.Build();
app.Use(async (context, next) =>
{
    var request = context.Request;
    var headers = context.Response.Headers;
    headers.CacheControl = "no-store";
    headers.ContentSecurityPolicy = "default-src 'self'; frame-ancestors 'none'; base-uri 'none'; form-action 'self'";
    headers.XContentTypeOptions = "nosniff";
    headers["Referrer-Policy"] = "no-referrer";
    string authority = $"127.0.0.1:{context.Connection.LocalPort}";
    if (!string.Equals(request.Host.Value, authority, StringComparison.OrdinalIgnoreCase) ||
        (request.Headers.TryGetValue("Origin", out var origin) && origin != $"http://{authority}") ||
        (request.Headers["Sec-Fetch-Site"] == "cross-site" && request.Path.StartsWithSegments("/api")))
    {
        context.Response.StatusCode = 403;
        return;
    }
    await next();
});

app.UseAuthentication();
app.UseAuthorization();
app.UseRateLimiter();
app.MapOperatorAccess();

var web = Path.Combine(AppContext.BaseDirectory, "wwwroot");
// IDs were validated as two ASCII digits during setup and loading.
var idsOnDesk = stations.Stores.Select(s => s.Id).ToArray();
var deskPage = File.ReadAllText(Path.Combine(web, "desk.html"))
    .Replace("{{options}}", string.Join("\n", idsOnDesk.Select(id => $"<option value=\"{id}\">{id}</option>")));
app.MapGet("/", IResult (string? station) =>
{
    string id = station ?? "07";
    if (!idsOnDesk.Contains(id)) return Results.NotFound();
    return Results.Content(deskPage.Replace("{{station}}", id)
        .Replace("{{mode}}", stations.Paired ? "paired" : "single"), "text/html; charset=utf-8");
}).RequireAuthorization(OperatorAuth.Desk);
app.MapGet("/login", IResult (HttpContext context) => context.User.IsInRole(OperatorAuth.Role)
    ? Results.Redirect("/")
    : Results.File(Path.Combine(web, "login.html"), "text/html; charset=utf-8"));
if (!stations.Paired)
    app.MapGet("/station/07", () => Results.File(Path.Combine(web, "station.html"), "text/html; charset=utf-8"));
foreach (var (asset, type) in new (string, string)[]
{
    ("shifts.js", "text/javascript"), ("pricing.js", "text/javascript"), ("auth.js", "text/javascript"), ("login.js", "text/javascript"),
    ("style.css", "text/css"), ("client.js", "text/javascript"), ("mark.svg", "image/svg+xml"),
    ("fonts/Manrope-500.ttf", "font/ttf"), ("fonts/Manrope-600.ttf", "font/ttf"),
    ("fonts/Manrope-700.ttf", "font/ttf"), ("fonts/Manrope-800.ttf", "font/ttf")
})
    app.MapGet("/" + asset, () => Results.File(Path.Combine(web, asset), type));

var tariff = app.MapGroup("/api/desk/tariff").RequireAuthorization(OperatorAuth.Desk);
tariff.MapGet("", () => stations.Pricing.Read());
tariff.MapPost("", IResult (ChangeRate change) =>
{
    try
    {
        return Results.Ok(stations.Pricing.Update(change.ExpectedRevision, change.HourlyKopecks));
    }
    catch (StationException error)
    {
        return Results.Json(new { error = error.Message, tariff = stations.Pricing.Read() },
            statusCode: error.StatusCode);
    }
    catch (Exception error) when (error is IOException or UnauthorizedAccessException)
    {
        return Results.Json(new { error = "rate_not_saved" }, statusCode: 503);
    }
}).RequireCsrf();

var shift = app.MapGroup("/api/desk/shift").RequireAuthorization(OperatorAuth.Desk);
shift.MapGet("", IResult (int? number) =>
{
    try { return Results.Ok(stations.ReadShift(number)); }
    catch (StationException error)
    {
        return Results.Json(new { error = error.Message }, statusCode: error.StatusCode);
    }
});
shift.MapPost("", IResult (ShiftCommand command) =>
{
    try { return Results.Ok(stations.ChangeShift(command)); }
    catch (StationException error)
    {
        return Results.Json(new { error = error.Message }, statusCode: error.StatusCode);
    }
    catch (Exception error) when (error is IOException or UnauthorizedAccessException)
    {
        return Results.Json(new { error = "shift_not_saved" }, statusCode: 503);
    }
}).RequireCsrf();

void MapStation(StationStore store)
{
    long lastStationRead = 0;
    Snapshot WithConnection(Snapshot view, bool desk)
    {
        if (!desk) return view;
        long last = Interlocked.Read(ref lastStationRead);
        return view with { ShiftRevision = stations.ShiftRevision, StationOnline = last != 0 && Environment.TickCount64 - last < 10000 };
    }

    void MapRole(string path, bool desk)
    {
        var station = app.MapGroup(path);
        if (desk)
        {
            station.RequireAuthorization(OperatorAuth.Desk);
            station.MapGet("/operations", () => store.Operations());
        }
        else if (stations.Paired) station.RequireAuthorization(StationAuth.Policy(store.Id));
        station.MapGet("", () =>
        {
            if (!desk) Interlocked.Exchange(ref lastStationRead, Environment.TickCount64);
            return WithConnection(store.Read(desk), desk);
        });
        var commandRoute = station.MapPost("/commands", (Command command) =>
        {
            try
            {
                var result = stations.Execute(store, command, desk);
                return Results.Ok(result with { State = WithConnection(result.State, desk) });
            }
            catch (StationException error)
            {
                return Results.Json(new { error = error.Message, state = WithConnection(store.Read(desk), desk) },
                    statusCode: error.StatusCode);
            }
        });
        if (desk) commandRoute.RequireCsrf();
    }

    MapRole($"/api/desk/{store.Id}", true);
    MapRole($"/api/stations/{store.Id}", false);
    if (stations.Accounts != null) app.MapStationLogin(store.Id, stations.Accounts);
}

foreach (var store in stations.Stores) MapStation(store);

await app.StartAsync();
var address = app.Urls.Single();
Console.WriteLine($"YORIKADO_URL={address}");
if (stations.Paired) Console.WriteLine($"Stations {string.Join(", ", idsOnDesk)} require individual profiles.");
else Console.WriteLine($"Station 07: {address}/station/07");
Console.WriteLine("Press Ctrl+C to stop.");
// The local test harness can signal normal shutdown by closing its own pipe.
if (stopOnEof)
{
    _ = Task.Run(() =>
    {
        try { while (Console.In.Read() != -1) { } }
        finally { app.Lifetime.StopApplication(); }
    });
}
await app.WaitForShutdownAsync();
return 0;

internal sealed record ChangeRate(long ExpectedRevision, int HourlyKopecks);
