namespace Radar.Worker;

/// <summary>When the weekly run happens. IMPIC replaces the files at the weekend.</summary>
public sealed class WeeklySchedule
{
    public DayOfWeek Day { get; set; } = DayOfWeek.Monday;

    public TimeOnly Time { get; set; } = new(4, 0);

    public string TimeZone { get; set; } = "Europe/Lisbon";

    public bool RunOnStartup { get; set; }

    /// <summary>The next occurrence strictly after <paramref name="now"/>, in the schedule's time zone.</summary>
    public DateTimeOffset NextAfter(DateTimeOffset now)
    {
        var zone = TimeZoneInfo.FindSystemTimeZoneById(TimeZone);
        var local = TimeZoneInfo.ConvertTime(now, zone);
        var daysAhead = ((int)Day - (int)local.DayOfWeek + 7) % 7;

        for (var week = 0; week < 2; week++)
        {
            var date = DateOnly.FromDateTime(local.DateTime).AddDays(daysAhead + 7 * week);
            var wall = date.ToDateTime(Time);
            while (zone.IsInvalidTime(wall))
            {
                wall = wall.AddMinutes(30); // a time skipped by a clock change runs just after it
            }

            var candidate = new DateTimeOffset(wall, zone.GetUtcOffset(wall));
            if (candidate > now)
            {
                return candidate;
            }
        }

        throw new InvalidOperationException("No next run found.");
    }
}
