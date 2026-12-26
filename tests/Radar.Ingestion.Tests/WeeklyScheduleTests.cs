using Radar.Worker;

namespace Radar.Ingestion.Tests;

public class WeeklyScheduleTests
{
    private static readonly WeeklySchedule Schedule = new() { Day = DayOfWeek.Monday, Time = new TimeOnly(4, 0), TimeZone = "Europe/Lisbon" };

    [Fact]
    public void Runs_next_Monday_at_four_Lisbon_time_in_winter()
    {
        var sunday = new DateTimeOffset(2026, 12, 27, 12, 0, 0, TimeSpan.Zero);

        Assert.Equal(new DateTimeOffset(2026, 12, 28, 4, 0, 0, TimeSpan.Zero), Schedule.NextAfter(sunday));
    }

    [Fact]
    public void Uses_summer_time_when_it_applies()
    {
        var sunday = new DateTimeOffset(2027, 6, 6, 12, 0, 0, TimeSpan.Zero);

        Assert.Equal(new DateTimeOffset(2027, 6, 7, 4, 0, 0, TimeSpan.FromHours(1)), Schedule.NextAfter(sunday));
    }

    [Fact]
    public void After_this_week_s_run_the_next_one_is_a_week_later()
    {
        var mondayMorning = new DateTimeOffset(2026, 12, 28, 4, 0, 0, TimeSpan.Zero);

        Assert.Equal(new DateTimeOffset(2027, 1, 4, 4, 0, 0, TimeSpan.Zero), Schedule.NextAfter(mondayMorning));
    }

    [Fact]
    public void A_time_skipped_by_the_clock_change_runs_just_after_it()
    {
        // Lisbon moves from 01:00 to 02:00 on the last Sunday of March.
        var schedule = new WeeklySchedule { Day = DayOfWeek.Sunday, Time = new TimeOnly(1, 30), TimeZone = "Europe/Lisbon" };
        var saturday = new DateTimeOffset(2027, 3, 27, 12, 0, 0, TimeSpan.Zero);

        Assert.Equal(new DateTimeOffset(2027, 3, 28, 2, 0, 0, TimeSpan.FromHours(1)), schedule.NextAfter(saturday));
    }
}
