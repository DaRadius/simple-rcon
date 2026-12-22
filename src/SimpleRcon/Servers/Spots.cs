using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace SimpleRcon.Servers;

public sealed record Spot(string Name, string Dimension, double X, double Y, double Z, double Yaw, double Pitch, string? Gamemode)
{
    static string Number(double value) => value.ToString("0.###", CultureInfo.InvariantCulture);

    public string TeleportCommand =>
        $"execute in {Dimension} run tp {Name} {Number(X)} {Number(Y)} {Number(Z)} {Number(Yaw)} {Number(Pitch)}";
}

public sealed record SpotsView(string File, string Label, DateTime? SavedUtc, string[] Players);

/// <summary>
/// Where everyone stood, saved so a scene can be filmed again. Kept in the server's scenes folder, in
/// the same format as the PowerShell console, so spots saved with either one work in both.
/// </summary>
public sealed partial class Spots(string server)
{
    sealed record Saved(string Label, string SavedAt, Spot[] Players);

    static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    static readonly string[] Gamemodes = ["survival", "creative", "adventure", "spectator"];

    readonly string _folder = Path.Combine(server, "scenes");

    [GeneratedRegex(@"[^A-Za-z0-9 _-]")]
    private static partial Regex NotAllowed();

    [GeneratedRegex(@"^[a-z0-9_.-]+:[a-z0-9_./-]+\z")]
    private static partial Regex Dimension();

    [GeneratedRegex(@"entity data:\s*(.*)$", RegexOptions.Singleline)]
    private static partial Regex EntityData();

    [GeneratedRegex(@"-?\d+(?:\.\d+)?(?:[eE][-+]?\d+)?")]
    private static partial Regex Decimal();

    public SpotsView[] List()
    {
        if (!Directory.Exists(_folder)) return [];
        return [.. new DirectoryInfo(_folder).GetFiles("*.json")
            .Select(f => TryRead(f.FullName) is { } s
                ? new SpotsView(f.Name, s.Label, DateTime.TryParse(s.SavedAt, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal | DateTimeStyles.AdjustToUniversal, out var t) ? t : f.LastWriteTimeUtc, [.. s.Players.Select(p => p.Name).Order(StringComparer.OrdinalIgnoreCase)])
                : null)
            .OfType<SpotsView>().OrderByDescending(s => s.SavedUtc)];
    }

    static Saved? TryRead(string path)
    {
        try
        {
            using var json = JsonDocument.Parse(File.ReadAllText(path));
            var root = json.RootElement;
            var players = root.GetProperty("players").Deserialize<Spot[]>(Json) ?? [];
            return new(root.GetProperty("label").GetString() ?? "", root.GetProperty("saved").GetString() ?? "", players);
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException or KeyNotFoundException or InvalidOperationException) { return null; }
    }

    public string Save(string label, Spot[] players, bool replace)
    {
        label = label.Trim();
        if (label.Length is 0 or > 60) throw new UserError("Give the spots a name of up to 60 characters.");
        var name = Regex.Replace(NotAllowed().Replace(label, "").Trim(), @"\s+", "-");
        if (!SafePath.IsFileName(name + ".json")) name = "scene";
        var path = Path.Combine(_folder, name + ".json");
        if (File.Exists(path) && !replace) throw new UserError($"There are already spots called {TryRead(path)?.Label ?? name}.", "exists");
        Directory.CreateDirectory(_folder);
        File.WriteAllText(path, JsonSerializer.Serialize(new { label, saved = DateTime.Now.ToString("s", CultureInfo.InvariantCulture), players }, Json));
        return label;
    }

    /// <summary>Reads saved spots. The file may have been edited by hand, so anything that isn't a plain spot is refused.</summary>
    public (string Label, Spot[] Players) Load(string file)
    {
        var saved = TryRead(PathOf(file)) ?? throw new UserError("Those spots can't be read. The file may be damaged.");
        if (saved.Players.Any(p => !ServerInstance.IsPlayerName(p.Name) || p.Dimension is null || !Dimension().IsMatch(p.Dimension)
                || p.Gamemode is not null && !Gamemodes.Contains(p.Gamemode)))
            throw new UserError("Those spots can't be used, because the file has something unexpected in it.");
        return (saved.Label, saved.Players);
    }

    public void Delete(string file) => File.Delete(PathOf(file));

    string PathOf(string file)
    {
        var path = Path.Combine(_folder, file);
        if (!SafePath.IsFileName(file) || !file.EndsWith(".json", StringComparison.OrdinalIgnoreCase) || !File.Exists(path))
            throw new UserError("Those spots aren't there any more.");
        return path;
    }

    // ------------------------------------------------------------------ replies to "data get entity"

    /// <summary>"Steve has the following entity data: [12.5d, 64.0d, -3.25d]" gives the three numbers.</summary>
    public static double[] Numbers(string reply) =>
        EntityData().Match(reply) is { Success: true } m
            ? [.. Decimal().Matches(m.Groups[1].Value).Select(n => double.Parse(n.Value, CultureInfo.InvariantCulture))] : [];

    /// <summary>"Steve has the following entity data: "minecraft:overworld"" gives the text in quotes.</summary>
    public static string? Text(string reply) =>
        EntityData().Match(reply) is { Success: true } m ? m.Groups[1].Value.Trim().Trim('"') : null;

    /// <summary>Null if the server didn't say where the player is, for example because they just left.</summary>
    public static Spot? FromReplies(string name, string position, string rotation, string dimension, string gamemode)
    {
        if (Numbers(position) is not [var x, var y, var z] || Text(dimension) is not { } world || !Dimension().IsMatch(world)) return null;
        var (yaw, pitch) = Numbers(rotation) is [var a, var b] ? (a, b) : (0, 0);
        var mode = Numbers(gamemode) is [var g] && g is >= 0 and < 4 ? Gamemodes[(int)g] : null;
        return new(name, world, x, y, z, yaw, pitch, mode);
    }
}
