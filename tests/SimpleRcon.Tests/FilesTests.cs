using System.Text;
using SimpleRcon.Servers;

namespace SimpleRcon.Tests;

public sealed class FilesTests : IDisposable
{
    readonly string _top = Directory.CreateTempSubdirectory("simple-rcon-test-").FullName;
    readonly string _server;
    readonly ServerFiles _files;

    public FilesTests()
    {
        _server = Directory.CreateDirectory(Path.Combine(_top, "server")).FullName;
        Directory.CreateDirectory(Path.Combine(_server, "plugins", "Kits"));
        File.WriteAllText(Path.Combine(_top, "outside.txt"), "private");
        _files = new(_server, Path.Combine(_top, "copies"));
    }

    public void Dispose() => Directory.Delete(_top, recursive: true);

    string In(string name) => Path.Combine(_server, name);
    FileView View(string path) => Assert.IsType<FileView>(_files.Open(path));

    [Theory]
    [InlineData("../outside.txt")]
    [InlineData("plugins/../../outside.txt")]
    [InlineData("..\\outside.txt")]
    [InlineData("plugins/.. /x")]
    [InlineData("C:\\Windows\\win.ini")]
    [InlineData("server.properties:stream")]
    [InlineData("NUL")]
    [InlineData("plugins/con.txt")]
    public void Refuses_paths_that_lead_out(string path)
    {
        Assert.Throws<UserError>(() => _files.Open(path));
        Assert.Throws<UserError>(() => _files.Download(path));
        Assert.Throws<UserError>(() => _files.Save(path, "x", null, true));
    }

    [Fact]
    public void A_leading_slash_still_means_the_server_folder()
    {
        Assert.Throws<UserError>(() => _files.Open("/etc/passwd"));
        Assert.Equal(["plugins"], Assert.IsType<FolderView>(_files.Open("/")).Entries.Select(e => e.Name));
    }

    [Fact]
    public void Refuses_links_that_lead_out()
    {
        try
        {
            File.CreateSymbolicLink(In("link.txt"), Path.Combine(_top, "outside.txt"));
            Directory.CreateSymbolicLink(In("linked"), _top);
        }
        catch (IOException) { return; } // Windows only allows links for administrators.
        Assert.Throws<UserError>(() => _files.Open("link.txt"));
        Assert.Throws<UserError>(() => _files.Open("linked/outside.txt"));
    }

    [Fact]
    public void Saving_keeps_the_format_and_an_earlier_version()
    {
        byte[] original = [.. Encoding.UTF8.Preamble, .. "a: é\r\nb: 2\r\n"u8];
        File.WriteAllBytes(In("x.yml"), original);
        var view = View("x.yml");
        Assert.Equal("a: é\nb: 2\n", view.Text);
        Assert.Null(_files.Save("x.yml", "a: é\nb: 3\n", view.Version, false));
        Assert.Equal([.. Encoding.UTF8.Preamble, .. "a: é\r\nb: 3\r\n"u8], File.ReadAllBytes(In("x.yml")));
        Assert.Equal("a: é\nb: 2\n", _files.ReadCopy("x.yml", Assert.Single(_files.CopiesOf("x.yml")).Id));

        // Saving the same text again changes nothing and keeps no copy.
        _files.Save("x.yml", "a: é\nb: 3\n", View("x.yml").Version, false);
        Assert.Single(_files.CopiesOf("x.yml"));
    }

    [Fact]
    public void Does_not_overwrite_changes_made_elsewhere()
    {
        File.WriteAllText(In("a.txt"), "one");
        var version = View("a.txt").Version;
        File.WriteAllText(In("a.txt"), "two");
        Assert.Equal("changed", Assert.Throws<UserError>(() => _files.Save("a.txt", "mine", version, false)).Code);
        Assert.Equal("two", File.ReadAllText(In("a.txt")));
        _files.Save("a.txt", "mine", version, overwrite: true);
        Assert.Equal("mine", File.ReadAllText(In("a.txt")));
    }

    [Fact]
    public void Passwords_in_server_properties_are_hidden_and_survive_saving()
    {
        File.WriteAllText(In("server.properties"), "motd=hi\nrcon.password=s3cret$1\nmanagement-server-secret=\n");
        var view = View("server.properties");
        Assert.DoesNotContain("s3cret", view.Text);
        Assert.True(view.HidesSecrets);
        Assert.EndsWith("management-server-secret=\n", view.Text);

        _files.Save("server.properties", view.Text!.Replace("motd=hi", "motd=yo"), view.Version, false);
        Assert.Equal("motd=yo\nrcon.password=s3cret$1\nmanagement-server-secret=\n", File.ReadAllText(In("server.properties")));
        Assert.DoesNotContain("s3cret", _files.ReadCopy("server.properties", _files.CopiesOf("server.properties")[0].Id));

        view = View("server.properties");
        _files.Save("server.properties", view.Text!.Replace(ServerFiles.Hidden, "new-one"), view.Version, false);
        Assert.Contains("rcon.password=new-one\n", File.ReadAllText(In("server.properties")));
    }

    [Fact]
    public void Warns_about_text_the_server_will_not_read()
    {
        File.WriteAllText(In("a.yml"), "");
        File.WriteAllText(In("a.json"), "");
        Assert.Contains("line 2 starts with a tab", _files.Save("a.yml", "a:\n\tb: 1\n", View("a.yml").Version, false));
        Assert.Contains("line 2 has a mistake", _files.Save("a.json", "{\n  oops\n}", View("a.json").Version, false));
    }

    [Fact]
    public void Only_text_can_be_edited()
    {
        File.WriteAllBytes(In("level.dat"), [1, 0, 2]);
        Assert.NotNull(View("level.dat").Problem);
        Assert.Null(View("level.dat").Text);
        File.WriteAllBytes(In("old.txt"), [(byte)'c', 0xE9]);
        Assert.Equal("cé", View("old.txt").Text);
        Assert.Throws<UserError>(() => _files.Save("old.txt", "☃", View("old.txt").Version, false));
        _files.Save("old.txt", "éé", View("old.txt").Version, false);
        Assert.Equal([0xE9, 0xE9], File.ReadAllBytes(In("old.txt")));
    }

    [Fact]
    public async Task Uploads_ask_before_replacing_and_keep_the_old_file()
    {
        await _files.UploadAsync("plugins/Kits", "kit.yml", new MemoryStream("1"u8.ToArray()), false, default);
        var again = await Assert.ThrowsAsync<UserError>(() => _files.UploadAsync("plugins/Kits", "kit.yml", new MemoryStream("2"u8.ToArray()), false, default));
        Assert.Equal("exists", again.Code);
        await _files.UploadAsync("plugins/Kits", "kit.yml", new MemoryStream("2"u8.ToArray()), true, default);
        Assert.Equal("2", View("plugins/Kits/kit.yml").Text);
        Assert.Equal("1", _files.ReadCopy("plugins/Kits/kit.yml", Assert.Single(_files.CopiesOf("plugins/Kits/kit.yml")).Id));
        await Assert.ThrowsAsync<UserError>(() => _files.UploadAsync("plugins", "../x.txt", Stream.Null, false, default));
        await Assert.ThrowsAsync<UserError>(() => _files.UploadAsync("..", "x.txt", Stream.Null, false, default));
        Assert.Single(Directory.GetFiles(In("plugins/Kits")));
    }
}
