using System.Diagnostics;
using SimpleRcon.Minecraft;

namespace SimpleRcon.Servers;

public enum ServerState { Stopped, Starting, Running, Stopping }

/// <summary>One reading for the graph. Tps is null while the server is off or starting.</summary>
public sealed record Sample(long Time, double? Tps, double Cpu, long Memory, int Players);

public sealed record ServerStatus(
    string Id, string Name, string Folder, ServerState State, string? Problem,
    bool FolderExists, int GamePort, int RconPort, int? VoicePort, string? Jar,
    int MemoryMb, string? JavaPath, bool AutoStart, bool RestartAfterCrash,
    bool RconEnabled, bool RconConnected, string? RconProblem,
    int Online, int MaxPlayers, string[] Players,
    double[]? Tps, double? Cpu, long? Memory, DateTime? StartedUtc, bool CanForceStop,
    string AddonKind, int WaitingForRestart,
    double? AutosaveMinutes, DateTime? SavedUtc, ServerFolder.Backup? LastBackup,
    AddonReport? AddonReport, JobStatus? Job, JobResult? JobResult);

/// <summary>Looks after one server: starts and stops it, follows its log, and talks to it over RCON.</summary>
public sealed partial class ServerInstance
{
    static readonly TimeSpan CommandTimeout = TimeSpan.FromSeconds(15);
    static readonly TimeSpan StatsEvery = TimeSpan.FromSeconds(5);
    static readonly TimeSpan ForceStopAfter = TimeSpan.FromSeconds(30);
    const int HistoryLength = 720; // one hour

    readonly ServerStore _store;
    readonly ILogger _log;
    readonly Func<int, bool> _ownedByAnother;
    readonly RconClient _rcon = new();
    readonly SemaphoreSlim _action = new(1, 1);
    readonly object _historyLock = new();
    readonly Queue<Sample> _history = new();

    ServerConfig _config;
    ServerFolder _folder;
    ServerFolder.Details _details;
    string? _jar;

    Process? _process;
    bool _startedHere;
    string _java = "java";
    Task<string?>? _failedStart; // Shared, because a failed start is noticed in two places.
    DateTime? _startedUtc;
    DateTime? _savedUtc; // The last save the panel knows of. The server doesn't mention its automatic ones.
    bool _alive, _ready, _stopAsked, _forced;
    volatile bool _removed;
    DateTime _stopAskedUtc;
    string? _problem, _rconProblem;
    DateTime _nextStats, _nextRcon, _nextSearch;
    TimeSpan _lastCpu;
    long _lastCpuAt;
    double? _cpu;
    long? _memory;
    double[]? _tps;
    PlayerList? _players;
    AddonFolder _addons;
    readonly List<AddonOutcome> _outcomes = []; // Done since the last start, to be confirmed by the next one.
    AddonReport? _report;
    long _logAtStart;
    readonly HashSet<string> _addedWhileRunning = new(StringComparer.OrdinalIgnoreCase);

    public ServerInstance(ServerConfig config, ServerStore store, ILogger log, Func<int, bool> ownedByAnother)
    {
        (_config, _store, _log, _ownedByAnother) = (config, store, log, ownedByAnother);
        _folder = new(config.Folder);
        _details = ReadDetails();
        _addons = new(config.Folder, AddonKind);
        Files = new(config.Folder, Path.Combine(store.DataFolder, "earlier-versions", config.Id));
        Log = new(_folder.LogPath);
        Log.Poll();
        CheckAlive(searchNow: true); // So a server that is already running never shows as offline first.
    }

    public ServerConfig Config => _config;
    public LogTail Log { get; }
    public ServerFiles Files { get; }
    public int? Pid => _process?.Id;

    public ServerState State =>
        !_alive ? ServerState.Stopped
        : _stopAsked ? ServerState.Stopping
        : _ready ? ServerState.Running
        : ServerState.Starting;

    public ServerStatus Status() => new(
        _config.Id, _config.Name, _config.Folder, State, _problem,
        Directory.Exists(_config.Folder), _details.GamePort, _details.RconPort, _details.VoicePort,
        _jar is null ? null : Path.GetFileName(_jar),
        _config.MemoryMb, _config.JavaPath, _config.AutoStart, _config.RestartAfterCrash,
        _details.RconEnabled && _details.RconPassword.Length > 0, _rcon.Connected, _rconProblem,
        _players?.Online ?? 0, _players?.Max ?? _details.MaxPlayers, _players?.Names ?? [],
        _tps, _cpu, _memory, _startedUtc,
        _alive && _process is not null && _stopAsked && DateTime.UtcNow - _stopAskedUtc > ForceStopAfter,
        AddonKind, Addons.Changes.Length + WaitingNew,
        _details.AutosaveMinutes, _savedUtc, _details.LastBackup,
        _report, JobNow, _jobResult);

    // ------------------------------------------------------------------ plugins and mods

    string AddonKind => _jar is not null && Path.GetFileName(_jar).StartsWith("fabric", StringComparison.OrdinalIgnoreCase) ? "mods" : "plugins";

    AddonFolder Addons => _addons.Kind == AddonKind ? _addons : _addons = new(_config.Folder, AddonKind);

    int WaitingNew { get { lock (_addedWhileRunning) return _addedWhileRunning.Count; } }

    bool IsAlive()
    {
        CheckAlive(searchNow: true);
        return _alive;
    }

    public object ListAddons()
    {
        string[] added;
        lock (_addedWhileRunning) added = [.. _addedWhileRunning];
        return new { kind = AddonKind, running = IsAlive(), installed = Addons.Installed(), old = Addons.Old(), changes = Addons.Changes, added };
    }

    public async Task<InstallResult> InstallAddonAsync(Stream content, string fileName, CancellationToken ct)
    {
        var upload = Addons.NewUpload();
        try
        {
            await using (var file = File.Create(upload)) await content.CopyToAsync(file, ct);
            return Installed(InUse(fileName, loaded => Addons.Install(upload, fileName, loaded)));
        }
        finally { File.Delete(upload); }
    }

    public InstallResult RestoreAddon(string fileName) => Installed(InUse(fileName, loaded => Addons.Restore(fileName, loaded)));

    InstallResult Installed(InstallResult result)
    {
        if (_alive && !result.Waiting) lock (_addedWhileRunning) _addedWhileRunning.Add(result.Name);
        if (!result.Waiting) Remember(new(result.Name, result.OldVersion, result.Version, Removed: false));
        return result;
    }

    public bool RemoveAddon(string fileName) => InUse(fileName, loaded =>
    {
        var addon = Addons.Installed().FirstOrDefault(a => a.File == fileName);
        var name = addon?.Name;
        var waiting = Addons.Remove(fileName, loaded);
        if (!waiting && name is not null) lock (_addedWhileRunning) _addedWhileRunning.Remove(name);
        if (!waiting && addon is not null) Remember(new(addon.Name, addon.Version, null, Removed: true));
        return waiting;
    });

    public void CancelAddonChange(string id) => Addons.Cancel(id);

    /// <summary>The action gets a way to ask whether the server has a plugin loaded. One that was added since it started isn't.</summary>
    T InUse<T>(string fileName, Func<Func<string, bool>, T> action)
    {
        var running = IsAlive();
        bool Loaded(string name) { lock (_addedWhileRunning) return running && !_addedWhileRunning.Contains(name); }
        try { return action(Loaded); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new UserError($"{fileName} could not be changed, because another program is using it or the folder can't be written to. Nothing was changed.");
        }
    }

    void ApplyAddonChanges(bool report)
    {
        if (Addons.Changes.Length == 0) return;
        var (done, problems) = Addons.Apply();
        foreach (var outcome in done)
        {
            Log.Add("command", outcome.What);
            Remember(outcome);
        }
        if (report) foreach (var problem in problems) Log.Add("warn", problem);
    }

    /// <summary>Keeps what happened to each plugin overall: 1.0 to 2.0 and then to 3.0 is one change.</summary>
    void Remember(AddonOutcome outcome)
    {
        lock (_outcomes)
        {
            var at = _outcomes.FindIndex(o => o.Name.Equals(outcome.Name, StringComparison.OrdinalIgnoreCase));
            if (at < 0) { _outcomes.Add(outcome); return; }
            var before = _outcomes[at];
            _outcomes.RemoveAt(at);
            var old = before.OldVersion;
            if (outcome.Removed && old is null) return; // Added and taken out again: nothing changed.
            if (before.Removed && old == outcome.NewVersion) return; // Taken out and put back.
            _outcomes.Add(outcome with { OldVersion = old });
        }
    }

    /// <summary>The server is ready, so its log now shows whether the changed plugins really work.</summary>
    void ReportAddons()
    {
        lock (_outcomes)
        {
            if (_outcomes.Count == 0) return;
            _report = AddonReport.From(_outcomes, [.. Log.After(_logAtStart).Select(l => l.Text)], AddonKind);
            _outcomes.Clear();
        }
        foreach (var item in _report.Items.Where(i => !i.Ok)) Log.Add("error", item.Text);
    }

    public Sample[] History() { lock (_historyLock) return [.. _history]; }

    public void Update(ServerConfig config)
    {
        _config = config;
        if (!_removed) _store.Save(config);
    }

    // ------------------------------------------------------------------ actions

    public async Task StartAsync()
    {
        await _action.WaitAsync();
        try { await StartCoreAsync(); }
        finally { _action.Release(); }
    }

    async Task StartCoreAsync()
    {
        CheckNoJob(starting: true);
        CheckAlive(searchNow: true);
        if (_alive) throw new UserError($"{_config.Name} is already running.");
        if (!Directory.Exists(_config.Folder)) throw new UserError($"The server folder was not found: {_config.Folder}");

        Refresh();
        var jar = _jar ?? throw new UserError($"No server jar was found in {_config.Folder}. Download Paper from papermc.io and put the jar in that folder.");
        if (!_folder.EulaAccepted)
            throw new UserError("The Minecraft EULA is not accepted for this server yet. Read it at aka.ms/MinecraftEULA, then set eula=true in eula.txt.");
        if (ProcessFinder.PortInUse(_details.GamePort))
            throw new UserError($"Port {_details.GamePort} is already in use by another program or server. Stop that one, or change server-port in server.properties.");
        if (_details.RconEnabled && ProcessFinder.PortInUse(_details.RconPort))
            throw new UserError($"RCON port {_details.RconPort} is already in use by another program or server. Change rcon.port in server.properties.");

        var java = await Java.FindAsync(_config.JavaPath, Java.NeededBy(jar));
        _folder.ClearFlags();
        _problem = null;
        ApplyAddonChanges(report: true);
        Log.Poll();
        Log.Add("command", $"Starting {Path.GetFileName(jar)} with Java {java.Version} and {_config.MemoryMb} MB of memory");

        (_java, _failedStart) = (java.Path, null);
        _logAtStart = Log.Last;
        var process = Launch(java.Path, [.. Java.Flags(_config.MemoryMb), "-jar", Path.GetFileName(jar), "--nogui"]);
        Track(process, startedHere: true);
        Update(_config with { Pid = process.Id, PidStartedUtc = _startedUtc });

        // Java gives up within moments if the memory or flags are wrong, before there is any log to read.
        using var early = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        try { await process.WaitForExitAsync(early.Token); }
        catch (OperationCanceledException) { return; }
        CheckAlive();
        if (await ExplainFailedStartAsync() is { } reason) throw new UserError(reason);
    }

    /// <summary>
    /// For a server that stopped before it was ready. Java itself may be what failed, which the server's
    /// log can't show, so try Java alone with the same settings. Returns null if Java is fine.
    /// </summary>
    Task<string?> ExplainFailedStartAsync()
    {
        lock (_historyLock) return _failedStart ??= Explain(_java, _config.MemoryMb);

        async Task<string?> Explain(string java, int memoryMb)
        {
            var (code, output) = await Java.RunAsync(java, [.. Java.Flags(memoryMb), "-version"]);
            if (code == 0) return null;
            Log.Add("error", output);
            if (_alive) return null; // Started again in the meantime.
            return _problem = $"Java could not start with {memoryMb} MB of memory. Lower the memory in Settings, or close other programs.";
        }
    }

    Process Launch(string java, string[] args)
    {
        // The server gets its own hidden console and shares nothing with the panel, so it keeps
        // running when the panel closes. Output is read from the log file instead of a pipe.
        var info = new ProcessStartInfo { WorkingDirectory = _config.Folder, UseShellExecute = false, CreateNoWindow = true };
        if (OperatingSystem.IsWindows()) info.FileName = java;
        else
        {
            info.FileName = "setsid";
            foreach (var arg in new[] { "sh", "-c", "exec \"$0\" \"$@\" </dev/null >/dev/null 2>&1", java }) info.ArgumentList.Add(arg);
        }
        foreach (var arg in args) info.ArgumentList.Add(arg);
        try { return Process.Start(info)!; }
        catch (System.ComponentModel.Win32Exception e) { throw new UserError($"Java could not be started: {e.Message}"); }
    }

    public async Task StopAsync()
    {
        await _action.WaitAsync();
        try { await StopCoreAsync(); }
        finally { _action.Release(); }
    }

    async Task StopCoreAsync()
    {
        CheckNoJob(starting: false);
        CheckAlive(searchNow: true);
        if (!_alive) throw new UserError($"{_config.Name} is not running.");
        await EnsureRconAsync();

        // start.bat starts the server again unless it finds this flag.
        var flagged = !_startedHere && _folder.StartScriptUsesStopFlag;
        if (flagged) await File.WriteAllTextAsync(_folder.StopFlag, "requested by Simple RCON\n");

        (_stopAsked, _stopAskedUtc) = (true, DateTime.UtcNow);
        Log.Add("command", "> stop");
        try { await _rcon.SendAsync("stop", CommandTimeout); }
        catch (Exception e) when (e is IOException or System.Net.Sockets.SocketException)
        {
            // The server can close RCON before it answers.
        }
        catch (TimeoutException) { }
    }

    public async Task RestartAsync()
    {
        await _action.WaitAsync();
        try
        {
            var usedScript = !_startedHere && _folder.StartScriptUsesStopFlag;
            await StopCoreAsync();
            var deadline = DateTime.UtcNow.AddMinutes(3);
            while (_alive)
            {
                if (DateTime.UtcNow > deadline) throw new UserError($"{_config.Name} is taking a long time to stop, so it was not started again.");
                await Task.Delay(300);
                CheckAlive(searchNow: true);
            }
            // Let start.bat read and delete its flag first. Otherwise it would start a second copy.
            for (var i = 0; usedScript && i < 100 && File.Exists(_folder.StopFlag); i++) await Task.Delay(100);
            await Task.Delay(500);
            await StartCoreAsync();
        }
        finally { _action.Release(); }
    }

    /// <summary>For a server that is stuck. Anything since the last world save is lost.</summary>
    public void ForceStop()
    {
        if (!Status().CanForceStop || _process is null) throw new UserError("Try Stop first. Force stop is only for a server that has not stopped after 30 seconds.");
        _forced = true;
        _process.Kill();
        Log.Add("warn", "The server was forced to stop.");
    }

    public async Task<string> CommandAsync(string command)
    {
        command = command.Trim().TrimStart('/').Trim();
        if (command.Length == 0) throw new UserError("Type a command first.");
        if (command.Contains('\n') || command.Contains('\r')) throw new UserError("Send one command at a time.");
        // Goes through the normal stop, so that start.bat does not start the server again.
        if (command.Equals("stop", StringComparison.OrdinalIgnoreCase)) { await StopAsync(); return ""; }
        if (!_alive) throw new UserError($"{_config.Name} is not running.");
        await EnsureRconAsync();
        Log.Add("command", "> " + command);
        try
        {
            var reply = (await _rcon.SendAsync(command, CommandTimeout)).TrimEnd();
            if (reply.Length > 0) Log.Add("reply", reply);
            if (reply.Contains(SavedReply)) _savedUtc = DateTime.UtcNow;
            return reply;
        }
        catch (Exception e) when (e is IOException or TimeoutException or System.Net.Sockets.SocketException)
        {
            throw new UserError("The server did not answer. It may be busy or restarting. Check the log before sending the command again, because it may have run.");
        }
    }

    const string SavedReply = "Saved the game";

    public async Task SaveAsync()
    {
        var reply = await CommandAsync("save-all");
        if (!reply.Contains(SavedReply))
            throw new UserError($"The server did not confirm the save. It answered: {(reply.Length == 0 ? "nothing" : reply)}");
    }

    /// <summary>Turns RCON on with a new random password. Only while the server is off, since it reads the file at start.</summary>
    public void SetUpRcon(Func<int, bool> portTaken)
    {
        CheckAlive(searchNow: true);
        if (_alive) throw new UserError("Stop the server first. It only reads these settings when it starts.");
        if (!File.Exists(_folder.PropertiesPath)) throw new UserError("This folder has no server.properties yet. Start the server once to create it.");
        Refresh();
        if (_details.RconEnabled && _details.RconPassword.Length > 0) throw new UserError("RCON is already set up.");
        var port = _details.RconPort;
        while (portTaken(port) || port == _details.GamePort || ProcessFinder.PortInUse(port)) port++;
        ServerProperties.Write(_folder.PropertiesPath, new Dictionary<string, string>
        {
            ["enable-rcon"] = "true",
            ["rcon.port"] = port.ToString(),
            ["rcon.password"] = System.Security.Cryptography.RandomNumberGenerator.GetString(
                "ABCDEFGHJKLMNPQRSTUVWXYZabcdefghijkmnopqrstuvwxyz23456789", 24),
            ["broadcast-rcon-to-ops"] = "false",
        });
        Refresh();
    }

    async Task EnsureRconAsync()
    {
        if (_rcon.Connected) return;
        Refresh();
        if (!_details.RconEnabled || _details.RconPassword.Length == 0)
            throw new UserError("RCON is turned off for this server, so the panel can't control it. Stop it from its own window, then choose Set up RCON in Settings.");
        try { await _rcon.ConnectAsync("127.0.0.1", _details.RconPort, _details.RconPassword, TimeSpan.FromSeconds(4)); }
        catch (Exception e) when (e is IOException or TimeoutException or System.Net.Sockets.SocketException)
        {
            throw new UserError(_ready
                ? $"The server is running, but RCON on port {_details.RconPort} is not answering."
                : "The server is still starting. Try again when it is ready.");
        }
    }

    // ------------------------------------------------------------------ monitoring

    public void PollLog()
    {
        foreach (var line in Log.Poll())
            if (_alive && LogTail.IsReady(line.Text))
            {
                _ready = true;
                ReportAddons();
            }
    }

    /// <summary>Called about once a second.</summary>
    public async Task TickAsync()
    {
        CheckAlive();
        if (!_removed) CheckSchedules();
        // Also here, so the changes are in place if something other than the panel starts the server next.
        if (!_alive) ApplyAddonChanges(report: false);
        if (DateTime.UtcNow < _nextStats) return;
        _nextStats = DateTime.UtcNow + StatsEvery;
        Refresh();
        MeasureProcess();
        await AskServerAsync();
        lock (_historyLock)
        {
            _history.Enqueue(new(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                State == ServerState.Running ? _tps?[0] : null, _cpu ?? 0, _memory ?? 0, _players?.Online ?? 0));
            if (_history.Count > HistoryLength) _history.Dequeue();
        }
    }

    void CheckAlive(bool searchNow = false)
    {
        lock (_historyLock)
        {
            if (_process is not null)
            {
                if (!_process.HasExited) { _alive = true; return; }
                OnExit();
            }

            if (!searchNow && DateTime.UtcNow < _nextSearch) return;
            _nextSearch = DateTime.UtcNow.AddSeconds(2);

            if (_config is { Pid: { } pid, PidStartedUtc: { } started } && ProcessFinder.Reopen(pid, started) is { } ours)
            {
                Track(ours, startedHere: true);
                return;
            }

            var found = ProcessFinder.Find(_config.Folder, _details.GamePort);
            if (found is not null && !_ownedByAnother(found.Id)) { Track(found, startedHere: false); return; }
            found?.Dispose();

            // Started outside the panel and not listening yet: the locked world still gives it away.
            var locked = OperatingSystem.IsWindows() && _folder.WorldIsLocked(_details.Level);
            if (locked) _alive = true;
            else if (_alive) Forget();
        }
    }

    void Track(Process process, bool startedHere)
    {
        _process = process;
        _startedHere = startedHere;
        _alive = true;
        _stopAsked = _forced = false;
        _report = null;
        _problem = null;
        _ready = false;
        _nextRcon = _nextStats = default;
        _lastCpuAt = 0;
        try { _startedUtc = process.StartTime.ToUniversalTime(); }
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { _startedUtc = DateTime.UtcNow; }
    }

    void OnExit()
    {
        int? code = null;
        try { code = _process!.ExitCode; }
        catch (InvalidOperationException) { } // Not known for a process the panel did not start itself.
        var ran = DateTime.UtcNow - (_startedUtc ?? DateTime.UtcNow);
        var (asked, startedHere, wasReady) = (_stopAsked, _startedHere, _ready);
        Forget();
        if (asked && !_forced && code is null or 0) _savedUtc = DateTime.UtcNow; // A normal stop saves everything.
        if (startedHere) Update(_config with { Pid = null, PidStartedUtc = null });
        if (asked || !startedHere || code is null or 0)
        {
            if (!asked && startedHere && !wasReady)
                _problem = "The server stopped before it finished starting. The console shows why.";
            return;
        }

        _log.LogWarning("{Server} stopped unexpectedly with exit code {Code}", _config.Name, code);
        // One that fails straight after starting would only fail again.
        if (!_config.RestartAfterCrash || ran < TimeSpan.FromSeconds(60))
        {
            _problem = $"The server stopped unexpectedly (exit code {code}). The console shows what happened.";
            if (!wasReady) _ = ExplainFailedStartAsync();
            return;
        }
        Log.Add("error", $"The server stopped unexpectedly (exit code {code}). Starting it again.");
        _ = Task.Run(async () =>
        {
            await Task.Delay(3000);
            if (_removed) return;
            try { await StartAsync(); }
            catch (UserError e) { _problem = "The server crashed and could not be started again. " + e.Message; }
        });
    }

    void Forget()
    {
        _process?.Dispose();
        _process = null;
        _startedUtc = null;
        _alive = _ready = _stopAsked = _startedHere = false;
        lock (_addedWhileRunning) _addedWhileRunning.Clear();
        (_cpu, _memory, _tps, _players, _rconProblem) = (null, null, null, null, null);
        _ = _rcon.DisconnectAsync();
    }

    void MeasureProcess()
    {
        if (_process is null) return;
        try
        {
            _process.Refresh();
            _memory = _process.WorkingSet64;
            var (cpu, now) = (_process.TotalProcessorTime, Stopwatch.GetTimestamp());
            if (_lastCpuAt != 0)
            {
                var elapsed = Stopwatch.GetElapsedTime(_lastCpuAt, now).TotalMilliseconds;
                _cpu = Math.Clamp((cpu - _lastCpu).TotalMilliseconds / elapsed / Environment.ProcessorCount * 100, 0, 100);
            }
            (_lastCpu, _lastCpuAt) = (cpu, now);
        }
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { }
    }

    async Task AskServerAsync()
    {
        if (!_alive || _stopAsked) return;
        if (!_details.RconEnabled || _details.RconPassword.Length == 0)
        {
            // Without RCON there is nothing to ask, so an already running server counts as ready.
            if (!_startedHere) _ready = true;
            return;
        }
        if (!_rcon.Connected && DateTime.UtcNow < _nextRcon) return;
        try
        {
            if (!_rcon.Connected)
                await _rcon.ConnectAsync("127.0.0.1", _details.RconPort, _details.RconPassword, TimeSpan.FromSeconds(4));
            var players = Replies.ParseList(await _rcon.SendAsync("list", CommandTimeout));
            var tps = Replies.ParseTps(await _rcon.SendAsync("tps", CommandTimeout));
            if (!_alive) return;
            (_players, _tps, _rconProblem) = (players, tps, null);
            if (players?.Online > 0) _playersSeen = true;
            _ready = true; // RCON only opens once the worlds are loaded.
        }
        catch (Exception e) when (e is UserError or IOException or TimeoutException or System.Net.Sockets.SocketException)
        {
            (_players, _tps) = (null, null);
            if (e is UserError)
            {
                // A wrong password stays wrong until the server restarts. Don't fill its log with attempts.
                _nextRcon = DateTime.UtcNow.AddMinutes(1);
                _rconProblem = e.Message;
            }
            else if (_ready) _rconProblem = $"RCON on port {_details.RconPort} is not answering.";
        }
    }

    void Refresh()
    {
        try { _details = ReadDetails(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    ServerFolder.Details ReadDetails()
    {
        _jar = _folder.FindJar();
        return _folder.Read(BackupRoots);
    }

    /// <summary>The server was taken off the list. It keeps running, but the panel lets go of it.</summary>
    public async Task CloseAsync()
    {
        _removed = true;
        await _rcon.DisposeAsync();
    }
}
