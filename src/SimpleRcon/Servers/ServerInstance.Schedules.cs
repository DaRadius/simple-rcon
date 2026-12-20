namespace SimpleRcon.Servers;

public sealed record ScheduleView(Schedule Schedule, DateTime? NextUtc, bool Running);

public sealed partial class ServerInstance
{
    static readonly TimeSpan[] Warnings = [.. new[] { 30, 15, 10, 5, 1 }.Select(m => TimeSpan.FromMinutes(m)), TimeSpan.FromSeconds(10)];

    readonly object _scheduleLock = new();
    readonly Dictionary<string, DateTime> _checked = [];
    readonly HashSet<string> _runningSchedules = [];

    public ScheduleView[] Schedules()
    {
        lock (_scheduleLock)
            return [.. _config.Schedules.Select(s => new ScheduleView(s,
                s.Enabled ? (s.NextAfter(DateTime.Now) is { } next ? next.ToUniversalTime() : null) : null,
                _runningSchedules.Contains(s.Id)))];
    }

    public Schedule SaveSchedule(Schedule schedule)
    {
        schedule = schedule.Checked();
        lock (_scheduleLock)
        {
            var list = _config.Schedules.ToList();
            var at = list.FindIndex(s => s.Id == schedule.Id);
            if (at < 0)
            {
                if (list.Count >= 50) throw new UserError("A server can have up to 50 schedules.");
                schedule = schedule with { Id = Guid.NewGuid().ToString("N")[..8], LastRunUtc = null, LastResult = null, LastOk = false };
                list.Add(schedule);
            }
            else list[at] = schedule = schedule with { LastRunUtc = list[at].LastRunUtc, LastResult = list[at].LastResult, LastOk = list[at].LastOk };
            _checked.Remove(schedule.Id); // Counts from now, so a time that just passed doesn't run at once.
            Update(_config with { Schedules = [.. list] });
            return schedule;
        }
    }

    public void DeleteSchedule(string id)
    {
        lock (_scheduleLock)
        {
            if (_config.Schedules.All(s => s.Id != id)) throw new UserError("That schedule isn't there any more.");
            Update(_config with { Schedules = [.. _config.Schedules.Where(s => s.Id != id)] });
        }
    }

    /// <summary>Runs a schedule now, as if its time had come. Restart warnings still come first.</summary>
    public void RunScheduleNow(string id)
    {
        Schedule schedule;
        lock (_scheduleLock)
        {
            schedule = _config.Schedules.FirstOrDefault(s => s.Id == id) ?? throw new UserError("That schedule isn't there any more.");
            if (!_runningSchedules.Add(id)) throw new UserError("That schedule is already running.");
        }
        _ = RunScheduleAsync(schedule, DateTime.Now + schedule.Lead, now: true);
    }

    /// <summary>Called about once a second.</summary>
    void CheckSchedules()
    {
        var now = DateTime.Now;
        lock (_scheduleLock)
            foreach (var schedule in _config.Schedules)
            {
                var last = _checked.GetValueOrDefault(schedule.Id, now);
                _checked[schedule.Id] = now;
                if (schedule.Due(last, now) is not { } at || !_runningSchedules.Add(schedule.Id)) continue;
                _ = RunScheduleAsync(schedule, at, now: false);
            }
    }

    async Task RunScheduleAsync(Schedule schedule, DateTime at, bool now)
    {
        string text;
        var ok = true;
        try
        {
            text = schedule.Action switch
            {
                "restart" => await ScheduledRestartAsync(at),
                "backup" => await ScheduledBackupAsync(now),
                _ => await ScheduledCommandAsync(schedule.Command!),
            };
        }
        catch (UserError e) { (text, ok) = (e.Message, false); }
        catch (Exception e)
        {
            _log.LogError(e, "A schedule on {Server} failed", _config.Name);
            (text, ok) = ($"Something went wrong: {e.Message}", false);
        }
        Log.Add(ok ? "command" : "warn", "Schedule: " + text);
        lock (_scheduleLock)
        {
            _runningSchedules.Remove(schedule.Id);
            if (_removed) return;
            var list = _config.Schedules.ToList();
            var i = list.FindIndex(s => s.Id == schedule.Id);
            if (i < 0) return;
            list[i] = list[i] with { LastRunUtc = DateTime.UtcNow, LastResult = text, LastOk = ok };
            Update(_config with { Schedules = [.. list] });
        }
    }

    async Task<string> ScheduledRestartAsync(DateTime at)
    {
        if (!IsAlive()) return "Skipped the restart, because the server was offline.";
        foreach (var before in Warnings)
        {
            var when = at - before;
            if (when < DateTime.Now - TimeSpan.FromSeconds(2)) continue;
            await WaitUntil(when);
            if (State != ServerState.Running || (_players?.Online ?? 0) == 0) continue;
            var left = before.TotalMinutes >= 1
                ? $"{before.TotalMinutes:0} {(before.TotalMinutes == 1 ? "minute" : "minutes")}"
                : $"{before.TotalSeconds:0} seconds";
            try { await CommandAsync($"say The server restarts in {left}."); }
            catch (UserError) { } // A warning that doesn't arrive is no reason to skip the restart.
        }
        await WaitUntil(at);
        if (!IsAlive()) return "Skipped the restart, because the server was offline.";
        await RestartAsync();
        return "Restarted the server.";
    }

    static async Task WaitUntil(DateTime local)
    {
        var wait = local - DateTime.Now;
        if (wait > TimeSpan.Zero) await Task.Delay(wait);
    }

    async Task<string> ScheduledBackupAsync(bool now)
    {
        if (!IsAlive()) return "Skipped the backup, because the server was offline. Nothing changes while it is.";
        if (!now && !_playersSeen) return "Skipped the backup, because nobody has played since the last one.";
        var online = _players?.Online ?? 0;
        var result = await RunJobAsync("backup", job => BackupCoreAsync(job, "auto", null));
        if (!result.Ok) throw new UserError(result.Text);
        _playersSeen = online > 0;
        return result.Text;
    }

    async Task<string> ScheduledCommandAsync(string command)
    {
        if (!IsAlive()) return $"Skipped {command}, because the server was offline.";
        var reply = (await CommandAsync(command)).Split('\n')[0].Trim();
        if (reply.Length > 120) reply = reply[..120] + "…";
        return reply.Length > 0 ? $"Ran {command}: {reply}" : $"Ran {command}.";
    }
}
