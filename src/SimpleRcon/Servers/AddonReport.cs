namespace SimpleRcon.Servers;

/// <summary>Something done to a plugin that only shows once the server has started again.</summary>
public sealed record AddonOutcome(string Name, string? OldVersion, string? NewVersion, bool Removed)
{
    public string What => Removed ? $"Removed {Join(Name, OldVersion)}"
        : OldVersion is null ? $"Installed {Join(Name, NewVersion)}"
        : OldVersion == NewVersion ? $"Replaced {Join(Name, NewVersion)}"
        : $"Updated {Name} from {OldVersion} to {NewVersion ?? "the new version"}";

    static string Join(string name, string? version) => version is null ? name : $"{name} {version}";

    /// <summary>Whether the server turned it on, going by its log. Null when the log can't tell.</summary>
    public bool? Started(IReadOnlyList<string> log, string kind)
    {
        if (Removed || kind != "plugins") return null; // Only plugin servers log each one by name.
        var enabling = $"Enabling {Name} v";
        var at = -1;
        for (var i = 0; i < log.Count; i++)
            if (log[i].Contains(enabling, StringComparison.OrdinalIgnoreCase)) at = i;
        if (at < 0) return false;
        // The server also says it is enabling one that then breaks, and switches it off again.
        return !log.Skip(at + 1).Any(l => l.Contains($"Error occurred while enabling {Name} ", StringComparison.OrdinalIgnoreCase)
            || l.Contains($"Disabling {Name} v", StringComparison.OrdinalIgnoreCase));
    }
}

public sealed record AddonReportItem(string Text, bool Ok);

/// <param name="Id">When the server was ready, so a page can tell a new report from one it already showed.</param>
public sealed record AddonReport(long Id, AddonReportItem[] Items)
{
    public static AddonReport From(IEnumerable<AddonOutcome> outcomes, IReadOnlyList<string> log, string kind) =>
        new(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), [.. outcomes.Select(o => o.Started(log, kind) == false
            ? new AddonReportItem($"{o.What}, but it did not start. The console shows why.", false)
            : new AddonReportItem(o.What, true))]);
}
