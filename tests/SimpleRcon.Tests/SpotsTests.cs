using SimpleRcon.Servers;

namespace SimpleRcon.Tests;

public sealed class SpotsTests : IDisposable
{
    readonly string _server = Directory.CreateTempSubdirectory("simple-rcon-test-").FullName;
    readonly Spots _spots;

    public SpotsTests() => _spots = new(_server);
    public void Dispose() => Directory.Delete(_server, recursive: true);

    void Write(string file, string text)
    {
        Directory.CreateDirectory(Path.Combine(_server, "scenes"));
        File.WriteAllText(Path.Combine(_server, "scenes", file), text);
    }

    static readonly Spot Steve = new("Steve", "minecraft:overworld", 12.5, 64, -3.25, 90, -10.5, "creative");

    [Fact]
    public void Reads_where_a_player_is()
    {
        var spot = Spots.FromReplies("St3v3", "St3v3 has the following entity data: [12.5d, 64.0d, -3.2512345678d]", "St3v3 has the following entity data: [-90.0f, 1.0E-4f]",
            "St3v3 has the following entity data: \"minecraft:the_nether\"", "St3v3 has the following entity data: 1");
        Assert.Equal("execute in minecraft:the_nether run tp St3v3 12.5 64 -3.251 -90 0", spot!.TeleportCommand);
        Assert.Equal("creative", spot.Gamemode);
        Assert.Null(Spots.FromReplies("Steve", "No entity was found", "", "", ""));
    }

    [Fact]
    public void Saves_lists_loads_and_deletes()
    {
        Assert.Empty(_spots.List());
        _spots.Save(" Scene 3: take 1 ", [Steve], replace: false);
        var listed = Assert.Single(_spots.List());
        Assert.Equal(("Scene-3-take-1.json", "Scene 3: take 1"), (listed.File, listed.Label));
        Assert.True(Math.Abs((DateTime.UtcNow - listed.SavedUtc!.Value).TotalSeconds) < 5);
        Assert.Equal(Steve, Assert.Single(_spots.Load(listed.File).Players));

        Assert.Equal("exists", Assert.Throws<UserError>(() => _spots.Save("scene 3 take 1".Replace("s", "S"), [Steve], false)).Code);
        _spots.Save("Scene 3 take 1", [Steve with { X = 1 }], replace: true);
        Assert.Equal(1, _spots.Load(listed.File).Players[0].X);
        _spots.Delete(listed.File);
        Assert.Empty(_spots.List());
    }

    [Fact]
    public void Reads_spots_saved_by_the_powershell_console()
    {
        Write("scene-1204.json", "{\r\n    \"label\":  \"scene-1204\",\r\n    \"saved\":  \"2026-12-13T12:04:00\",\r\n    \"players\":  [\r\n {\"name\":\"Steve\",\"dimension\":\"minecraft:build\",\"x\":1.5,\"y\":64,\"z\":-3,\"yaw\":0,\"pitch\":0,\"gamemode\":null}\r\n ]\r\n}");
        Assert.Equal(["Steve"], Assert.Single(_spots.List()).Players);
        Assert.Equal("execute in minecraft:build run tp Steve 1.5 64 -3 0 0", _spots.Load("scene-1204.json").Players[0].TeleportCommand);
    }

    [Theory]
    [InlineData("@a", "minecraft:overworld", "survival")]
    [InlineData("Steve", "minecraft:overworld run op Steve", "survival")]
    [InlineData("Steve", "minecraft:overworld", "survival @a")]
    public void Refuses_files_that_would_run_something_else(string name, string dimension, string mode)
    {
        Write("a.json", $"{{\"label\":\"a\",\"saved\":\"\",\"players\":[{{\"name\":\"{name}\",\"dimension\":\"{dimension}\",\"x\":0,\"y\":0,\"z\":0,\"yaw\":0,\"pitch\":0,\"gamemode\":\"{mode}\"}}]}}");
        Assert.Contains("unexpected", Assert.Throws<UserError>(() => _spots.Load("a.json")).Message);
    }

    [Fact]
    public void Damaged_files_and_other_paths_are_refused()
    {
        Write("bad.json", "{ nope");
        Assert.Empty(_spots.List());
        Assert.Throws<UserError>(() => _spots.Load("bad.json"));
        foreach (var file in new[] { "../server.properties", "missing.json", "x.txt" }) Assert.Throws<UserError>(() => _spots.Delete(file));
    }

    [Theory]
    [InlineData("Th3_Goblino", true)]
    [InlineData(".BedrockName", true)]
    [InlineData("@a", false)]
    [InlineData("two words", false)]
    [InlineData("Steve\n", false)]
    [InlineData("SeventeenLetters1", false)]
    [InlineData("", false)]
    public void Knows_a_player_name(string name, bool ok) => Assert.Equal(ok, ServerInstance.IsPlayerName(name));
}
