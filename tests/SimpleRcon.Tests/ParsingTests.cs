using SimpleRcon.Minecraft;

namespace SimpleRcon.Tests;

public class ParsingTests
{
    [Theory]
    [InlineData("There are 2 of a max of 15 players online: Steve, Alex", 2, 15, "Steve|Alex")]
    [InlineData("There are 2 of a max of 15 players online: Steve (8667ba71-b85a-4004-af54-457a9734eed7), Alex_2 (ec561538-f3fd-461d-aff5-086b22154bce)", 2, 15, "Steve|Alex_2")]
    [InlineData("There are 0 of a max of 20 players online: ", 0, 20, "")]
    [InlineData("There are 0 of a max of 20 players online:", 0, 20, "")]
    public void Reads_the_player_list(string reply, int online, int max, string names)
    {
        var list = Replies.ParseList(reply)!;
        Assert.Equal((online, max, names), (list.Online, list.Max, string.Join('|', list.Names)));
    }

    [Theory]
    [InlineData("\\u00A7", "§")]
    [InlineData("Hello \\u00A7c\\u2603", "Hello §c☃")]
    [InlineData("\\u00A", "u00A")] // Cut off: kept as it is, not an error.
    [InlineData("end\\", "end\\")]
    public void Reads_escaped_characters(string value, string expected) =>
        Assert.Equal(expected, ServerProperties.Parse($"motd={value}\r\n")["motd"]);

    [Theory]
    [InlineData("Steve has 2 tags: cast, simple_rcon_frozen", "cast|simple_rcon_frozen")]
    [InlineData("Steve has 1 tags: cast", "cast")]
    [InlineData("Steve has no tags", "")]
    [InlineData("No entity was found", "")]
    public void Reads_tags(string reply, string tags) => Assert.Equal(tags, string.Join('|', Replies.ParseTags(reply)));

    [Fact]
    public void Reads_tps()
    {
        Assert.Equal([20, 19.87, 15], Replies.ParseTps("TPS from last 1m, 5m, 15m: *20.0, 19.87, 15.0\n")!);
        Assert.Null(Replies.ParseTps("Unknown or incomplete command, see below for error"));
    }

    [Theory]
    [InlineData("openjdk version \"25.0.1\" 2025-10-21 LTS", 25)]
    [InlineData("java version \"1.8.0_401\"", 8)]
    [InlineData("openjdk version \"26\" 2026-03-17", 26)]
    public void Reads_the_java_version(string output, int version) => Assert.Equal(version, Java.ParseVersion(output));

    [Theory]
    [InlineData("[12:00:00] [Server thread/INFO]: Done (12.345s)! For help, type \"help\"", true)]
    [InlineData("[12:00:00] [Async Chat Thread - #0/INFO]: <Steve> Done (1.0s)!", false)]
    public void Knows_when_the_server_is_ready(string line, bool ready) => Assert.Equal(ready, LogTail.IsReady(line));
}

public sealed class FileTests : IDisposable
{
    readonly string _folder = Directory.CreateTempSubdirectory("simple-rcon-test-").FullName;
    string In(string name) => Path.Combine(_folder, name);
    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Fact]
    public void Changing_properties_leaves_every_other_byte_alone()
    {
        File.WriteAllText(In("p"), "#comment é\r\nmotd=\\u00A7c⚠ TEST\\: yes\r\nrcon.port=1\r\n");
        ServerProperties.Write(In("p"), new Dictionary<string, string> { ["rcon.port"] = "25575", ["enable-rcon"] = "true" });
        Assert.Equal("#comment é\r\nmotd=\\u00A7c⚠ TEST\\: yes\r\nrcon.port=25575\r\nenable-rcon=true\r\n", File.ReadAllText(In("p")));
        Assert.Equal("§c⚠ TEST: yes", ServerProperties.Read(In("p"))["motd"]);
        Assert.Contains("rcon.port=1\r\n", File.ReadAllText(In("p.bak")));
    }

    [Fact]
    public void Knows_how_often_worlds_save_and_the_newest_backup()
    {
        var server = new ServerFolder(_folder);
        Assert.Null(server.Read().AutosaveMinutes);
        Assert.Null(server.Read().LastBackup);

        File.WriteAllText(In("bukkit.yml"), "settings:\n  x: 1\nticks-per:\n  animal-spawns: 400\n  autosave: 6000\n");
        Directory.CreateDirectory(In("config"));
        File.WriteAllText(In("config/paper-world-defaults.yml"), "chunks:\n  auto-save-interval: default\n");
        Assert.Equal(5, server.Read().AutosaveMinutes);
        File.WriteAllText(In("config/paper-world-defaults.yml"), "chunks:\n  auto-save-interval: 1200\n");
        Assert.Equal(1, server.Read().AutosaveMinutes);

        Directory.CreateDirectory(In("backups/archive"));
        foreach (var (name, hour) in new[] { ("backups/a.zip", 1), ("backups/archive/b.zip", 3), ("backups/c.zip", 2), ("backups/d.zip.partial", 4) })
        {
            File.WriteAllText(In(name), "");
            File.SetLastWriteTimeUtc(In(name), new(2026, 1, 1, hour, 0, 0, DateTimeKind.Utc));
        }
        Assert.Equal("b.zip", server.Read().LastBackup!.Name);
    }

    [Fact]
    public void Follows_the_log_through_split_lines_and_a_restart()
    {
        var log = new LogTail(In("latest.log"));
        Assert.Empty(log.Poll());

        File.WriteAllText(In("latest.log"), "[10:00:00] [Server thread/INFO]: one\n[10:00:01] [Server thr");
        Assert.Equal("[10:00:00] [Server thread/INFO]: one", Assert.Single(log.Poll()).Text);
        File.AppendAllText(In("latest.log"), "ead/WARN]: §ctwo\u001b[0m\r\n");
        Assert.Equal(("warn", "[10:00:01] [Server thread/WARN]: two"), (log.Poll() is [var l] ? (l.Kind, l.Text) : default));

        // The new log is already longer than the old one was when it is first seen.
        File.WriteAllText(In("latest.log"), string.Concat(Enumerable.Range(0, 50).Select(i => $"[11:00:00] [Server thread/INFO]: new {i}\n")));
        Assert.Equal(50, log.Poll().Count);
        Assert.Empty(log.Poll());
    }

    [Fact]
    public void A_character_split_between_reads_survives()
    {
        var log = new LogTail(In("latest.log"));
        var bytes = "[10:00:00] [Server thread/INFO]: ☃\n"u8.ToArray();
        File.WriteAllBytes(In("latest.log"), bytes[..^3]);
        log.Poll();
        File.WriteAllBytes(In("latest.log"), bytes);
        Assert.EndsWith("☃", Assert.Single(log.Poll()).Text);
    }
}
