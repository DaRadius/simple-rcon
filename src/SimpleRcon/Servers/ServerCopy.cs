using SimpleRcon.Minecraft;

namespace SimpleRcon.Servers;

/// <param name="Skipped">Files the running server has locked.</param>
/// <param name="LeftOut">Folders and files that aren't part of the server itself.</param>
public sealed record CopyReport(List<string> Skipped, List<string> LeftOut);

/// <summary>
/// Copies a server folder to make a new server. Only what the server itself needs is taken. Scripts and
/// tools kept in the same folder are left out: they often point at the original, or hold its passwords.
/// </summary>
public static class ServerCopy
{
    static readonly string[] Folders = ["plugins", "mods", "config", "libraries", "versions", "cache", "scenes"];
    static readonly string[] FileTypes = [".jar", ".yml", ".yaml", ".json", ".properties", ".toml", ".conf"];
    static readonly string[] OtherFiles = ["eula.txt", "server-icon.png"];

    // Belong to the original and never wanted in a copy, so not worth mentioning.
    static readonly string[] Expected = ["backups", "logs", "crash-reports", "debug", "stop.flag", "restart.flag"];

    // Plugins that open a port of their own, or sign in to something, which two servers can't share.
    static readonly string[] Unshareable = ["BlueMap", "dynmap", "squaremap", "Pl3xMap", "Plan", "Geyser-Spigot", "Votifier", "DiscordSRV", "EssentialsDiscord"];

    static readonly StringComparer Same = StringComparer.OrdinalIgnoreCase;

    public static CopyReport Make(string source, string target, string level, bool worlds, Job job, CancellationToken ct = default)
    {
        var files = new List<(FileInfo File, string Relative)>();
        var report = new CopyReport([], []);
        foreach (var item in new DirectoryInfo(source).EnumerateFileSystemInfos())
        {
            var quiet = item.Name.StartsWith('.') || Expected.Contains(item.Name, Same) || item.Extension is ".bak" or ".new" or ".log" or ".simple-rcon-part";
            if (quiet) continue;
            if (item is DirectoryInfo folder)
            {
                var world = IsWorld(folder, level);
                if (world && !worlds) continue;
                if (world || Folders.Contains(folder.Name, Same)) files.AddRange(Inside(source, folder));
                else report.LeftOut.Add(folder.Name);
            }
            else if (item is FileInfo file)
            {
                if (FileTypes.Contains(file.Extension, Same) || OtherFiles.Contains(file.Name, Same)) files.Add((file, file.Name));
                else report.LeftOut.Add(file.Name);
            }
        }

        var total = files.Sum(f => f.File.Length);
        if (Backups.FreeSpaceFor(target) is { } free && free < total + (512L << 20))
            throw new UserError($"There isn't enough free space for a copy. It needs {Backups.Size(total)}, and only {Backups.Size(free)} is free on that drive.");

        job.Next("Copying files", total);
        var buffer = new byte[1 << 20];
        foreach (var (file, relative) in files)
        {
            var to = Path.Combine(target, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            if (!CopyFile(file, to, buffer, job, ct) && File.Exists(file.FullName)) report.Skipped.Add(relative.Replace('\\', '/'));
        }
        return report;
    }

    /// <summary>Any folder with a level.dat is a world, so extra worlds made by plugins count too.</summary>
    static bool IsWorld(DirectoryInfo folder, string level)
    {
        var main = level.Split('/', '\\')[0];
        return Same.Equals(folder.Name, main) || Same.Equals(folder.Name, main + "_nether") || Same.Equals(folder.Name, main + "_the_end")
            || File.Exists(Path.Combine(folder.FullName, "level.dat"));
    }

    static IEnumerable<(FileInfo, string)> Inside(string source, DirectoryInfo top)
    {
        var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
        foreach (var file in top.EnumerateFiles("*", options))
        {
            var inside = Path.GetRelativePath(top.FullName, file.FullName).Replace('\\', '/');
            if (file.Name == "session.lock" || file.Name.EndsWith(".simple-rcon-part")) continue;
            if (top.Name.ToLowerInvariant() is "plugins" or "mods" && Backups.SkipInPlugins.Any(s => inside.StartsWith(s + "/", StringComparison.OrdinalIgnoreCase))) continue;
            yield return (file, Path.GetRelativePath(source, file.FullName));
        }
    }

    /// <summary>False if the running server has some of the file locked. Problems with the copy itself are thrown.</summary>
    static bool CopyFile(FileInfo file, string to, byte[] buffer, Job job, CancellationToken ct)
    {
        FileStream from;
        try { from = new(file.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
        var whole = false;
        using (from)
        {
            using (var copy = new FileStream(to, FileMode.CreateNew, FileAccess.Write))
                while (true)
                {
                    ct.ThrowIfCancellationRequested();
                    int read;
                    try { read = from.Read(buffer); }
                    catch (IOException) { break; }
                    if (read == 0) { whole = true; break; }
                    copy.Write(buffer, 0, read);
                    job.Count(read);
                }
            if (whole) File.SetLastWriteTimeUtc(to, file.LastWriteTimeUtc); // The newest server jar is the one that starts.
            else File.Delete(to);
        }
        return whole;
    }

    /// <summary>Gives the copy its own ports, RCON password and message, so both servers can run at once.</summary>
    public static void MakeSeparate(string folder, string name, Ports ports)
    {
        var path = Path.Combine(folder, "server.properties");
        var changes = NewServer.Identity(name, ports);
        ServerProperties.Write(path, changes);
        File.Delete(path + ".bak"); // It holds the original's password.
        foreach (var kind in new[] { "plugins", "config" })
        {
            var voice = Path.Combine(folder, kind, "voicechat", "voicechat-server.properties");
            // Without a number of its own, voice chat follows the game port, which is already different.
            if (!int.TryParse(ServerProperties.Read(voice).GetValueOrDefault("port"), out var port) || port <= 0) continue;
            ServerProperties.Write(voice, new Dictionary<string, string> { ["port"] = ports.Voice.ToString() });
            File.Delete(voice + ".bak");
        }
    }

    /// <summary>What the person should know about this copy.</summary>
    public static List<string> Notes(string folder, string original, bool worlds, CopyReport report)
    {
        var notes = new List<string>();
        var skipped = report.Skipped.ToList();
        if (skipped.RemoveAll(s => s.StartsWith("plugins/LuckPerms/", StringComparison.OrdinalIgnoreCase)) > 0)
            notes.Add($"Permissions are not in the copy yet, because {original} keeps that database locked while it runs. Start the copy, then type this in its console: lp import {Backups.PermissionsExport}");
        if (skipped.Count > 0)
            notes.Add($"{skipped.Count} {(skipped.Count == 1 ? "file was" : "files were")} in use by {original} and left out: {Few(skipped)}. Copy it while it is offline to include everything.");
        if (!worlds) notes.Add("The worlds were not copied. New ones are made the first time it starts.");
        if (report.LeftOut.Count > 0) notes.Add($"Left out, because they are not part of the server: {Few(report.LeftOut.Order(Same).ToList(), 8)}.");
        var plugins = Path.Combine(folder, "plugins");
        var shared = Unshareable.Where(p => Directory.Exists(Path.Combine(plugins, p))).ToList();
        if (shared.Count > 0)
            notes.Add($"{string.Join(", ", shared)} {(shared.Count == 1 ? "has its" : "have their")} own port or account. Change it in the copy's plugin settings before running both servers.");
        return notes;
    }

    static string Few(List<string> names, int most = 3) =>
        string.Join(", ", names.Take(most)) + (names.Count > most ? $" and {names.Count - most} more" : "");
}
