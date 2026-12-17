using System.Text.Json;
using SimpleRcon.Minecraft;

namespace SimpleRcon.Servers;

/// <param name="Waiting">"update" or "remove" when a change to it is waiting for the server to stop.</param>
/// <param name="Duplicate">Another jar in the folder is the same plugin, which the server can't load twice.</param>
public sealed record Addon(string File, string Name, string? Version, string? Description, long Size, DateTime ModifiedUtc, bool Duplicate, string? Waiting);

/// <summary>A change that has to wait, because the running server has the old jar open.</summary>
public sealed record AddonChange(string Id, string Name, string? OldVersion, string? NewVersion, string? NewFile, string[] OldFiles);

public sealed record InstallResult(string Name, string? Version, string? OldVersion, bool Replaced, bool Waiting);

/// <summary>
/// The plugins folder (or mods, for Fabric). Windows won't let a running server's jars be moved, so
/// updates and removals are kept in _pending and made when the server has stopped.
/// Nothing is deleted: whatever gets replaced or removed goes to _old.
/// </summary>
public sealed class AddonFolder
{
    static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    readonly object _lock = new();
    readonly string _folder, _old, _pending, _changesFile;
    List<AddonChange> _changes;

    public string Kind { get; }

    public AddonFolder(string serverFolder, string kind)
    {
        Kind = kind;
        _folder = Path.Combine(serverFolder, kind);
        _old = Path.Combine(_folder, "_old");
        _pending = Path.Combine(_folder, "_pending");
        _changesFile = Path.Combine(_pending, "changes.json");
        try { _changes = File.Exists(_changesFile) ? JsonSerializer.Deserialize<List<AddonChange>>(File.ReadAllText(_changesFile), Json) ?? [] : []; }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException) { _changes = []; }
    }

    public AddonChange[] Changes { get { lock (_lock) return [.. _changes]; } }

    public Addon[] Installed() { lock (_lock) return List(_folder); }
    public Addon[] Old() { lock (_lock) return [.. List(_old).OrderByDescending(a => a.ModifiedUtc)]; }

    Addon[] List(string folder)
    {
        if (!Directory.Exists(folder)) return [];
        var jars = new DirectoryInfo(folder).GetFiles("*.jar").Select(f =>
        {
            AddonJar? jar = null;
            try { jar = AddonJar.Read(f.FullName, f.Name, Kind); }
            catch (Exception e) when (e is UserError or IOException or UnauthorizedAccessException) { }
            var waiting = _changes.FirstOrDefault(c => c.OldFiles.Contains(f.Name, Names));
            return new Addon(f.Name, jar?.Name ?? Path.GetFileNameWithoutExtension(f.Name), jar?.Version, jar?.Description,
                f.Length, f.LastWriteTimeUtc, false, folder != _folder || waiting is null ? null : waiting.NewFile is null ? "remove" : "update");
        }).ToList();
        return [.. jars.Select(a => a with { Duplicate = folder == _folder && jars.Count(b => Names.Equals(a.Name, b.Name)) > 1 })
            .OrderBy(a => a.Name, Names)];
    }

    static StringComparer Names => StringComparer.OrdinalIgnoreCase;

    /// <summary>A place to save an upload: on the same disk, and where the server won't try to load it.</summary>
    public string NewUpload()
    {
        Directory.CreateDirectory(_pending);
        return Path.Combine(_pending, $"{Guid.NewGuid():N}.upload");
    }

    /// <summary>Installs the jar saved at <paramref name="upload"/>, replacing any other version of the same plugin.</summary>
    /// <param name="inUse">Whether the running server has the plugin with this name open.</param>
    public InstallResult Install(string upload, string fileName, Func<string, bool> inUse)
    {
        CheckName(fileName);
        var jar = AddonJar.Read(upload, fileName, Kind);
        lock (_lock)
        {
            var old = List(_folder).Where(a => Names.Equals(a.Name, jar.Name) || Names.Equals(a.File, fileName)).ToArray();
            var waiting = _changes.FirstOrDefault(c => Names.Equals(c.Name, jar.Name));
            if (old is [var same] && SameContent(Path.Combine(_folder, same.File), upload))
            {
                if (waiting is null) throw new UserError($"{jar.Name} {jar.Version} is already installed.");
                CancelCore(waiting); // It was going to be removed or replaced, and now it stays.
                File.Delete(upload);
                return new(jar.Name, jar.Version, null, false, false);
            }
            if (waiting is not null) CancelCore(waiting);

            var oldVersion = old.FirstOrDefault()?.Version;
            var oldFiles = old.Select(a => a.File).ToArray();
            if (!old.Any(a => inUse(a.Name)))
            {
                Swap(oldFiles, upload, fileName);
                return new(jar.Name, jar.Version, oldVersion, old.Length > 0, false);
            }

            // Another waiting change can use the same file name, so this one gets its own.
            var id = Guid.NewGuid().ToString("N")[..8];
            File.Move(upload, WaitingPath(id, fileName));
            _changes.Add(new(id, jar.Name, oldVersion, jar.Version, fileName, oldFiles));
            Save();
            return new(jar.Name, jar.Version, oldVersion, true, true);
        }
    }

    /// <summary>Returns true if it has to wait for the server to stop.</summary>
    public bool Remove(string fileName, Func<string, bool> inUse)
    {
        CheckName(fileName);
        lock (_lock)
        {
            var addon = List(_folder).FirstOrDefault(a => a.File == fileName) ?? throw new UserError($"{fileName} is not in the {Kind} folder any more.");
            if (addon.Waiting == "remove") return true;
            if (_changes.FirstOrDefault(c => c.OldFiles.Contains(fileName, Names)) is { } waiting) CancelCore(waiting);
            if (!inUse(addon.Name)) { Swap([fileName], null, null); return false; }
            _changes.Add(new(Guid.NewGuid().ToString("N")[..8], addon.Name, addon.Version, null, null, [fileName]));
            Save();
            return true;
        }
    }

    /// <summary>Puts a jar from _old back. Whatever version is there now goes to _old instead.</summary>
    public InstallResult Restore(string fileName, Func<string, bool> inUse)
    {
        CheckName(fileName);
        var source = Path.Combine(_old, fileName);
        if (!File.Exists(source)) throw new UserError($"{fileName} is not in the _old folder any more.");
        var copy = NewUpload();
        File.Copy(source, copy);
        try
        {
            // "Name (2).jar" is how _old keeps two files with the same name apart.
            var result = Install(copy, System.Text.RegularExpressions.Regex.Replace(fileName, @" \(\d+\)\.jar$", ".jar"), inUse);
            File.Delete(source);
            return result;
        }
        finally { File.Delete(copy); }
    }

    public void Cancel(string id)
    {
        lock (_lock) CancelCore(_changes.FirstOrDefault(c => c.Id == id) ?? throw new UserError("That change is not waiting any more."));
    }

    void CancelCore(AddonChange change)
    {
        if (change.NewFile is not null && File.Exists(WaitingPath(change.Id, change.NewFile)))
            MoveToOld(WaitingPath(change.Id, change.NewFile), change.NewFile);
        _changes.Remove(change);
        Save();
    }

    /// <summary>Makes the waiting changes. Call only while the server is off. Returns what happened, for the console.</summary>
    public List<(bool Ok, string Text)> Apply()
    {
        var report = new List<(bool, string)>();
        lock (_lock)
        {
            foreach (var change in _changes.ToList())
            {
                var upload = change.NewFile is null ? null : WaitingPath(change.Id, change.NewFile);
                try
                {
                    if (upload is not null && !File.Exists(upload)) throw new IOException("the new file is missing");
                    Swap([.. change.OldFiles.Where(f => File.Exists(Path.Combine(_folder, f)))], upload, change.NewFile);
                    _changes.Remove(change);
                    Save();
                    report.Add((true, change.NewFile is null ? $"Removed {change.Name} {change.OldVersion}" : $"Updated {change.Name} from {change.OldVersion} to {change.NewVersion}"));
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    report.Add((false, $"{change.Name} could not be changed yet: {e.Message}"));
                }
            }
        }
        return report;
    }

    string WaitingPath(string id, string fileName) => Path.Combine(_pending, $"{id}-{fileName}");

    /// <summary>Moves the old files out and the new one in. If any step fails, everything goes back.</summary>
    void Swap(string[] oldFiles, string? newPath, string? newFile)
    {
        var moved = new List<(string From, string To)>();
        try
        {
            foreach (var file in oldFiles)
            {
                var from = Path.Combine(_folder, file);
                moved.Add((from, MoveToOld(from, file)));
            }
            if (newPath is not null) File.Move(newPath, Path.Combine(_folder, newFile!));
        }
        catch
        {
            foreach (var (from, to) in moved) File.Move(to, from);
            throw;
        }
    }

    string MoveToOld(string path, string fileName)
    {
        Directory.CreateDirectory(_old);
        var target = Path.Combine(_old, fileName);
        for (var n = 2; File.Exists(target); n++)
            target = Path.Combine(_old, $"{Path.GetFileNameWithoutExtension(fileName)} ({n}).jar");
        File.Move(path, target);
        return target;
    }

    void Save()
    {
        Directory.CreateDirectory(_pending);
        File.WriteAllText(_changesFile + ".new", JsonSerializer.Serialize(_changes, Json));
        File.Move(_changesFile + ".new", _changesFile, overwrite: true);
    }

    static void CheckName(string fileName)
    {
        if (!fileName.EndsWith(".jar", StringComparison.OrdinalIgnoreCase)) throw new UserError($"{fileName} is not a .jar file.");
        if (!SafePath.IsFileName(fileName)) throw new UserError("That file name can't be used. Rename the file and try again.");
    }

    static bool SameContent(string a, string b)
    {
        if (new FileInfo(a).Length != new FileInfo(b).Length) return false;
        using var one = new FileStream(a, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var two = File.OpenRead(b);
        return System.Security.Cryptography.SHA256.HashData(one).AsSpan().SequenceEqual(System.Security.Cryptography.SHA256.HashData(two));
    }
}
