using System.IO.Compression;
using SimpleRcon.Servers;

namespace SimpleRcon.Tests;

public sealed class BackupTests : IDisposable
{
    readonly string _server = Directory.CreateTempSubdirectory("simple-rcon-test-").FullName;

    public BackupTests()
    {
        Write("main/region/r.0.0.mca", "world");
        Write("main/session.lock", "lock");
        Write("main_nether/region/r.0.0.mca", "nether");
        Write("plugins/Kits.jar", "jar v1");
        Write("plugins/Kits/config.yml", "kits: 1");
        Write("plugins/_old/Kits-0.9.jar", "old");
        Write("plugins/FastAsyncWorldEdit/history/1.bd", "undo");
        Write("plugins/LuckPerms/simple-rcon-backup.json.gz", "perms");
        Write("server.properties", "rcon.password=secret\nlevel-name=main\n");
        Write("whitelist.json", "[1]");
        Write("logs/latest.log", "log");
    }

    public void Dispose() => Directory.Delete(_server, recursive: true);

    string[] Roots => [Backups.Folder(_server)];
    string In(string path) => Path.Combine(_server, path);
    void Write(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(In(path))!);
        File.WriteAllText(In(path), text);
    }
    string Read(string path) => File.ReadAllText(In(path));

    MadeBackup Make(string kind = "manual", string? label = null)
    {
        using var held = Backups.Lock(_server);
        return Backups.Make(_server, "main", kind, label, new Job("backup"));
    }

    string Restore(string name, bool worlds, bool settings)
    {
        using var held = Backups.Lock(_server);
        return Backups.Restore(_server, "main", Backups.PathOf(Roots, name), worlds, settings, new Job("restore"));
    }

    [Fact]
    public void Backs_up_worlds_and_settings_but_not_caches_logs_or_locks()
    {
        var made = Make();
        using var zip = ZipFile.OpenRead(Backups.PathOf(Roots, made.Name));
        Assert.Equal(
            ["main/region/r.0.0.mca", "main_nether/region/r.0.0.mca", "plugins/Kits.jar", "plugins/Kits/config.yml", "plugins/LuckPerms/simple-rcon-backup.json.gz", "server.properties", "whitelist.json"],
            zip.Entries.Select(e => e.FullName).Order(StringComparer.Ordinal));
        Assert.Matches(@"^Backup-\d{4}-\d\d-\d\d_\d\d-\d\d-\d\d-manual\.zip$", made.Name);
        Assert.Equal("manual", Assert.Single(Backups.List(Roots)).Kind);
        Assert.Empty(Directory.GetFiles(Backups.Folder(_server), "*.partial"));
    }

    [Fact]
    public void Archives_get_a_tidy_label_and_their_own_folder()
    {
        var made = Make("archive", "  Before the finale! ");
        Assert.EndsWith("-Before-the-finale.zip", made.Name);
        Assert.True(File.Exists(In($"backups/archive/{made.Name}")));
        var listed = Assert.Single(Backups.List(Roots));
        Assert.Equal(("archive", "Before the finale"), (listed.Kind, listed.Label));
    }

    [Fact]
    public void Only_the_oldest_automatic_backups_are_deleted()
    {
        Directory.CreateDirectory(In("backups/archive"));
        foreach (var name in new[] { "backups/Backup-2026-01-01_00-00-00-auto.zip", "backups/Backup-2026-01-02_00-00-00-auto.zip",
            "backups/Backup-2026-01-03_00-00-00-auto.zip", "backups/Backup-2026-01-01_00-00-00-manual.zip", "backups/archive/Archive-2026-01-01_00-00-00.zip" })
            Write(name, "");
        Assert.Equal(["Backup-2026-01-01_00-00-00-auto.zip"], Backups.Rotate(Backups.Folder(_server), 2));
        Assert.Equal(4, Backups.List(Roots).Length);
    }

    [Fact]
    public void Restoring_the_world_replaces_it_and_keeps_everything_else()
    {
        var name = Make().Name;
        Write("main/region/r.0.0.mca", "griefed");
        Write("main/region/r.9.9.mca", "new area");
        Write("plugins/Kits/config.yml", "kits: 2");

        Restore(name, worlds: true, settings: false);
        Assert.Equal("world", Read("main/region/r.0.0.mca"));
        Assert.False(File.Exists(In("main/region/r.9.9.mca")));
        Assert.Equal("kits: 2", Read("plugins/Kits/config.yml"));
        Assert.False(Directory.Exists(In("backups")) && Directory.GetDirectories(In("backups"), ".restoring-*").Length > 0);
    }

    [Fact]
    public void Restoring_settings_leaves_plugin_versions_and_server_properties_alone()
    {
        var name = Make().Name;
        Write("plugins/Kits/config.yml", "kits: 2");
        Write("plugins/Kits/new.yml", "added later");
        Write("plugins/Kits.jar", "jar v2");
        Write("server.properties", "rcon.password=changed\n");
        Write("whitelist.json", "[1,2]");
        Write("main/region/r.0.0.mca", "kept");

        var text = Restore(name, worlds: false, settings: true);
        Assert.Equal("kits: 1", Read("plugins/Kits/config.yml"));
        Assert.Equal("added later", Read("plugins/Kits/new.yml"));
        Assert.Equal("jar v2", Read("plugins/Kits.jar"));
        Assert.Equal("rcon.password=changed\n", Read("server.properties"));
        Assert.Equal("[1]", Read("whitelist.json"));
        Assert.Equal("kept", Read("main/region/r.0.0.mca"));
        Assert.Contains("lp import simple-rcon-backup", text);
    }

    [Fact]
    public void Saved_spots_are_backed_up_with_the_settings_and_are_not_a_world()
    {
        Write("scenes/take-1.json", "old");
        var name = Make().Name;
        Write("scenes/take-1.json", "new");
        Restore(name, worlds: true, settings: false);
        Assert.Equal("new", Read("scenes/take-1.json"));
        Restore(name, worlds: false, settings: true);
        Assert.Equal("old", Read("scenes/take-1.json"));
    }

    [Fact]
    public void Says_when_the_restored_world_is_not_the_one_the_server_loads()
    {
        Directory.CreateDirectory(In("backups"));
        using (var zip = ZipFile.Open(In("backups/old.zip"), ZipArchiveMode.Create))
            using (var w = new StreamWriter(zip.CreateEntry("world/level.dat").Open())) w.Write("x");
        Assert.Contains("this server loads main", Restore("old.zip", worlds: true, settings: false));
        Assert.True(File.Exists(In("world/level.dat")));
    }

    [Theory]
    [InlineData("main/../../escaped.txt")]
    [InlineData("../escaped.txt")]
    [InlineData("main/../../../escaped.txt")]
    public void A_damaged_zip_cannot_write_outside_the_server(string entry)
    {
        Directory.CreateDirectory(In("backups"));
        using (var zip = ZipFile.Open(In("backups/evil.zip"), ZipArchiveMode.Create))
        {
            using (var w = new StreamWriter(zip.CreateEntry("main/level.dat").Open())) w.Write("x");
            using (var w = new StreamWriter(zip.CreateEntry(entry).Open())) w.Write("x");
        }
        Assert.ThrowsAny<UserError>(() => Restore("evil.zip", worlds: true, settings: true));
        Assert.False(File.Exists(Path.Combine(_server, "..", "escaped.txt")));
        Assert.False(File.Exists(In("escaped.txt")));
        Assert.Equal("world", Read("main/region/r.0.0.mca"));
    }

    [Fact]
    public void Two_backups_cannot_run_at_once_and_bad_names_are_refused()
    {
        using (Backups.Lock(_server))
            Assert.Contains("Another backup", Assert.Throws<UserError>(() => Backups.Lock(_server)).Message);
        foreach (var name in new[] { "../server.properties", "x.txt", "nope.zip" })
            Assert.Throws<UserError>(() => Backups.PathOf(Roots, name));
    }

    [Fact]
    public void Files_the_server_has_locked_are_left_out()
    {
        if (!OperatingSystem.IsWindows()) return; // Only Windows refuses to read a file another program has locked.
        using var db = new FileStream(In("plugins/Kits/config.yml"), FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        Assert.Equal(["plugins/Kits/config.yml"], Make().Skipped);
    }

    [Theory]
    [InlineData(1000)]
    [InlineData(70 << 20)] // Bigger than what is read into memory.
    public void Files_with_only_part_locked_are_left_out_too(int size)
    {
        // LuckPerms' database: it can be opened, but reading stops at the locked part.
        if (!OperatingSystem.IsWindows()) return;
        File.WriteAllBytes(In("plugins/LuckPerms/luckperms-h2-v2.mv.db"), new byte[size]);
        using var db = new FileStream(In("plugins/LuckPerms/luckperms-h2-v2.mv.db"), FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite);
        db.Lock(size / 2, size / 2);
        var made = Make();
        Assert.Equal(["plugins/LuckPerms/luckperms-h2-v2.mv.db"], made.Skipped);
        using var zip = ZipFile.OpenRead(Backups.PathOf(Roots, made.Name));
        Assert.Null(zip.GetEntry("plugins/LuckPerms/luckperms-h2-v2.mv.db"));
        Assert.Equal("world", new StreamReader(zip.GetEntry("main/region/r.0.0.mca")!.Open()).ReadToEnd());
        Assert.Empty(Directory.GetFiles(Backups.Folder(_server), ".copy-*"));
    }

    [Fact]
    public void Backups_can_go_to_another_folder_and_earlier_ones_still_count()
    {
        var first = Make().Name;
        var elsewhere = Directory.CreateTempSubdirectory("simple-rcon-elsewhere-").FullName;
        try
        {
            MadeBackup made;
            using (Backups.Lock(_server)) made = Backups.Make(_server, "main", "auto", null, new Job("backup"), elsewhere);
            Assert.True(File.Exists(Path.Combine(elsewhere, made.Name)));
            Assert.True(Directory.Exists(In("backups")), "the lock stays with the server, shared with the backup script");
            string[] both = [elsewhere, Backups.Folder(_server)];
            Assert.Equal(new[] { first, made.Name }.Order(), Backups.List(both).Select(b => b.Name).Order());
            Assert.Equal(made.Name, new SimpleRcon.Minecraft.ServerFolder(_server).Read(both).LastBackup!.Name);
            Write("main/region/r.0.0.mca", "changed");
            using (Backups.Lock(_server)) Backups.Restore(_server, "main", Backups.PathOf(both, made.Name), true, false, new Job("restore"));
            Assert.Equal("world", Read("main/region/r.0.0.mca"));
        }
        finally { Directory.Delete(elsewhere, recursive: true); }
    }

    [Fact]
    public void Big_files_are_copied_whole()
    {
        var big = new byte[70 << 20];
        new Random(1).NextBytes(big);
        File.WriteAllBytes(In("main/region/r.1.1.mca"), big);
        var made = Make();
        using var zip = ZipFile.OpenRead(Backups.PathOf(Roots, made.Name));
        using var read = new MemoryStream();
        zip.GetEntry("main/region/r.1.1.mca")!.Open().CopyTo(read);
        Assert.True(big.AsSpan().SequenceEqual(read.ToArray()));
        Assert.Empty(Directory.GetFiles(Backups.Folder(_server), ".copy-*"));
    }
}
