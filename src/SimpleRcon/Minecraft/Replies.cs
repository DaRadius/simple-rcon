using System.Globalization;
using System.Text.RegularExpressions;

namespace SimpleRcon.Minecraft;

public sealed record PlayerList(int Online, int Max, string[] Names);

/// <summary>Reads the numbers out of command replies.</summary>
public static partial class Replies
{
    [GeneratedRegex(@"There are (\d+) (?:of a max(?: of)?|out of maximum) (\d+) players online[.:]?(.*)", RegexOptions.Singleline)]
    private static partial Regex ListReply();

    [GeneratedRegex(@"\d+(?:\.\d+)?")]
    private static partial Regex Number();

    public static PlayerList? ParseList(string reply)
    {
        var m = ListReply().Match(reply);
        if (!m.Success) return null;
        // "list uuids" puts each player's account number after their name.
        var names = Uuid().Replace(m.Groups[3].Value, "").Split([',', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return new(int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value), names);
    }

    [GeneratedRegex(@"\s*\([0-9a-fA-F]{8}-[0-9a-fA-F-]{27}\)")]
    private static partial Regex Uuid();

    [GeneratedRegex(@" has \d+ tags: (.+)$", RegexOptions.Singleline)]
    private static partial Regex TagsReply();

    /// <summary>"Steve has 2 tags: cast, frozen" gives the two tags, and "Steve has no tags" gives none.</summary>
    public static string[] ParseTags(string reply) =>
        TagsReply().Match(reply) is { Success: true } m
            ? m.Groups[1].Value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) : [];

    /// <summary>"TPS from last 1m, 5m, 15m: 20.0, 20.0, 20.0" gives the three values, newest first.</summary>
    public static double[]? ParseTps(string reply)
    {
        var line = reply.Split('\n').FirstOrDefault(l => l.Contains("TPS from last"));
        if (line is null) return null;
        var values = Number().Matches(line[(line.IndexOf(':') + 1)..])
            .Select(m => Math.Min(20, double.Parse(m.Value, CultureInfo.InvariantCulture))).ToArray();
        return values.Length >= 3 ? values[..3] : null;
    }
}
