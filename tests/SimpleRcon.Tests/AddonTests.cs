using System.IO.Compression;
using SimpleRcon.Minecraft;
using SimpleRcon.Servers;

namespace SimpleRcon.Tests;

public sealed class AddonTests : IDisposable
{
    readonly string _server = Directory.CreateTempSubdirectory("simple-rcon-test-").FullName;
    readonly AddonFolder _addons;

    public AddonTests() => _addons = new(_server, "plugins");
    public void Dispose() => Directory.Delete(_server, recursive: true);

    string Upload(string entry, string text)
    {
        var path = _addons.NewUpload();
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        using var writer = new StreamWriter(zip.CreateEntry(entry).Open());
        writer.Write(text);
        return path;
    }

    InstallResult Install(string name, string version, bool running, string? file = null) =>
        _addons.Install(Upload("plugin.yml", $"name: {name}\nversion: '{version}'\nmain: a.B\n"), file ?? $"{name}-{version}.jar", _ => running);

    string[] Files(string folder = "") => [.. Directory.GetFiles(Path.Combine(_server, "plugins", folder), "*.jar").Select(f => Path.GetFileName(f)!).Order()];

    [Fact]
    public void Reads_plugin_yml()
    {
        var values = AddonJar.TopLevel("# hi\r\nname: \"My: Plugin\" # yes\r\nversion: 1.0 # no\r\ndescription: >\r\n  long\r\ncommands:\r\n  name: wrong\r\nurl: https://a.b/c\r\n");
        Assert.Equal(("My: Plugin", "1.0", "https://a.b/c"), (values["name"], values["version"], values["url"]));
        Assert.False(values.ContainsKey("description"));
    }

    [Fact]
    public void Updating_a_stopped_server_moves_the_old_version_away()
    {
        Install("Kits", "1.0", running: false);
        var result = Install("kits", "2.0", running: false);
        Assert.Equal((true, "1.0", false), (result.Replaced, result.OldVersion, result.Waiting));
        Assert.Equal(["kits-2.0.jar"], Files());
        Assert.Equal(["Kits-1.0.jar"], Files("_old"));
    }

    [Fact]
    public void A_running_server_gets_new_plugins_now_and_updates_later()
    {
        Assert.False(Install("Kits", "1.0", running: true).Waiting);
        Assert.True(Install("Kits", "2.0", running: true).Waiting);
        Assert.Equal(["Kits-1.0.jar"], Files());

        // A third version replaces the one that was waiting. The panel can restart in between.
        Assert.True(Install("Kits", "3.0", running: true).Waiting);
        var reopened = new AddonFolder(_server, "plugins");
        Assert.Single(reopened.Changes);
        var (done, problems) = reopened.Apply();
        Assert.Empty(problems);
        Assert.Equal("Updated Kits from 1.0 to 3.0", Assert.Single(done).What);
        Assert.Equal(["Kits-3.0.jar"], Files());
        Assert.Equal(["Kits-1.0.jar", "Kits-2.0.jar"], Files("_old"));
        Assert.Empty(new AddonFolder(_server, "plugins").Changes);
    }

    [Fact]
    public void Removing_can_be_cancelled_and_undone()
    {
        Install("Kits", "1.0", running: false);
        Assert.True(_addons.Remove("Kits-1.0.jar", _ => true));
        Assert.Equal("remove", Assert.Single(_addons.Installed()).Waiting);
        _addons.Cancel(Assert.Single(_addons.Changes).Id);
        Assert.Null(Assert.Single(_addons.Installed()).Waiting);

        Assert.False(_addons.Remove("Kits-1.0.jar", _ => false));
        Assert.Empty(Files());
        _addons.Restore("Kits-1.0.jar", _ => false);
        Assert.Equal(["Kits-1.0.jar"], Files());
        Assert.Empty(Files("_old"));
    }

    [Fact]
    public void Same_file_name_with_new_content_is_an_update_and_nothing_in_old_is_overwritten()
    {
        for (var v = 1; v <= 3; v++) Install("Kits", $"{v}.0", running: false, "Kits.jar");
        Assert.Equal(["Kits (2).jar", "Kits.jar"], Files("_old"));
        Assert.Equal("3.0", Assert.Single(_addons.Installed()).Version);
        _addons.Restore("Kits (2).jar", _ => false);
        Assert.Equal(["Kits.jar"], Files());
        Assert.Equal("2.0", Assert.Single(_addons.Installed()).Version);
    }

    [Fact]
    public void If_the_old_jar_is_stuck_nothing_changes()
    {
        if (!OperatingSystem.IsWindows()) return; // Only Windows refuses to move an open file.
        Install("Kits", "1.0", running: true);
        Install("Kits", "2.0", running: true);
        using (new FileStream(Path.Combine(_server, "plugins", "Kits-1.0.jar"), FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            Assert.Single(_addons.Apply().Problems);
        Assert.Equal(["Kits-1.0.jar"], Files());
        Assert.Single(_addons.Apply().Done);
        Assert.Equal(["Kits-2.0.jar"], Files());
    }

    [Theory]
    [InlineData(true, "[Kits] Enabling Kits v2.0")]
    [InlineData(false, "[KitsExtra] Enabling KitsExtra v2.0")]
    [InlineData(false, "[Kits] Enabling Kits v2.0", "Error occurred while enabling Kits v2.0 (Is it up to date?)", "[Kits] Disabling Kits v2.0")]
    [InlineData(false, "Could not load plugin 'Kits-2.0.jar' in folder 'plugins'")]
    public void The_log_shows_whether_a_plugin_started(bool started, params string[] log)
    {
        var outcome = new AddonOutcome("Kits", "1.0", "2.0", false);
        Assert.Equal(started, outcome.Started(log, "plugins"));
        Assert.Null(outcome.Started(log, "mods"));
        Assert.Equal(started, Assert.Single(AddonReport.From([outcome], log, "plugins").Items).Ok);
    }

    [Theory]
    [InlineData("fabric.mod.json", "{\"id\":\"sodium\"}", "Fabric mod")]
    [InlineData("velocity-plugin.json", "{}", "proxy")]
    [InlineData("other.txt", "", "not a plugin")]
    [InlineData("plugin.yml", "version: 1", "has no name")]
    public void Explains_jars_that_do_not_belong(string entry, string text, string reason) =>
        Assert.Contains(reason, Assert.Throws<UserError>(() => _addons.Install(Upload(entry, text), "a.jar", _ => false)).Message);

    [Fact]
    public void Refuses_damaged_files_bad_names_and_repeats()
    {
        var broken = _addons.NewUpload();
        File.WriteAllText(broken, "<html>404</html>");
        Assert.Contains("damaged", Assert.Throws<UserError>(() => _addons.Install(broken, "a.jar", _ => false)).Message);
        foreach (var name in new[] { "../a.jar", "a.zip", "..\\a.jar", "a:b.jar", "con.jar" })
            Assert.Throws<UserError>(() => Install("A", "1", false, name));
        Install("Kits", "1.0", false);
        Assert.Contains("already installed", Assert.Throws<UserError>(() => _addons.Install(Copy("Kits-1.0.jar"), "Kits-1.0.jar", _ => false)).Message);
    }

    string Copy(string file)
    {
        var path = _addons.NewUpload();
        File.Copy(Path.Combine(_server, "plugins", file), path);
        return path;
    }
}
