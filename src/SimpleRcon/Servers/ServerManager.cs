using System.Collections.Concurrent;
using SimpleRcon.Minecraft;

namespace SimpleRcon.Servers;

/// <summary>All the servers, and the background loop that keeps their status up to date.</summary>
public sealed partial class ServerManager(ServerStore store, PaperDownloads paper, ILogger<ServerManager> log) : BackgroundService
{
    readonly ConcurrentDictionary<string, ServerInstance> _servers = new();

    public IEnumerable<ServerInstance> All => store.All.Select(c => _servers.GetValueOrDefault(c.Id)).OfType<ServerInstance>();

    public ServerInstance Get(string id) =>
        _servers.TryGetValue(id, out var server) ? server : throw new UserError("That server is not in the panel any more. Reload the page.");

    public override Task StartAsync(CancellationToken ct)
    {
        if (store.IsNew)
        {
            // First run: bring in servers from these usual folders, if they are here.
            if (OperatingSystem.IsWindows())
            {
                Import("Live", @"C:\MinecraftServer", 8192);
                Import("Staging", @"C:\MinecraftServer-Staging", 4096);
            }
            store.Touch();
        }
        foreach (var config in store.All) Open(config);
        return base.StartAsync(ct);
    }

    void Import(string name, string folder, int memoryMb)
    {
        if (new ServerFolder(folder).LooksLikeServer)
            store.Save(new() { Id = NewId(), Name = name, Folder = folder, MemoryMb = memoryMb });
    }

    static string NewId() => Guid.NewGuid().ToString("N")[..8];

    ServerInstance Open(ServerConfig config) =>
        _servers[config.Id] = new(config, store, log, pid => _servers.Values.Any(s => s.Config.Id != config.Id && s.Pid == pid));

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        foreach (var server in All.Where(s => s.Config.AutoStart))
            _ = Task.Run(async () =>
            {
                try { await server.StartAsync(); }
                catch (UserError e) { log.LogInformation("{Server} was not started automatically: {Reason}", server.Config.Name, e.Message); }
            }, ct);

        // Each server has its own loops, so one that is slow to answer can't hold up the others.
        var running = new Dictionary<string, Task>();
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(250));
        try
        {
            for (var round = 0; await timer.WaitForNextTickAsync(ct); round++)
                foreach (var server in _servers.Values)
                {
                    Guard(server, server.PollLog);
                    if (round % 4 != 0) continue;
                    if (running.TryGetValue(server.Config.Id, out var last) && !last.IsCompleted) continue;
                    running[server.Config.Id] = Task.Run(async () =>
                    {
                        try { await server.TickAsync(); }
                        catch (Exception e) { log.LogError(e, "Could not update {Server}", server.Config.Name); }
                    }, ct);
                }
        }
        catch (OperationCanceledException) { }
    }

    void Guard(ServerInstance server, Action action)
    {
        try { action(); }
        catch (Exception e) { log.LogError(e, "Could not read the log of {Server}", server.Config.Name); }
    }

    public ServerInstance Add(string name, string folder, int memoryMb)
    {
        folder = CheckFolder(folder);
        if (!new ServerFolder(folder).LooksLikeServer)
            throw new UserError("That folder has no server.properties and no server jar. Choose the folder that holds your server.");
        if (store.All.FirstOrDefault(s => s.Folder.Equals(folder, SamePath)) is { } existing)
            throw new UserError($"That folder is already in the panel as {existing.Name}.");
        var config = new ServerConfig { Id = NewId(), Name = CheckName(name, null), Folder = folder, MemoryMb = CheckMemory(memoryMb) };
        store.Save(config);
        return Open(config);
    }

    public void Change(string id, string name, int memoryMb, string? javaPath, bool autoStart, bool restartAfterCrash)
    {
        var server = Get(id);
        javaPath = javaPath?.Trim().Trim('"');
        if (string.IsNullOrEmpty(javaPath)) javaPath = null;
        else if (!File.Exists(javaPath)) throw new UserError($"There is no file at that Java path: {javaPath}");
        server.Update(server.Config with
        {
            Name = CheckName(name, id), MemoryMb = CheckMemory(memoryMb), JavaPath = javaPath,
            AutoStart = autoStart, RestartAfterCrash = restartAfterCrash,
        });
    }

    /// <summary>Takes the server off the list. Its folder and the running server are left alone.</summary>
    public async Task RemoveAsync(string id)
    {
        Get(id).CheckRemovable();
        store.Remove(id);
        if (_servers.TryRemove(id, out var server)) await server.CloseAsync();
    }

    public void SetUpRcon(string id)
    {
        var others = _servers.Values.Where(s => s.Config.Id != id).Select(s => s.Status()).ToList();
        Get(id).SetUpRcon(port => others.Any(s => port == s.RconPort || port == s.GamePort));
    }

    string CheckName(string name, string? id)
    {
        name = name.Trim();
        if (name.Length is 0 or > 40) throw new UserError("Give the server a name of up to 40 characters.");
        if (store.All.Any(s => s.Id != id && s.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
            || _creation is { Result: null } making && making.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
            throw new UserError($"There is already a server called {name}.");
        return name;
    }

    static int CheckMemory(int mb) =>
        mb is >= 512 and <= 262144 ? mb : throw new UserError("Memory must be at least 0.5 GB.");

    static string CheckFolder(string folder)
    {
        folder = folder.Trim().Trim('"');
        if (!Path.IsPathFullyQualified(folder)) throw new UserError(@"Enter the full folder path, such as C:\MinecraftServer.");
        folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        return Directory.Exists(folder) ? folder : throw new UserError($"That folder was not found: {folder}");
    }
}
