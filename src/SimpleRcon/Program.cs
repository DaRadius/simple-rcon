using System.Diagnostics;
using System.Net.Http.Json;
using System.Reflection;
using System.Text.Json;
using SimpleRcon;
using SimpleRcon.Servers;
using SimpleRcon.Web;

var options = Options.Parse(args);
if (options is null)
{
    Console.WriteLine("""
        Simple RCON

          --port <number>     Port for the panel (default 8080)
          --data <folder>     Where the panel keeps its settings
          --no-browser        Don't open the panel in the browser
        """);
    return 1;
}

// If the panel is already open, show that one instead of starting a second.
var port = options.Port;
for (; ProcessFinder.PortInUse(port); port++)
{
    if (await IsThisPanel(port))
    {
        Console.WriteLine($"Simple RCON is already running at http://localhost:{port}");
        OpenBrowser($"http://localhost:{port}");
        return 0;
    }
    if (port >= options.Port + 20) { Console.Error.WriteLine("No free port was found for the panel. Choose one with --port."); return 1; }
}

ServerStore store;
try { store = new(options.Data); }
catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException)
{
    Console.Error.WriteLine($"The panel's settings in {options.Data} could not be read: {e.Message}");
    if (!Console.IsInputRedirected) { Console.Error.WriteLine("Press any key to close."); Console.ReadKey(true); }
    return 1;
}

var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { ContentRootPath = AppContext.BaseDirectory });
builder.Configuration.Sources.Clear();
builder.Logging.ClearProviders().AddSimpleConsole(o => { o.SingleLine = true; o.TimestampFormat = "HH:mm:ss "; })
    .SetMinimumLevel(LogLevel.Warning).AddFilter("SimpleRcon", LogLevel.Information);
builder.WebHost.ConfigureKestrel(k => { k.ListenLocalhost(port); k.AddServerHeader = false; });
builder.Services.ConfigureHttpJsonOptions(o => Api.ConfigureJson(o.SerializerOptions));
builder.Services.AddSingleton(store);
builder.Services.AddSingleton<SimpleRcon.Minecraft.PaperDownloads>();
builder.Services.AddSingleton<ServerManager>();
builder.Services.AddHostedService(s => s.GetRequiredService<ServerManager>());

var app = builder.Build();
app.Use(async (context, next) =>
{
    try { await next(context); }
    catch (UserError e) when (!context.Response.HasStarted)
    {
        context.Response.StatusCode = 400;
        await context.Response.WriteAsJsonAsync(new { error = e.Message, code = e.Code });
    }
    catch (BadHttpRequestException e) when (!context.Response.HasStarted)
    {
        context.Response.StatusCode = e.StatusCode;
        await context.Response.WriteAsJsonAsync(new { error = "The panel could not read that request." });
    }
    catch (Exception e) when (!context.Response.HasStarted && e is not OperationCanceledException)
    {
        app.Logger.LogError(e, "Request failed: {Path}", context.Request.Path);
        context.Response.StatusCode = 500;
        await context.Response.WriteAsJsonAsync(new { error = $"Something went wrong: {e.Message}" });
    }
});
LocalOnly.Use(app);
Pages.Map(app);
var json = new JsonSerializerOptions(JsonSerializerDefaults.Web);
Api.ConfigureJson(json);
Api.Map(app, json);

await app.StartAsync();
var address = $"http://localhost:{port}";
Console.WriteLine($"""

      Simple RCON {AppInfo.Version}
      {address}

      Keep this window open while you use the panel.
      Closing it does not stop your Minecraft servers.

    """);
if (options.Browser) OpenBrowser(address);
await app.WaitForShutdownAsync();
return 0;

static async Task<bool> IsThisPanel(int port)
{
    try
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(2) };
        var about = await http.GetFromJsonAsync<JsonElement>($"http://localhost:{port}/api/about");
        return about.ValueKind == JsonValueKind.Object && about.TryGetProperty("name", out var name) && name.GetString() == "Simple RCON";
    }
    catch (Exception e) when (e is HttpRequestException or TaskCanceledException or JsonException) { return false; }
}

static void OpenBrowser(string url)
{
    try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true })?.Dispose(); }
    catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException) { }
}

sealed record Options(int Port, string Data, bool Browser)
{
    public static Options? Parse(string[] args)
    {
        var result = new Options(8080, Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData, Environment.SpecialFolderOption.Create), "SimpleRCON"), true);
        for (var i = 0; i < args.Length; i++)
            switch (args[i])
            {
                case "--port" when i + 1 < args.Length && int.TryParse(args[i + 1], out var port) && port is > 0 and < 65000:
                    result = result with { Port = port }; i++; break;
                case "--data" when i + 1 < args.Length:
                    result = result with { Data = Path.GetFullPath(args[++i]) }; break;
                case "--no-browser": result = result with { Browser = false }; break;
                default: return null;
            }
        return result;
    }
}

static class AppInfo
{
    public static string Version { get; } = Assembly.GetExecutingAssembly().GetName().Version!.ToString(3);
}
