namespace SimpleRcon.Servers;

public sealed record JobStatus(string Kind, string Phase, int? Percent);

/// <param name="Id">When it finished, so a page can tell a new result from one it already showed.</param>
public sealed record JobResult(long Id, bool Ok, string Text);

public sealed partial class ServerInstance
{
    static readonly TimeSpan SaveTimeout = TimeSpan.FromMinutes(3);
    public const int KeepAutomatic = 48; // The same as the backup script, so the two agree.

    Job? _job;
    JobResult? _jobResult;

    /// <summary>Whether anyone has played since the last automatic backup. Unknown counts as yes.</summary>
    volatile bool _playersSeen = true;

    /// <summary>Where new backups go.</summary>
    string BackupRoot => _config.BackupFolder ?? Backups.Folder(_config.Folder);

    /// <summary>Where backups are found: the chosen folder, and the server's own, which may still have older ones.</summary>
    string[] BackupRoots => [.. new[] { BackupRoot, Backups.Folder(_config.Folder) }.Distinct(SamePath)];

    static StringComparer SamePath => OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    /// <summary>Chooses where backups go. Null or the server's own backups folder means the default.</summary>
    public void SetBackupFolder(string? path)
    {
        if (_job is not null) throw new UserError("Wait for the backup, restore or copy to finish.");
        string? chosen = null;
        if (!string.IsNullOrWhiteSpace(path))
        {
            path = path.Trim().Trim('"');
            if (!Path.IsPathFullyQualified(path)) throw new UserError(@"Enter the full folder path, such as D:\Minecraft backups.");
            path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
            var server = Path.TrimEndingDirectorySeparator(Path.GetFullPath(_config.Folder));
            if (!SamePath.Equals(path, Backups.Folder(server)))
            {
                if (SamePath.Equals(path, server) || path.StartsWith(server + Path.DirectorySeparatorChar, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
                    throw new UserError("Choose a folder outside the server folder, or use the default. Backups inside it could end up in the next backup.");
                if (!Directory.Exists(path)) throw new UserError($"That folder was not found: {path}");
                try
                {
                    var test = Path.Combine(path, $".simple-rcon-test-{Guid.NewGuid():N}");
                    File.WriteAllText(test, "");
                    File.Delete(test);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    throw new UserError("The panel can't save files in that folder. Choose another one.");
                }
                chosen = path;
            }
        }
        Update(_config with { BackupFolder = chosen });
        Refresh();
    }

    JobStatus? JobNow => _job is { } job ? new(job.Kind, job.Phase, job.Percent) : null;

    public object ListBackups() =>
        new { backups = Backups.List(BackupRoots), free = Backups.FreeSpaceFor(BackupRoot), keep = KeepAutomatic,
            folder = BackupRoot, isDefault = _config.BackupFolder is null };

    public void StartBackup(string? label) =>
        _ = RunJobAsync(label is null ? "backup" : "archive", job => BackupCoreAsync(job, label is null ? "manual" : "archive", label));

    public void StartRestore(string name, bool worlds, bool settings)
    {
        if (!worlds && !settings) throw new UserError("Choose what to restore.");
        Backups.PathOf(BackupRoots, name);
        if (IsAlive()) throw new UserError("Stop the server first. A backup can only be restored while the server is offline.");
        _ = RunJobAsync("restore", job => RestoreCoreAsync(job, name, worlds, settings));
    }

    public void DeleteBackup(string name)
    {
        if (_job is not null) throw new UserError("Wait for the backup, restore or copy to finish.");
        Backups.Delete(BackupRoots, name);
    }

    public (Stream Content, string Name) DownloadBackup(string name) =>
        (new FileStream(Backups.PathOf(BackupRoots, name), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete), name);

    /// <summary>Starts a backup or restore. Throws at once if one is already running.</summary>
    Task<JobResult> RunJobAsync(string kind, Func<Job, Task<string>> work)
    {
        var job = new Job(kind);
        Claim(job);
        return Task.Run(async () =>
        {
            JobResult result;
            try { result = new(Now(), true, await work(job)); }
            catch (UserError e) { result = new(Now(), false, e.Message); }
            catch (Exception e)
            {
                _log.LogError(e, "{Kind} of {Server} failed", kind, _config.Name);
                result = new(Now(), false, $"The {(kind == "restore" ? "restore" : "backup")} failed: {e.Message}");
            }
            Log.Add(result.Ok ? "command" : "error", result.Text);
            lock (_historyLock) (_jobResult, _job) = (result, null);
            return result;
        });
    }

    /// <summary>One job at a time.</summary>
    void Claim(Job job)
    {
        lock (_historyLock)
        {
            if (_job is { } running)
                throw new UserError($"{(running.Kind switch { "restore" => "A restore is", "copy" => "A copy of this server is", _ => "A backup is" })} already running. Wait for it to finish.");
            _job = job;
        }
    }

    static long Now() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    async Task<string> BackupCoreAsync(Job job, string kind, string? label)
    {
        using var held = Backups.Lock(_config.Folder);
        Refresh();
        var running = IsAlive();
        var online = _players?.Online ?? 0;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            var made = await WithSavingPausedAsync(job, "no backup was made", () => Backups.Make(_config.Folder, _details.Level, kind, label, job, BackupRoot));
            Refresh(); // So Overview shows it as the last backup straight away.

            var where = kind == "archive" ? "archive\\" : "";
            Backups.WriteLog(BackupRoot, $"Backup OK: {where}{made.Name} ({made.Files} files, {made.Size / 1048576.0:0.0} MB, {clock.Elapsed.TotalSeconds:0}s, {(running ? $"server running, {online} online" : "server stopped")}, by Simple RCON)");
            var text = $"Backed up as {made.Name} ({Backups.Size(made.Size)}).";
            if (made.Skipped.Count > 0)
            {
                var list = string.Join(", ", made.Skipped.Take(3)) + (made.Skipped.Count > 3 ? $" and {made.Skipped.Count - 3} more" : "");
                text += $" {made.Skipped.Count} {(made.Skipped.Count == 1 ? "file was" : "files were")} in use by the server and left out: {list}.";
                Backups.WriteLog(BackupRoot, $"  Note: skipped {made.Skipped.Count} file(s) locked by the server: {list}");
            }
            if (kind == "auto")
                foreach (var removed in Backups.Rotate(BackupRoot, KeepAutomatic))
                    Backups.WriteLog(BackupRoot, $"Removed old automatic backup {removed}");
            return text;
        }
        catch (Exception e)
        {
            Backups.WriteLog(BackupRoot, $"Backup FAILED: {e.Message}");
            throw;
        }
    }

    /// <summary>
    /// Copies files while the server isn't writing to its worlds. A running server saves first and keeps
    /// going, and its own saving is turned back on afterwards whatever happens.
    /// </summary>
    async Task<T> WithSavingPausedAsync<T>(Job job, string otherwise, Func<T> copy)
    {
        if (!IsAlive()) return await Task.Run(copy);
        if (State != ServerState.Running) throw new UserError("The server is starting or stopping. Try again when it is online or offline.");
        await EnsureRconAsync();
        job.Next("Saving the world");
        try
        {
            // While the files are copied, the server must not write half a save into them.
            await SendAsync("save-off");
            if (!(await SendAsync("save-all flush", SaveTimeout)).Contains(SavedReply))
                throw new UserError($"The server did not confirm the save, so {otherwise}.");
            _savedUtc = DateTime.UtcNow;
            await ExportPermissionsAsync(job);
            return await Task.Run(copy);
        }
        finally
        {
            try
            {
                await EnsureRconAsync();
                await SendAsync("save-on");
            }
            catch (Exception e) when (e is UserError or IOException or TimeoutException or System.Net.Sockets.SocketException)
            {
                Log.Add("error", "Saving could not be turned back on. Type save-on in the console now.");
            }
        }
    }

    /// <summary>Copies this server into an empty folder. It can't start or stop until that is done.</summary>
    public async Task<CopyReport> CopyToAsync(string target, bool worlds, Job job, CancellationToken ct)
    {
        Claim(job);
        try
        {
            using var held = Backups.Lock(_config.Folder);
            Refresh();
            Log.Add("command", "Copying this server to make a new one");
            return await WithSavingPausedAsync(job, "nothing was copied", () => ServerCopy.Make(_config.Folder, target, _details.Level, worlds, job, ct));
        }
        finally { lock (_historyLock) _job = null; }
    }

    /// <summary>LuckPerms keeps its database locked while the server runs, so ask it for a copy it can read.</summary>
    async Task ExportPermissionsAsync(Job job)
    {
        var folder = Path.Combine(_config.Folder, "plugins", "LuckPerms");
        if (!Directory.Exists(folder)) return;
        job.Next("Saving permissions");
        var file = Path.Combine(folder, Backups.PermissionsExport + ".json.gz");
        File.Delete(file);
        await SendAsync("lp export " + Backups.PermissionsExport);
        long last = -1;
        for (var i = 0; i < 60; i++)
        {
            await Task.Delay(500);
            if (!File.Exists(file)) continue;
            var size = new FileInfo(file).Length;
            if (size > 0 && size == last) return;
            last = size;
        }
        Log.Add("warn", "LuckPerms did not finish saving the permissions within 30 seconds, so they may be missing from this backup.");
    }

    async Task<string> RestoreCoreAsync(Job job, string name, bool worlds, bool settings)
    {
        using var held = Backups.Lock(_config.Folder);
        Refresh();
        if (IsAlive()) throw new UserError("Stop the server first. A backup can only be restored while the server is offline.");
        // So a restore can be undone: restoring this one puts everything back as it was.
        job.Next("Backing up the server as it is now");
        var before = await Task.Run(() => Backups.Make(_config.Folder, _details.Level, "before-restore", null, job, BackupRoot));
        Backups.WriteLog(BackupRoot, $"Backup OK: {before.Name} (before restoring {name}, by Simple RCON)");
        if (IsAlive()) throw new UserError("The server was started during the restore, so nothing was changed.");
        var text = await Task.Run(() => Backups.Restore(_config.Folder, _details.Level, Backups.PathOf(BackupRoots, name), worlds, settings, job));
        Backups.WriteLog(BackupRoot, $"Restored {name} (by Simple RCON)");
        return $"{text} The server as it was before is saved as {before.Name}.";
    }

    /// <summary>Sends a command as part of a job, and shows it in the console.</summary>
    async Task<string> SendAsync(string command, TimeSpan? timeout = null)
    {
        Log.Add("command", "> " + command);
        var reply = (await _rcon.SendAsync(command, timeout ?? CommandTimeout)).TrimEnd();
        if (reply.Length > 0) Log.Add("reply", reply);
        return reply;
    }

    /// <summary>The panel has to stay in charge until saving is back on.</summary>
    public void CheckRemovable()
    {
        if (_job is not null) throw new UserError("Wait for the backup, restore or copy to finish.");
    }

    /// <summary>Stopping or starting in the middle of a backup, restore or copy would spoil it.</summary>
    void CheckNoJob(bool starting)
    {
        if (_job is not { } job) return;
        if (job.Kind == "restore") throw new UserError("Wait for the restore to finish.");
        if (job.Kind == "copy") throw new UserError("This server is being copied. Wait for that to finish, or the copy could be incomplete.");
        if (!starting) throw new UserError("Wait for the backup to finish. Stopping now could leave it incomplete.");
    }
}
