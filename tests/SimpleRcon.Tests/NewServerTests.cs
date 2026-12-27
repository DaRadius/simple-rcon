using SimpleRcon.Minecraft;
using SimpleRcon.Servers;

namespace SimpleRcon.Tests;

public sealed class NewServerTests : IDisposable
{
    readonly string _root = Directory.CreateTempSubdirectory("simple-rcon-new-").FullName;
    string Source => Path.Combine(_root, "source");
    string Target => Path.Combine(_root, "target");

    public NewServerTests() { Directory.CreateDirectory(Source); Directory.CreateDirectory(Target); }
    public void Dispose() => Directory.Delete(_root, recursive: true);

    void Put(string path, string text = "x")
    {
        var full = Path.Combine(Source, path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, text);
    }

    string[] Copied() => [.. Directory.EnumerateFiles(Target, "*", SearchOption.AllDirectories)
        .Select(f => Path.GetRelativePath(Target, f).Replace('\\', '/')).Order(StringComparer.Ordinal)];

    [Fact]
    public void VersionsAreSortedWithoutTestReleasesOrVeryOldOnes()
    {
        var json = """{"project":{"id":"paper"},"versions":{"1.21":["1.21.9","1.21.11","1.21.11-rc3"],"26.2":["26.2"],"26.10":["26.10"],"1.18":["1.18.2","1.18.1"],"1.8":["1.8.8"]}}""";
        Assert.Equal(["26.10", "26.2", "1.21.11", "1.21.9", "1.18.2"], PaperDownloads.ParseVersions(json));
        Assert.Throws<UserError>(() => PaperDownloads.ParseVersions("{}"));
        Assert.Throws<UserError>(() => PaperDownloads.ParseVersions("<html>"));
    }

    [Fact]
    public void TheNewestStableBuildIsChosen()
    {
        static string Build(int id, string channel) =>
            """{"id":ID,"channel":"CH","downloads":{"server:default":{"name":"p.jar","checksums":{"sha256":"ab"},"size":5,"url":"https://x/ID"}}}""".Replace("ID", id.ToString()).Replace("CH", channel);
        var json = $"[{Build(9, "ALPHA")},{Build(7, "STABLE")},{Build(8, "STABLE")}]";
        Assert.Equal(new PaperBuild("26.2", 8, "https://x/8", "ab", 5), PaperDownloads.ParseStable("26.2", json));
        Assert.Null(PaperDownloads.ParseStable("26.2", $"[{Build(9, "ALPHA")}]"));
        Assert.Null(PaperDownloads.ParseStable("26.2", "[]"));
    }

    [Fact]
    public void PortsMoveTogetherToTheFirstFreeSet()
    {
        Assert.Equal(new Ports(25565, 25575, 24454), Ports.Choose(new HashSet<int>()));
        Assert.Equal(new Ports(25567, 25577, 24456), Ports.Choose(new HashSet<int> { 25565, 25576 }));
        // The tenth game port is the first server's RCON port.
        var ten = Enumerable.Range(25565, 10).Append(25575).ToHashSet();
        Assert.Equal(25576, Ports.Choose(ten).Game);
    }

    [Fact]
    public void ACopyTakesTheServerAndLeavesTheRest()
    {
        foreach (var path in new[] { "paper-1.jar", "bukkit.yml", "ops.json", "eula.txt", "main/level.dat", "main/session.lock", "world/level.dat",
            "plugins/A.jar", "plugins/A/config.yml", "plugins/_old/A.jar", "plugins/spark/x", "config/paper-global.yml", "scenes/a.json",
            "backups/b.zip", "logs/latest.log", "tools/duckdns.txt", "start.bat", "server.properties.bak", ".paper/x" }) Put(path);
        var report = ServerCopy.Make(Source, Target, "main", worlds: true, new Job("copy"));
        Assert.Equal(["bukkit.yml", "config/paper-global.yml", "eula.txt", "main/level.dat", "ops.json", "paper-1.jar",
            "plugins/A.jar", "plugins/A/config.yml", "scenes/a.json", "world/level.dat"], Copied());
        Assert.Equal(["start.bat", "tools"], report.LeftOut.Order());
        Assert.Empty(report.Skipped);
    }

    [Fact]
    public void WorldsCanBeLeftOut()
    {
        foreach (var path in new[] { "main/level.dat", "main_nether/DIM-1/r", "extra/level.dat", "plugins/A.jar" }) Put(path);
        var report = ServerCopy.Make(Source, Target, "main", worlds: false, new Job("copy"));
        Assert.Equal(["plugins/A.jar"], Copied());
        Assert.Empty(report.LeftOut);
    }

    [Fact]
    public void ALockedFileIsListedAndNotHalfCopied()
    {
        if (!OperatingSystem.IsWindows()) return; // Only Windows enforces these locks.
        Put("plugins/LuckPerms/db.mv.db", new string('x', 5000));
        Put("plugins/A.jar");
        using var held = new FileStream(Path.Combine(Source, "plugins/LuckPerms/db.mv.db"), FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite);
        held.Lock(4000, 100);
        var report = ServerCopy.Make(Source, Target, "main", true, new Job("copy"));
        Assert.Equal(["plugins/LuckPerms/db.mv.db"], report.Skipped);
        Assert.Equal(["plugins/A.jar"], Copied());
        Assert.Contains(ServerCopy.Notes(Target, "Live", true, report), n => n.Contains("lp import"));
    }

    [Fact]
    public void ACopyGetsItsOwnIdentity()
    {
        File.WriteAllText(Path.Combine(Target, "server.properties"), "#Kept\nmotd=Old\nserver-port=25565\nrcon.password=secret\nlevel-name=main\n");
        ServerCopy.MakeSeparate(Target, "Künstler \\ test", new(25570, 25580, 24460));
        var p = ServerProperties.Read(Path.Combine(Target, "server.properties"));
        Assert.Equal(("Künstler \\ test", "25570", "25580", "main"), (p["motd"], p["server-port"], p["rcon.port"], p["level-name"]));
        Assert.Equal(24, p["rcon.password"].Length);
        Assert.False(File.Exists(Path.Combine(Target, "server.properties.bak")));
        Assert.StartsWith("#Kept\n", File.ReadAllText(Path.Combine(Target, "server.properties")));
    }
}
