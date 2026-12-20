using SimpleRcon.Servers;

namespace SimpleRcon.Tests;

public class ScheduleTests
{
    static DateTime At(int day, int hour, int minute = 0, int second = 0) => new(2026, 12, day, hour, minute, second); // 20 Dec 2026 is a Sunday.
    static Schedule Make(string action = "command", string time = "04:00", int? every = null, int[]? days = null, int warn = 0) =>
        new Schedule { Id = "", Action = action, Command = "say hi", Time = time, EveryHours = every, Days = days ?? [], WarnMinutes = warn }.Checked();

    [Fact]
    public void Daily_at_a_set_time()
    {
        Assert.Equal(At(20, 4), Make().NextAfter(At(20, 3, 59)));
        Assert.Equal(At(21, 4), Make().NextAfter(At(20, 4)));
    }

    [Fact]
    public void Every_few_hours_from_the_first_time_until_midnight()
    {
        var s = Make(time: "01:30", every: 6);
        Assert.Equal(At(20, 7, 30), s.NextAfter(At(20, 1, 30)));
        Assert.Equal(At(20, 19, 30), s.NextAfter(At(20, 13, 31)));
        Assert.Equal(At(21, 1, 30), s.NextAfter(At(20, 19, 30)));
    }

    [Fact]
    public void Only_on_chosen_days()
    {
        var s = Make(days: [1, 5]); // Monday and Friday
        Assert.Equal(At(21, 4), s.NextAfter(At(20, 12)));
        Assert.Equal(At(25, 4), s.NextAfter(At(21, 4)));
    }

    [Fact]
    public void Runs_once_when_its_time_passes()
    {
        var s = Make();
        Assert.Equal(At(20, 4), s.Due(At(20, 3, 59, 59), At(20, 4)));
        Assert.Null(s.Due(At(20, 4), At(20, 4, 0, 1)));
        Assert.Null(s.Due(At(20, 3, 58), At(20, 3, 59)));
    }

    [Fact]
    public void A_restart_begins_early_to_warn_players()
    {
        var s = Make("restart", warn: 5);
        Assert.Equal(At(20, 4), s.Due(At(20, 3, 54, 59), At(20, 3, 55)));
        Assert.Null(s.Due(At(20, 3, 53), At(20, 3, 54)));
    }

    [Fact]
    public void After_sleep_only_a_recent_time_counts()
    {
        var hourly = Make(time: "00:00", every: 1);
        Assert.Equal(At(20, 3), hourly.Due(At(20, 0, 30), At(20, 3, 5)));
        Assert.Null(Make().Due(At(20, 3), At(20, 4, 30)));
        Assert.Null((Make() with { Enabled = false }).Due(At(20, 3, 59), At(20, 4)));
    }

    [Theory]
    [InlineData("command", null, "04:00", "Type the command")]
    [InlineData("command", "stop", "04:00", "restart schedule")]
    [InlineData("command", "a\nb", "04:00", "one command")]
    [InlineData("dance", "x", "04:00", "Choose what")]
    [InlineData("backup", null, "4:00", "time such as")]
    [InlineData("backup", null, "24:00", "time such as")]
    public void Explains_what_is_wrong(string action, string? command, string time, string message) =>
        Assert.Contains(message, Assert.Throws<UserError>(() => new Schedule { Id = "", Action = action, Command = command, Time = time }.Checked()).Message);

    [Fact]
    public void Tidies_what_a_page_sends()
    {
        var s = new Schedule { Id = "", Action = "backup", Command = "x", Days = [6, 0, 1, 2, 3, 4, 5], EveryHours = 24, WarnMinutes = 5 }.Checked();
        Assert.Equal((null, 0, null, 0), (s.Command, s.Days.Length, s.EveryHours, s.WarnMinutes));
        Assert.Equal("say hi", (new Schedule { Id = "", Action = "command", Command = " /say hi " }).Checked().Command);
    }
}
