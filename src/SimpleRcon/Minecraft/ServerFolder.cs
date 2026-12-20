using System.Text.RegularExpressions;

namespace SimpleRcon.Minecraft;

/// <summary>What a server folder says about itself. Always read fresh: these files can change at any time.</summary>
public sealed partial class ServerFolder(string path)
{
    public string Path { get; } = path;

    public string PropertiesPath => In("server.properties");
    public string LogPath => In("logs", "latest.log");

    string In(params string[] parts) => System.IO.Path.Combine([Path, .. parts]);

    public sealed record Details(
        int GamePort, bool RconEnabled, int RconPort, string RconPassword, int? VoicePort, string Level, int MaxPlayers,
        double? AutosaveMinutes, Backup? LastBackup);

    public sealed record Backup(string Name, DateTime TimeUtc);

    /// <param name="backupFolders">Where its backups are kept. The server's own backups folder if not given.</param>
    public Details Read(IEnumerable<string>? backupFolders = null)
    {
        var p = ServerProperties.Read(PropertiesPath);
        return new(
            Number(p, "server-port", 25565),
            p.GetValueOrDefault("enable-rcon") == "true",
            Number(p, "rcon.port", 25575),
            p.GetValueOrDefault("rcon.password", ""),
            VoicePort(),
            p.GetValueOrDefault("level-name") is { Length: > 0 } level ? level : "world",
            Number(p, "max-players", 20),
            AutosaveMinutes(),
            LastBackup(backupFolders ?? [In("backups")]));
    }

    int? VoicePort()
    {
        foreach (var kind in new[] { In("plugins", "voicechat"), In("config", "voicechat") })
        {
            var voice = ServerProperties.Read(System.IO.Path.Combine(kind, "voicechat-server.properties"));
            if (voice.TryGetValue("port", out var text) && int.TryParse(text, out var port) && port > 0) return port;
        }
        return null;
    }

    [GeneratedRegex(@"^\s+autosave:\s*(-?\d+)", RegexOptions.Multiline)]
    private static partial Regex BukkitAutosave();

    [GeneratedRegex(@"^\s+auto-save-interval:\s*(-?\d+)", RegexOptions.Multiline)]
    private static partial Regex PaperAutosave();

    /// <summary>How often the worlds are saved. Zero means never, and null means the server doesn't say.</summary>
    double? AutosaveMinutes()
    {
        // Paper's own setting wins if it has a number. Normally it says "default", which means Bukkit's.
        var ticks = Find(PaperAutosave(), In("config", "paper-world-defaults.yml")) ?? Find(BukkitAutosave(), In("bukkit.yml"));
        return ticks is null ? null : Math.Max(0, ticks.Value) / 1200.0;

        static int? Find(Regex setting, string file)
        {
            try { return File.Exists(file) && setting.Match(File.ReadAllText(file)) is { Success: true } m && int.TryParse(m.Groups[1].Value, out var n) ? n : null; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
        }
    }

    static Backup? LastBackup(IEnumerable<string> folders) => folders.SelectMany(f => new[] { f, System.IO.Path.Combine(f, "archive") })
        .Where(Directory.Exists)
        .SelectMany(folder => new DirectoryInfo(folder).EnumerateFiles("*.zip"))
        .MaxBy(f => f.LastWriteTimeUtc) is { } newest ? new(newest.Name, newest.LastWriteTimeUtc) : null;

    static int Number(Dictionary<string, string> p, string key, int fallback) =>
        int.TryParse(p.GetValueOrDefault(key), out var value) ? value : fallback;

    /// <summary>The newest server jar, so updating is just dropping a newer Paper jar in.</summary>
    public string? FindJar()
    {
        if (!Directory.Exists(Path)) return null;
        foreach (var pattern in new[] { "paper*.jar", "purpur*.jar", "folia*.jar", "fabric-server*.jar", "server.jar" })
        {
            var newest = new DirectoryInfo(Path).GetFiles(pattern).MaxBy(f => f.LastWriteTimeUtc);
            if (newest is not null) return newest.FullName;
        }
        return null;
    }

    public bool LooksLikeServer => File.Exists(PropertiesPath) || FindJar() is not null;

    public bool EulaAccepted => ServerProperties.Read(In("eula.txt")).GetValueOrDefault("eula")?.ToLowerInvariant() == "true";

    /// <summary>
    /// Windows only: the running server keeps session.lock locked, which makes reading it fail.
    /// It is opened fully shared and never locked here, so this can't get in the way of a server
    /// that is starting at the same moment.
    /// </summary>
    public bool WorldIsLocked(string level)
    {
        try
        {
            using var file = new FileStream(In(level, "session.lock"), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1);
            file.ReadByte();
            return false;
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { return false; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return true; }
    }

    /// <summary>True when the folder's start.bat stays off if it finds a stop.flag, instead of looping.</summary>
    public bool StartScriptUsesStopFlag
    {
        get
        {
            try { return File.Exists(In("start.bat")) && File.ReadAllText(In("start.bat")).Contains("stop.flag"); }
            catch (IOException) { return false; }
        }
    }

    public string StopFlag => In("stop.flag");

    public void ClearFlags()
    {
        File.Delete(In("stop.flag"));
        File.Delete(In("restart.flag"));
    }
}
