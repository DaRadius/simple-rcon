using System.Globalization;
using System.IO.Compression;
using System.Text.RegularExpressions;

namespace SimpleRcon.Servers;

/// <param name="Kind">auto, manual, archive, before-restore, or other for zips made some other way.</param>
public sealed record BackupFile(string Name, string Kind, string? Label, long Size, DateTime TimeUtc);

public sealed record MadeBackup(string Name, int Files, long Size, List<string> Skipped);

/// <summary>How far a backup or restore has got, for the page.</summary>
public sealed class Job(string kind)
{
    long _done, _total;

    public string Kind { get; } = kind;
    public string Phase { get; set; } = "Starting";
    public int? Percent { get { var total = Interlocked.Read(ref _total); return total > 0 ? (int)Math.Min(100, Interlocked.Read(ref _done) * 100 / total) : null; } }

    public void Count(long bytes) => Interlocked.Add(ref _done, bytes);

    public void Next(string phase, long total = 0)
    {
        Phase = phase;
        Interlocked.Exchange(ref _done, 0);
        Interlocked.Exchange(ref _total, total);
    }
}

/// <summary>
/// Zips of a server's worlds and settings, in its backups folder. The names, contents and log match
/// the PowerShell backup script, so the two can be used side by side and restore each other's backups.
/// Only automatic backups are ever deleted by themselves: the newest ones are kept.
/// </summary>
public static partial class Backups
{
    public const string PermissionsExport = "simple-rcon-backup";

    static readonly string[] ServerFiles = ["server.properties", "whitelist.json", "ops.json", "banned-players.json", "banned-ips.json", "bukkit.yml", "spigot.yml"];

    // Caches, old jars, and WorldEdit's undo history: large, and not needed to bring a server back.
    internal static readonly string[] SkipInPlugins = ["_old", "_pending", ".paper-remapped", "spark", "bStats", "FastAsyncWorldEdit/history", "FastAsyncWorldEdit/sessions"];

    // server.properties holds the ports and RCON password, so a backup of another server would break this one.
    static readonly string[] RestoredFiles = ["whitelist.json", "ops.json", "banned-players.json", "banned-ips.json", "bukkit.yml", "spigot.yml"];

    /// <summary>The server's own backups folder: where backups go unless another is chosen, and where the lock is.</summary>
    public static string Folder(string server) => Path.Combine(server, "backups");
    static string ArchiveFolder(string root) => Path.Combine(root, "archive");

    [GeneratedRegex(@"^(Backup|Archive)-(\d{4}-\d{2}-\d{2}_\d{2}-\d{2}-\d{2})(?:-(.+))?\.zip$", RegexOptions.IgnoreCase)]
    private static partial Regex Named();

    [GeneratedRegex(@"[^A-Za-z0-9 _-]")]
    private static partial Regex NotAllowed();

    /// <param name="roots">The folders backups are kept in: the chosen one first, then any earlier one.</param>
    public static BackupFile[] List(IEnumerable<string> roots)
    {
        IEnumerable<BackupFile> In(string folder, bool archived) => !Directory.Exists(folder) ? []
            : new DirectoryInfo(folder).EnumerateFiles("*.zip").Select(f => Describe(f, archived));
        return [.. roots.SelectMany(r => In(r, false).Concat(In(ArchiveFolder(r), true)))
            .DistinctBy(b => b.Name).OrderByDescending(b => b.TimeUtc)];
    }

    static BackupFile Describe(FileInfo file, bool archived)
    {
        var m = Named().Match(file.Name);
        var time = m.Success && DateTime.TryParseExact(m.Groups[2].Value, "yyyy-MM-dd_HH-mm-ss", CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var t)
            ? t.ToUniversalTime() : file.LastWriteTimeUtc;
        var rest = m.Success && m.Groups[3].Success ? m.Groups[3].Value : null;
        if (archived) return new(file.Name, "archive", rest?.Replace('-', ' '), file.Length, time);
        var kind = rest is "auto" or "manual" or "before-restore" ? rest : "other";
        return new(file.Name, kind, null, file.Length, time);
    }

    public static string PathOf(IEnumerable<string> roots, string name)
    {
        if (SafePath.IsFileName(name) && name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            foreach (var folder in roots.SelectMany(r => new[] { r, ArchiveFolder(r) }))
                if (File.Exists(Path.Combine(folder, name))) return Path.Combine(folder, name);
        throw new UserError($"The backup {name} isn't there any more.");
    }

    public static void Delete(IEnumerable<string> roots, string name) => File.Delete(PathOf(roots, name));

    /// <summary>The same lock file the backup script uses, so the two never run at once.</summary>
    public static FileStream Lock(string server)
    {
        Directory.CreateDirectory(Folder(server));
        try { return new FileStream(Path.Combine(Folder(server), "backup.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
        catch (IOException) { throw new UserError("Another backup is running right now, perhaps an automatic one. Try again in a minute."); }
    }

    public static void WriteLog(string root, string line)
    {
        try { File.AppendAllText(Path.Combine(root, "backup.log"), $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}  {line}{Environment.NewLine}"); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>Zips the server. Call while holding <see cref="Lock"/>, with saving paused if the server is running.</summary>
    /// <param name="kind">auto, manual, before-restore or archive.</param>
    /// <param name="root">Where to put it. The server's own backups folder if not given.</param>
    public static MadeBackup Make(string server, string level, string kind, string? label, Job job, string? root = null, CancellationToken ct = default)
    {
        root ??= Folder(server);
        var stamp = DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss", CultureInfo.InvariantCulture);
        string folder, name;
        if (kind == "archive")
        {
            var clean = Regex.Replace(NotAllowed().Replace(label ?? "", "").Trim(), @"\s+", "-");
            if (clean.Length > 50) clean = clean[..50].TrimEnd('-');
            (folder, name) = (ArchiveFolder(root), clean.Length > 0 ? $"Archive-{stamp}-{clean}.zip" : $"Archive-{stamp}.zip");
        }
        else (folder, name) = (root, $"Backup-{stamp}-{kind}.zip");
        Directory.CreateDirectory(folder);
        if (File.Exists(Path.Combine(folder, name))) throw new UserError("A backup was made this same second. Try again.");

        // Left by a backup that was interrupted. Nothing else can be writing one while the lock is held.
        foreach (var dir in new[] { root, ArchiveFolder(root) })
            if (Directory.Exists(dir)) foreach (var part in Directory.GetFiles(dir, "*.zip.partial")) File.Delete(part);

        var files = Collect(server, level);
        var total = files.Sum(f => f.File.Length);
        if (FreeSpace(folder) is { } free && free < total / 2 + (64L << 20))
            throw new UserError($"There isn't enough free space for a backup. The server is {Size(total)} before it is compressed, and only {Size(free)} is free on that drive.");

        job.Next("Copying files", total);
        var temp = Path.Combine(folder, name + ".partial");
        var skipped = new List<string>();
        var count = 0;
        try
        {
            using (var zip = ZipFile.Open(temp, ZipArchiveMode.Create))
                foreach (var (file, relative) in files)
                {
                    ct.ThrowIfCancellationRequested();
                    // Some plugin databases are locked by the running server, either the whole file or only
                    // part of it, in which case reading fails halfway. So each file is read in full before
                    // anything goes into the zip, and one that can't be read is left out and listed.
                    using var copy = ReadWhole(file, folder);
                    if (copy is null)
                    {
                        skipped.Add(relative);
                        job.Count(file.Length);
                        continue;
                    }
                    var entry = zip.CreateEntry(relative, CompressionLevel.Fastest);
                    if (file.LastWriteTime.Year is >= 1980 and < 2108) entry.LastWriteTime = file.LastWriteTime;
                    using (var target = entry.Open()) copy.CopyTo(target);
                    job.Count(file.Length);
                    count++;
                }
            File.Move(temp, Path.Combine(folder, name));
        }
        finally { File.Delete(temp); }
        return new(name, count, new FileInfo(Path.Combine(folder, name)).Length, skipped);
    }

    const long InMemory = 64L << 20;

    /// <summary>A full copy of the file to read from, or null if the server has some of it locked.</summary>
    static Stream? ReadWhole(FileInfo file, string spare)
    {
        Stream? copy = null;
        try
        {
            using var source = new FileStream(file.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16);
            // Big files are copied to a spare file on the same drive, rather than kept in memory.
            copy = source.Length <= InMemory ? new MemoryStream((int)source.Length)
                : new FileStream(Path.Combine(spare, $".copy-{Guid.NewGuid():N}.partial"), FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 1 << 16, FileOptions.DeleteOnClose);
            source.CopyTo(copy);
            copy.Position = 0;
            return copy;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            copy?.Dispose();
            if (e is IOException && new DriveInfo(Path.GetPathRoot(Path.GetFullPath(spare))!).AvailableFreeSpace < file.Length) throw;
            return null;
        }
    }

    static List<(FileInfo File, string Relative)> Collect(string server, string level)
    {
        var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
        var result = new List<(FileInfo, string)>();
        foreach (var top in new[] { level, $"{level}_nether", $"{level}_the_end", "plugins", "config", "scenes" }.Distinct())
        {
            var folder = new DirectoryInfo(Path.Combine(server, top));
            if (!folder.Exists) continue;
            foreach (var file in folder.EnumerateFiles("*", options))
            {
                var relative = Path.GetRelativePath(server, file.FullName).Replace('\\', '/');
                if (file.Name is "session.lock" || file.Name.EndsWith(".simple-rcon-part")) continue;
                if (top == "plugins" && SkipInPlugins.Any(s => relative.StartsWith($"plugins/{s}/", StringComparison.OrdinalIgnoreCase))) continue;
                result.Add((file, relative));
            }
        }
        foreach (var name in ServerFiles)
            if (new FileInfo(Path.Combine(server, name)) is { Exists: true } file) result.Add((file, name));
        return result;
    }

    /// <summary>Deletes the oldest automatic backups, keeping the newest. Returns the names it deleted.</summary>
    public static List<string> Rotate(string root, int keep)
    {
        if (!Directory.Exists(root)) return [];
        var old = new DirectoryInfo(root).GetFiles("Backup-*-auto.zip").OrderByDescending(f => f.Name).Skip(keep).ToList();
        foreach (var file in old) file.Delete();
        return [.. old.Select(f => f.Name)];
    }

    /// <summary>
    /// Puts a backup back. Worlds are replaced as a whole. Plugin settings and the other files are copied
    /// over the current ones, and nothing else is removed, so plugin versions and anything left out of the
    /// backup (such as a locked database) stay as they are. Call with the server off, holding <see cref="Lock"/>.
    /// </summary>
    public static string Restore(string server, string level, string zipPath, bool worlds, bool settings, Job job)
    {
        var name = Path.GetFileName(zipPath);
        using var zip = ZipFile.OpenRead(zipPath);
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(server));
        // Inside the server folder, so the worlds can be moved into place rather than copied.
        Directory.CreateDirectory(Folder(server));
        var temp = Path.Combine(Folder(server), $".restoring-{Guid.NewGuid():N}"[..20]);
        var tempFull = Path.GetFullPath(temp) + Path.DirectorySeparatorChar;

        string[] Parts(ZipArchiveEntry e) => e.FullName.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries);
        var files = zip.Entries.Where(e => e.Name.Length > 0).ToList();
        var worldNames = files.Select(Parts).Where(p => p.Length > 1 && p[0] is not ("plugins" or "config" or "scenes"))
            .Select(p => p[0]).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (worlds && worldNames.Count == 0) throw new UserError("This backup has no world in it.");

        bool Wanted(string[] p) =>
            worlds && p.Length > 1 && worldNames.Contains(p[0], StringComparer.OrdinalIgnoreCase)
            || settings && (p is ["plugins", _, _, ..] || p is ["config" or "scenes", _, ..] || p.Length == 1 && RestoredFiles.Contains(p[0], StringComparer.OrdinalIgnoreCase));
        var chosen = files.Where(e => Wanted(Parts(e))).ToList();
        if (chosen.Count == 0) throw new UserError("This backup has nothing of what you chose to restore.");

        job.Next("Unpacking the backup", chosen.Sum(e => e.Length));
        try
        {
            foreach (var entry in chosen)
            {
                var target = Path.GetFullPath(Path.Combine(temp, string.Join(Path.DirectorySeparatorChar, Parts(entry))));
                // A damaged or made-up zip can name a place outside the folder. Nothing is written for it.
                if (!target.StartsWith(tempFull, StringComparison.Ordinal) || Parts(entry).Any(p => p is "." or ".."))
                    throw new UserError("This backup looks damaged, so nothing was restored.");
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                entry.ExtractToFile(target, overwrite: true);
                job.Count(entry.Length);
            }

            job.Next("Putting the files in place");
            if (worlds)
                foreach (var world in worldNames)
                {
                    var current = Path.Combine(root, world);
                    var replaced = Path.Combine(temp, ".replaced", world);
                    if (Directory.Exists(current))
                    {
                        Directory.CreateDirectory(Path.GetDirectoryName(replaced)!);
                        Directory.Move(current, replaced);
                    }
                    try { Directory.Move(Path.Combine(temp, world), current); }
                    catch
                    {
                        if (Directory.Exists(replaced)) Directory.Move(replaced, current);
                        throw;
                    }
                }
            if (settings)
                foreach (var file in Directory.EnumerateFiles(temp, "*", SearchOption.AllDirectories))
                {
                    var relative = Path.GetRelativePath(temp, file);
                    var top = relative.Split(Path.DirectorySeparatorChar)[0];
                    if (top is ".replaced" || worlds && worldNames.Contains(top, StringComparer.OrdinalIgnoreCase)) continue;
                    var target = Path.Combine(root, relative);
                    Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                    File.Move(file, target, overwrite: true);
                }
        }
        finally
        {
            try { Directory.Delete(temp, recursive: true); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }

        var parts = new List<string> { $"Restored {(worlds && settings ? "the world and settings" : worlds ? "the world" : "the settings")} from {name}." };
        if (worlds && !worldNames.Contains(level, StringComparer.OrdinalIgnoreCase))
            parts.Add($"This backup's world is called {string.Join(", ", worldNames)}, but this server loads {level}. To use it, change level-name in server.properties.");
        if (settings && files.Select(Parts).FirstOrDefault(p => p is ["plugins", "LuckPerms", var f] && f.EndsWith(".json.gz")) is [_, _, var export])
            parts.Add($"Permissions were not changed. To bring back the ones in this backup, start the server and run: lp import {export[..^".json.gz".Length]}");
        return string.Join(' ', parts);
    }

    static long? FreeSpace(string folder)
    {
        try { return new DriveInfo(Path.GetPathRoot(Path.GetFullPath(folder))!).AvailableFreeSpace; }
        catch (Exception e) when (e is IOException or ArgumentException or UnauthorizedAccessException) { return null; }
    }

    public static long? FreeSpaceFor(string folder) => FreeSpace(folder);

    public static string Size(long bytes) => bytes >= 1L << 30 ? $"{bytes / (double)(1L << 30):0.0} GB" : $"{Math.Max(1, bytes >> 20)} MB";
}
