using System.Diagnostics;
using System.IO.Compression;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace SimpleRcon.Minecraft;

public sealed record JavaInstall(string Path, int Version);

/// <summary>Finds a Java that can run a given server jar.</summary>
public static partial class Java
{
    static string Exe => OperatingSystem.IsWindows() ? "java.exe" : "java";

    public static async Task<JavaInstall> FindAsync(string? chosen, int? needed)
    {
        if (!string.IsNullOrWhiteSpace(chosen))
        {
            var version = await VersionOfAsync(chosen)
                ?? throw new UserError($"The Java path in this server's settings does not work: {chosen}");
            if (version < needed)
                throw new UserError($"This server needs Java {needed} or newer, but its settings point to Java {version}. Clear the Java path to let the panel find one.");
            return new(chosen, version);
        }

        var found = new List<JavaInstall>();
        foreach (var path in Candidates().Distinct())
            if (await VersionOfAsync(path) is { } version) found.Add(new(path, version));

        // The oldest one that is new enough is the safest for plugins. If the jar does not say what it
        // needs, the newest is most likely to work.
        var best = needed is null
            ? found.MaxBy(j => j.Version)
            : found.Where(j => j.Version >= needed).MinBy(j => j.Version);
        if (best is not null) return best;

        var have = found.Count == 0 ? "No Java was found on this PC." : $"The newest Java on this PC is {found.Max(j => j.Version)}.";
        throw new UserError($"This server needs Java {needed?.ToString() ?? "to run"}{(needed is null ? "" : " or newer")}. {have} Install Temurin{(needed is null ? "" : " " + needed)} from adoptium.net, then start the server again.");
    }

    static IEnumerable<string> Candidates()
    {
        if (OperatingSystem.IsWindows())
        {
            var programs = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            foreach (var vendor in new[] { "Eclipse Adoptium", "Java", "Microsoft", "Zulu", "Amazon Corretto", "BellSoft" })
            {
                var folder = System.IO.Path.Combine(programs, vendor);
                if (!Directory.Exists(folder)) continue;
                foreach (var install in Directory.GetDirectories(folder))
                {
                    var exe = System.IO.Path.Combine(install, "bin", Exe);
                    if (File.Exists(exe)) yield return exe;
                }
            }
        }
        if (Environment.GetEnvironmentVariable("JAVA_HOME") is { Length: > 0 } home)
        {
            var exe = System.IO.Path.Combine(home.Trim('"'), "bin", Exe);
            if (File.Exists(exe)) yield return exe;
        }
        foreach (var folder in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(System.IO.Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            var exe = System.IO.Path.Combine(folder.Trim('"'), Exe);
            if (File.Exists(exe)) yield return exe;
        }
    }

    static async Task<int?> VersionOfAsync(string path)
    {
        var (code, output) = await RunAsync(path, ["-version"]);
        return code == 0 ? ParseVersion(output) : null;
    }

    public static int? ParseVersion(string output)
    {
        var m = VersionText().Match(output);
        if (!m.Success) return null;
        var major = int.Parse(m.Groups[1].Value);
        return major == 1 && m.Groups[2].Success ? int.Parse(m.Groups[2].Value) : major;
    }

    /// <summary>The Java version a server jar asks for, if it says.</summary>
    public static int? NeededBy(string jar)
    {
        try
        {
            using var file = new FileStream(jar, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var zip = new ZipArchive(file);
            if (zip.GetEntry("version.json") is not { } entry) return null;
            using var stream = entry.Open();
            using var json = JsonDocument.Parse(stream);
            return json.RootElement.TryGetProperty("java_version", out var v) && v.TryGetInt32(out var version) ? version : null;
        }
        catch (Exception e) when (e is InvalidDataException or JsonException or InvalidOperationException) { return null; }
    }

    /// <summary>Runs Java briefly and returns what it printed. Code -1 means it could not run.</summary>
    public static async Task<(int Code, string Output)> RunAsync(string java, IEnumerable<string> args)
    {
        var info = new ProcessStartInfo(java)
        {
            RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true,
            // If Java fails badly it writes a crash report where it runs. Keep those out of the way.
            WorkingDirectory = System.IO.Path.GetTempPath(),
        };
        foreach (var arg in args) info.ArgumentList.Add(arg);
        try
        {
            using var process = Process.Start(info)!;
            var output = process.StandardOutput.ReadToEndAsync();
            var error = process.StandardError.ReadToEndAsync();
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            try { await process.WaitForExitAsync(cts.Token); }
            catch (OperationCanceledException) { process.Kill(); return (-1, "Java did not respond."); }
            return (process.ExitCode, await error + await output);
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException) { return (-1, e.Message); }
    }

    /// <summary>The flags start.bat uses (Aikar's flags), with the server's own memory size.</summary>
    public static string[] Flags(int memoryMb) =>
    [
        $"-Xms{memoryMb}M", $"-Xmx{memoryMb}M",
        "-XX:+UseG1GC", "-XX:+ParallelRefProcEnabled", "-XX:MaxGCPauseMillis=200",
        "-XX:+UnlockExperimentalVMOptions", "-XX:+DisableExplicitGC", "-XX:+AlwaysPreTouch",
        "-XX:G1NewSizePercent=30", "-XX:G1MaxNewSizePercent=40", "-XX:G1HeapRegionSize=8M",
        "-XX:G1ReservePercent=20", "-XX:G1HeapWastePercent=5", "-XX:G1MixedGCCountTarget=4",
        "-XX:InitiatingHeapOccupancyPercent=15", "-XX:G1MixedGCLiveThresholdPercent=90",
        "-XX:SurvivorRatio=32", "-XX:+PerfDisableSharedMem", "-XX:MaxTenuringThreshold=1",
        "-Dusing.aikars.flags=https://mcflags.emc.gs", "-Daikars.new.flags=true",
    ];

    [GeneratedRegex("version \"(\\d+)(?:\\.(\\d+))?")]
    private static partial Regex VersionText();
}
