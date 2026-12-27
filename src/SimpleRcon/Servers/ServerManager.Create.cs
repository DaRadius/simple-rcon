using SimpleRcon.Minecraft;

namespace SimpleRcon.Servers;

/// <summary>Makes new servers: a fresh one, or a copy of one in the panel. One at a time.</summary>
public sealed partial class ServerManager
{
    sealed class Creation(string name, string folder, bool copy) : IDisposable
    {
        public long Id { get; } = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        public string Name { get; } = name;
        public string Folder { get; } = folder;

        /// <summary>Everything is put together here, so a half-made server never looks like a finished one.</summary>
        public string Part { get; } = folder + ".simple-rcon-part";
        public Job Job { get; } = new("copy");
        public CancellationTokenSource Cancel { get; } = new();
        public volatile CreationStatus? Result;

        public CreationStatus Status => Result ?? new(Id, Name, copy, false, false, Job.Phase, Job.Percent, null, null, []);
        public void Finish(string? problem, string? serverId, IEnumerable<string> notes) =>
            Result = new(Id, Name, copy, true, problem is null, "", null, problem, serverId, [.. notes]);
        public void Dispose() => Cancel.Dispose();
    }

    readonly object _creating = new();
    volatile Creation? _creation;

    public CreationStatus? CreationNow => _creation?.Status;

    static StringComparison SamePath => OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    /// <summary>What the page suggests: the start of a folder name beside the first server, and the next free ports.</summary>
    public object NewServerDefaults()
    {
        var beside = store.All.Count > 0 ? Path.GetDirectoryName(store.All[0].Folder) : null;
        beside ??= OperatingSystem.IsWindows() ? @"C:\" : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return new { folderStart = Path.Combine(beside, "MinecraftServer-"), ports = Ports.Choose(Ports.Taken(store.All.Select(s => s.Folder))) };
    }

    /// <summary>Checks everything that can be checked at once, then carries on in the background.</summary>
    public void StartCreation(NewServerRequest r)
    {
        lock (_creating)
        {
            if (_creation is { Result: null }) throw new UserError("Another server is being made. Wait for it to finish.");
            var name = CheckName(r.Name ?? "", null);
            var memory = CheckMemory(r.MemoryMb);
            var from = r.From is null ? null : Get(r.From);
            if (from is null) NewServer.Check(r);
            var creation = new Creation(name, CheckNewFolder(r.Folder ?? ""), from is not null);
            try
            {
                if (Directory.Exists(creation.Part)) Directory.Delete(creation.Part, recursive: true); // Left by one that was interrupted.
                Directory.CreateDirectory(creation.Part);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                throw new UserError($"The panel can't make a folder there: {e.Message} Choose another place.");
            }
            _creation?.Dispose();
            _creation = creation;
            _ = Task.Run(() => CreateAsync(creation, r, memory, from));
        }
    }

    /// <summary>Stops the one being made, or clears away the result of the last one.</summary>
    public void CancelCreation()
    {
        lock (_creating)
            if (_creation is { Result: null } running) running.Cancel.Cancel();
            else { _creation?.Dispose(); _creation = null; }
    }

    async Task CreateAsync(Creation creation, NewServerRequest r, int memory, ServerInstance? from)
    {
        var (job, part, ct) = (creation.Job, creation.Part, creation.Cancel.Token);
        try
        {
            var notes = new List<string>();
            CopyReport? copied = null;
            if (from is null)
            {
                job.Next($"Looking for Paper {r.Version}");
                var build = await paper.FindAsync(r.Version ?? "", ct);
                job.Next($"Downloading Paper {build.Version}", build.Size);
                await paper.DownloadAsync(build, Path.Combine(part, build.FileName), job.Count, ct);
            }
            else copied = await from.CopyToAsync(part, r.Worlds, job, ct);

            job.Next("Finishing");
            // Chosen last, so nothing that started in the meantime has them.
            var ports = Ports.Choose(Ports.Taken(store.All.Select(s => s.Folder)));
            if (copied is null) NewServer.WriteSettings(part, creation.Name, r, ports);
            else
            {
                ServerCopy.MakeSeparate(part, creation.Name, ports);
                notes.AddRange(ServerCopy.Notes(part, from!.Config.Name, r.Worlds, copied));
            }
            if (new ServerFolder(part).FindJar() is { } jar)
                try { await Java.FindAsync(from?.Config.JavaPath, Java.NeededBy(jar)); }
                catch (UserError e) { notes.Add(e.Message); }
            else notes.Add("There is no server jar in the copy, because the original has none. Put one in its folder before starting it.");

            ct.ThrowIfCancellationRequested();
            await MoveIntoPlaceAsync(part, creation.Folder);
            var config = new ServerConfig
            {
                Id = NewId(), Name = creation.Name, Folder = creation.Folder, MemoryMb = memory,
                JavaPath = from?.Config.JavaPath, RestartAfterCrash = from?.Config.RestartAfterCrash ?? true,
            };
            store.Save(config);
            var server = Open(config);
            foreach (var note in notes) server.Log.Add("warn", note); // Still there to read after the page is closed.
            notes.Insert(0, $"Players connect on port {ports.Game}. RCON uses {ports.Rcon}{(server.Status().VoicePort is { } voice ? $" and voice chat uses {voice}" : "")}.");
            creation.Finish(null, config.Id, notes);
        }
        catch (Exception e)
        {
            try { Directory.Delete(part, recursive: true); }
            catch (Exception d) when (d is IOException or UnauthorizedAccessException) { log.LogWarning("Could not delete {Folder}: {Reason}", part, d.Message); }
            var cancelled = e is OperationCanceledException && ct.IsCancellationRequested;
            if (e is not UserError && !cancelled) log.LogError(e, "Could not make {Server}", creation.Name);
            creation.Finish(cancelled ? "Cancelled. Nothing was kept." : e is UserError ? e.Message : $"The server could not be made: {e.Message}", null, []);
        }
    }

    static async Task MoveIntoPlaceAsync(string part, string folder)
    {
        for (var attempt = 1; ; attempt++)
            try
            {
                if (Directory.Exists(folder)) Directory.Delete(folder); // Only works on an empty folder.
                Directory.Move(part, folder);
                return;
            }
            // Virus scanners open new files for a moment, which stops Windows from moving their folder.
            catch (Exception e) when (e is IOException or UnauthorizedAccessException && attempt < 20) { await Task.Delay(500); }
    }

    string CheckNewFolder(string folder)
    {
        folder = folder.Trim().Trim('"');
        if (!Path.IsPathFullyQualified(folder)) throw new UserError(@"Enter the full folder path, such as C:\MinecraftServer-Creative.");
        folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        if (!SafePath.IsFileName(Path.GetFileName(folder))) throw new UserError("Choose a folder with a normal name, not a whole drive.");
        if (File.Exists(folder) || Directory.Exists(folder) && Directory.EnumerateFileSystemEntries(folder).Any())
            throw new UserError($"That folder already has something in it. Add a new name to the end, such as {Path.Combine(folder, "Creative")}.");
        foreach (var server in store.All)
            if (folder.Equals(server.Folder, SamePath) || folder.StartsWith(server.Folder + Path.DirectorySeparatorChar, SamePath))
                throw new UserError($"That is inside the folder of {server.Name}. Choose a place outside it.");
        return folder;
    }
}
