using System.Globalization;
using System.Text.RegularExpressions;

namespace SimpleRcon.Servers;

/// <summary>Something the panel does at set times, in this PC's own time zone.</summary>
public sealed partial record Schedule
{
    public required string Id { get; init; }

    /// <summary>restart, backup or command.</summary>
    public required string Action { get; init; }
    public string? Command { get; init; }

    /// <summary>"HH:mm": the time of the day's first run.</summary>
    public string Time { get; init; } = "04:00";

    /// <summary>Runs again every this many hours after <see cref="Time"/>, until midnight. Null means once a day.</summary>
    public int? EveryHours { get; init; }

    /// <summary>0 is Sunday. Empty means every day.</summary>
    public int[] Days { get; init; } = [];

    /// <summary>For restarts: how long before it players are warned in chat.</summary>
    public int WarnMinutes { get; init; }

    public bool Enabled { get; init; } = true;
    public DateTime? LastRunUtc { get; init; }
    public string? LastResult { get; init; }
    public bool LastOk { get; init; }

    static readonly TimeSpan Late = TimeSpan.FromMinutes(10);

    /// <summary>A restart begins early, so players can be warned before the time it is set for.</summary>
    public TimeSpan Lead => Action == "restart" ? TimeSpan.FromMinutes(WarnMinutes) : TimeSpan.Zero;

    TimeSpan StartOfDay => TimeSpan.ParseExact(Time, @"hh\:mm", CultureInfo.InvariantCulture);

    /// <summary>The first set time after <paramref name="local"/>.</summary>
    public DateTime? NextAfter(DateTime local)
    {
        for (var d = 0; d <= 8; d++)
        {
            var day = local.Date.AddDays(d);
            if (Days.Length > 0 && !Days.Contains((int)day.DayOfWeek)) continue;
            for (var at = day + StartOfDay; at < day.AddDays(1); at = at.AddHours(EveryHours ?? 24))
                if (at > local) return at;
        }
        return null;
    }

    /// <summary>
    /// The set time to act on now, given when the panel last looked. Only the newest one counts, and one
    /// more than ten minutes late is skipped, so a PC waking from sleep doesn't restart for a missed night.
    /// </summary>
    public DateTime? Due(DateTime lastCheck, DateTime now)
    {
        if (!Enabled) return null;
        DateTime? due = null;
        for (var at = NextAfter(lastCheck + Lead); at is { } a && a <= now + Lead; at = NextAfter(a)) due = a;
        return due is { } d && now + Lead - d <= Late ? due : null;
    }

    [GeneratedRegex(@"^([01]\d|2[0-3]):[0-5]\d$")]
    private static partial Regex ClockTime();

    /// <summary>Checks a schedule sent from a page, and tidies it.</summary>
    public Schedule Checked()
    {
        if (Action is not ("restart" or "backup" or "command")) throw new UserError("Choose what the schedule does.");
        var command = Command?.Trim().TrimStart('/').Trim();
        if (Action == "command")
        {
            if (string.IsNullOrEmpty(command)) throw new UserError("Type the command to run.");
            if (command.Contains('\n') || command.Contains('\r')) throw new UserError("A schedule runs one command. Make one schedule for each command.");
            if (command.Length > 1400) throw new UserError("That command is too long.");
            if (command.Equals("stop", StringComparison.OrdinalIgnoreCase)) throw new UserError("To stop the server at a set time, use a restart schedule, or Stop.");
        }
        if (!ClockTime().IsMatch(Time ?? "")) throw new UserError("Enter a time such as 04:00.");
        if (EveryHours is < 1 or > 24) throw new UserError("Choose every 1 to 24 hours.");
        if (Days.Any(d => d is < 0 or > 6)) throw new UserError("Choose days from Sunday to Saturday.");
        if (WarnMinutes is < 0 or > 30) throw new UserError("Warn players up to 30 minutes before.");
        return this with
        {
            Command = Action == "command" ? command : null,
            EveryHours = EveryHours == 24 ? null : EveryHours,
            Days = Days.Length == 7 ? [] : [.. Days.Distinct().Order()],
            WarnMinutes = Action == "restart" ? WarnMinutes : 0,
        };
    }
}
