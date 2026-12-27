using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Http.Features;
using SimpleRcon.Minecraft;
using SimpleRcon.Servers;

namespace SimpleRcon.Web;

public static class Api
{
    public sealed record AddRequest(string Name, string Folder, int MemoryMb);
    public sealed record ChangeRequest(string Name, int MemoryMb, string? JavaPath, bool AutoStart, bool RestartAfterCrash);
    public sealed record CommandRequest(string Command);
    public sealed record PlayerRequest(string? Name, string? Reason);
    public sealed record CastRequest(string[]? Names, bool InCast);
    public sealed record SpotsRequest(string? Label, bool Replace);
    public sealed record FolderRequest(string? Path);
    public sealed record BrowseRequest(string Kind, string? Title, string? Start);
    public sealed record SaveRequest(string Text, string? Version, bool Overwrite);

    public static void ConfigureJson(JsonSerializerOptions json) =>
        json.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase));

    public static void Map(WebApplication app, JsonSerializerOptions json)
    {
        var api = app.MapGroup("/api");
        api.MapGet("/about", () => new { name = "Simple RCON", version = AppInfo.Version, canBrowse = Picker.Available });
        api.MapPost("/browse", async (BrowseRequest r) => new
        {
            path = r.Kind switch
            {
                "folder" => await Picker.ChooseAsync(true, r.Title ?? "Choose a folder", r.Start),
                "java" => await Picker.ChooseAsync(false, "Choose java.exe", r.Start, ("Java", "java.exe;javaw.exe")),
                _ => throw new UserError("The panel can't open that kind of window."),
            },
        });

        api.MapGet("/new-server", (ServerManager m) => m.NewServerDefaults());
        api.MapGet("/new-server/versions", (PaperDownloads p, CancellationToken ct) => p.VersionsAsync(ct));
        api.MapPost("/new-server", (ServerManager m, NewServerRequest r) => { m.StartCreation(r); return Results.NoContent(); });
        api.MapDelete("/new-server", (ServerManager m) => { m.CancelCreation(); return Results.NoContent(); });

        var servers = api.MapGroup("/servers");
        servers.MapGet("", (ServerManager m) => m.All.Select(s => s.Status()));
        servers.MapPost("", (ServerManager m, AddRequest r) => m.Add(r.Name ?? "", r.Folder ?? "", r.MemoryMb).Status());
        servers.MapPut("/{id}", (ServerManager m, string id, ChangeRequest r) =>
        {
            m.Change(id, r.Name ?? "", r.MemoryMb, r.JavaPath, r.AutoStart, r.RestartAfterCrash);
            return m.Get(id).Status();
        });
        servers.MapDelete("/{id}", async (ServerManager m, string id) => { await m.RemoveAsync(id); return Results.NoContent(); });

        servers.MapPost("/{id}/start", async (ServerManager m, string id) => { await m.Get(id).StartAsync(); return Results.NoContent(); });
        servers.MapPost("/{id}/stop", async (ServerManager m, string id) => { await m.Get(id).StopAsync(); return Results.NoContent(); });
        servers.MapPost("/{id}/restart", async (ServerManager m, string id) => { await m.Get(id).RestartAsync(); return Results.NoContent(); });
        servers.MapPost("/{id}/save", async (ServerManager m, string id) => { await m.Get(id).SaveAsync(); return Results.NoContent(); });
        servers.MapPost("/{id}/force-stop", (ServerManager m, string id) => { m.Get(id).ForceStop(); return Results.NoContent(); });
        servers.MapPost("/{id}/set-up-rcon", (ServerManager m, string id) => { m.SetUpRcon(id); return Results.NoContent(); });
        servers.MapPost("/{id}/command", async (ServerManager m, string id, CommandRequest r) =>
            new { reply = await m.Get(id).CommandAsync(r.Command ?? "") });
        servers.MapGet("/{id}/history", (ServerManager m, string id) => m.Get(id).History());

        servers.MapGet("/{id}/plugins", (ServerManager m, string id) => m.Get(id).ListAddons());
        servers.MapPost("/{id}/plugins", (ServerManager m, HttpContext c, string id, string file) =>
            m.Get(id).InstallAddonAsync(Upload(c, MaxPluginBytes), file, c.RequestAborted));
        servers.MapDelete("/{id}/plugins", (ServerManager m, string id, string file) => new { waiting = m.Get(id).RemoveAddon(file) });
        servers.MapPost("/{id}/plugins/restore", (ServerManager m, string id, string file) => m.Get(id).RestoreAddon(file));
        servers.MapDelete("/{id}/plugins/changes/{change}", (ServerManager m, string id, string change) =>
        {
            m.Get(id).CancelAddonChange(change);
            return Results.NoContent();
        });

        servers.MapGet("/{id}/files", (ServerManager m, string id, string? path) => m.Get(id).Files.Open(path ?? ""));
        servers.MapPut("/{id}/files", (ServerManager m, string id, string path, SaveRequest r) =>
            new { warning = m.Get(id).Files.Save(path, r.Text ?? "", r.Version, r.Overwrite) });
        servers.MapPost("/{id}/files", async (ServerManager m, HttpContext c, string id, string? folder, string name, bool? replace) =>
        {
            await m.Get(id).Files.UploadAsync(folder ?? "", name, Upload(c, MaxFileBytes), replace ?? false, c.RequestAborted);
            return Results.NoContent();
        });
        servers.MapGet("/{id}/files/download", (ServerManager m, string id, string path) =>
        {
            var (content, name) = m.Get(id).Files.Download(path);
            return Results.File(content, "application/octet-stream", name);
        });
        servers.MapGet("/{id}/files/versions", (ServerManager m, string id, string path) => m.Get(id).Files.CopiesOf(path));
        servers.MapGet("/{id}/files/version", (ServerManager m, string id, string path, string version) =>
            new { text = m.Get(id).Files.ReadCopy(path, version) });

        servers.MapGet("/{id}/backups", (ServerManager m, string id) => m.Get(id).ListBackups());
        servers.MapPost("/{id}/backups", (ServerManager m, string id, string? label) =>
        {
            m.Get(id).StartBackup(label?.Trim() is { Length: > 0 } l ? l : null);
            return Results.NoContent();
        });
        servers.MapDelete("/{id}/backups", (ServerManager m, string id, string name) => { m.Get(id).DeleteBackup(name); return Results.NoContent(); });
        servers.MapPut("/{id}/backups/folder", (ServerManager m, string id, FolderRequest r) =>
        {
            m.Get(id).SetBackupFolder(r.Path);
            return Results.NoContent();
        });
        servers.MapGet("/{id}/backups/download", (ServerManager m, string id, string name) =>
        {
            var (content, file) = m.Get(id).DownloadBackup(name);
            return Results.File(content, "application/zip", file, enableRangeProcessing: true);
        });
        servers.MapPost("/{id}/backups/restore", (ServerManager m, string id, string name, bool worlds, bool settings) =>
        {
            m.Get(id).StartRestore(name, worlds, settings);
            return Results.NoContent();
        });

        servers.MapGet("/{id}/schedules", (ServerManager m, string id) => m.Get(id).Schedules());
        servers.MapPost("/{id}/schedules", (ServerManager m, string id, Schedule s) => m.Get(id).SaveSchedule(s));
        servers.MapDelete("/{id}/schedules/{schedule}", (ServerManager m, string id, string schedule) =>
        {
            m.Get(id).DeleteSchedule(schedule);
            return Results.NoContent();
        });
        servers.MapPost("/{id}/schedules/{schedule}/run", (ServerManager m, string id, string schedule) =>
        {
            m.Get(id).RunScheduleNow(schedule);
            return Results.NoContent();
        });

        servers.MapGet("/{id}/players", (ServerManager m, string id) => m.Get(id).Players());
        servers.MapPost("/{id}/players/{action}", async (ServerManager m, string id, string action, PlayerRequest r) =>
            new { text = await m.Get(id).PlayerActionAsync(action, r.Name, r.Reason) });

        servers.MapGet("/{id}/scene", (ServerManager m, string id) => m.Get(id).SceneAsync());
        servers.MapPut("/{id}/scene/cast", async (ServerManager m, string id, CastRequest r) =>
        {
            await m.Get(id).SetCastAsync(r.Names ?? [], r.InCast);
            return Results.NoContent();
        });
        servers.MapPost("/{id}/scene/{action}", async (ServerManager m, string id, string action) => new { text = await m.Get(id).SceneActionAsync(action) });
        servers.MapPost("/{id}/spots", async (ServerManager m, string id, SpotsRequest r) =>
            new { text = await m.Get(id).SaveSpotsAsync(r.Label ?? "", r.Replace) });
        servers.MapPost("/{id}/spots/restore", async (ServerManager m, string id, string file) => new { text = await m.Get(id).RestoreSpotsAsync(file) });
        servers.MapDelete("/{id}/spots", (ServerManager m, string id, string file) => { m.Get(id).DeleteSpots(file); return Results.NoContent(); });

        api.MapGet("/events", (ServerManager m, HttpContext c, IHostApplicationLifetime life, string? server) => StreamAsync(m, c, life, server, json));
    }

    const long MaxPluginBytes = 512L << 20, MaxFileBytes = 8L << 30;

    /// <summary>The request body, with a bigger limit than other requests get.</summary>
    static Stream Upload(HttpContext context, long maxBytes)
    {
        if (context.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit) limit.MaxRequestBodySize = maxBytes;
        return context.Request.Body;
    }

    /// <summary>
    /// One stream per open page: "status" for every server, "creation" for one being made, and "log" for the one being looked at.
    /// If the connection drops, the browser reconnects and carries on from the last line it had.
    /// </summary>
    static async Task StreamAsync(ServerManager manager, HttpContext context, IHostApplicationLifetime life, string? id, JsonSerializerOptions json)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted, life.ApplicationStopping);
        var ct = cts.Token;
        context.Response.ContentType = "text/event-stream";
        context.Response.Headers.CacheControl = "no-store";

        var server = manager.All.FirstOrDefault(s => s.Config.Id == id);
        long seen = 0;
        var fresh = true;
        if (server is not null && context.Request.Headers["Last-Event-ID"].ToString().Split(':') is [var epoch, var last]
            && epoch == server.Log.Epoch && long.TryParse(last, out var seq))
            (seen, fresh) = (seq, false);

        var (previous, previousCreation) = ("", "");
        var lastWrite = Environment.TickCount64;
        try
        {
            while (!ct.IsCancellationRequested)
            {
                var status = JsonSerializer.Serialize(manager.All.Select(s => s.Status()), json);
                var wrote = false;
                if (status != previous)
                {
                    await context.Response.WriteAsync($"event: status\ndata: {status}\n\n", ct);
                    (previous, wrote) = (status, true);
                }
                var creation = JsonSerializer.Serialize(manager.CreationNow, json);
                if (creation != previousCreation)
                {
                    await context.Response.WriteAsync($"event: creation\ndata: {creation}\n\n", ct);
                    (previousCreation, wrote) = (creation, true);
                }
                if (server is not null && (fresh || server.Log.After(seen) is { Count: > 0 }))
                {
                    var lines = server.Log.After(seen);
                    if (lines.Count > 0) seen = lines[^1].Seq;
                    var data = JsonSerializer.Serialize(new { reset = fresh, lines }, json);
                    await context.Response.WriteAsync($"id: {server.Log.Epoch}:{seen}\nevent: log\ndata: {data}\n\n", ct);
                    (fresh, wrote) = (false, true);
                }
                if (!wrote && Environment.TickCount64 - lastWrite > 15000)
                {
                    await context.Response.WriteAsync(": still here\n\n", ct);
                    wrote = true;
                }
                if (wrote)
                {
                    await context.Response.Body.FlushAsync(ct);
                    lastWrite = Environment.TickCount64;
                }
                await Task.Delay(250, ct);
            }
        }
        catch (OperationCanceledException) { }
    }
}
