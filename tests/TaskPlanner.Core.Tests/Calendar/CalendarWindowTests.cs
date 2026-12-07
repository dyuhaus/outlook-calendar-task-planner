using TaskPlanner.Core.Calendar;
using TaskPlanner.Core.Tests.Support;

namespace TaskPlanner.Core.Tests.Calendar;

[TestClass]
public class CalendarWindowTests
{
    [TestMethod]
    public void Next_7_days_runs_from_local_midnight_today_to_local_midnight_a_week_later()
    {
        var w = CalendarWindow.NextDays(Utc.At(2026, 11, 18, 15), Zones.NewYork, 7);
        Assert.AreEqual(Utc.At(2026, 11, 18, 5), w.Start);
        Assert.AreEqual(Utc.At(2026, 11, 25, 5), w.End);
        Assert.AreEqual(DateTimeKind.Utc, w.Start.Kind);
        Assert.AreEqual(DateTimeKind.Utc, w.End.Kind);
    }

    [TestMethod]
    public void Late_evening_local_time_still_counts_as_today()
    {
        // 22:30 on Nov 18 in New York is already Nov 19 in UTC.
        var w = CalendarWindow.NextDays(Utc.At(2026, 11, 19, 3, 30), Zones.NewYork, 7);
        Assert.AreEqual(Utc.At(2026, 11, 18, 5), w.Start);
    }

    [TestMethod]
    public void Window_across_the_end_of_daylight_saving_is_one_hour_longer()
    {
        // DST ends Sunday Nov 1, 2026 in New York.
        var w = CalendarWindow.NextDays(Utc.At(2026, 10, 30, 14), Zones.NewYork, 7);
        Assert.AreEqual(Utc.At(2026, 10, 30, 4), w.Start);
        Assert.AreEqual(Utc.At(2026, 11, 6, 5), w.End);
        Assert.AreEqual(TimeSpan.FromHours(7 * 24 + 1), w.End - w.Start);
    }

    [TestMethod]
    public void Window_across_the_start_of_daylight_saving_is_one_hour_shorter()
    {
        // DST starts Sunday Mar 8, 2026 in New York.
        var w = CalendarWindow.NextDays(Utc.At(2026, 3, 6, 15), Zones.NewYork, 7);
        Assert.AreEqual(Utc.At(2026, 3, 6, 5), w.Start);
        Assert.AreEqual(Utc.At(2026, 3, 13, 4), w.End);
    }

    [TestMethod]
    public void Midnight_skipped_by_a_dst_jump_moves_to_the_first_valid_instant()
    {
        // A made-up zone at UTC-4 that springs forward at 00:00 on the first Sunday of September (like some real zones do).
        var start = TimeZoneInfo.TransitionTime.CreateFloatingDateRule(new DateTime(1, 1, 1, 0, 0, 0), 9, 1, DayOfWeek.Sunday);
        var end = TimeZoneInfo.TransitionTime.CreateFloatingDateRule(new DateTime(1, 1, 1, 0, 0, 0), 4, 1, DayOfWeek.Sunday);
        var rule = TimeZoneInfo.AdjustmentRule.CreateAdjustmentRule(new DateTime(2000, 1, 1), new DateTime(2099, 12, 31), TimeSpan.FromHours(1), start, end);
        var zone = TimeZoneInfo.CreateCustomTimeZone("Test/MidnightDst", TimeSpan.FromHours(-4), "Test", "Test", "Test DST", new[] { rule });

        var utc = CalendarWindow.LocalMidnightToUtc(new DateTime(2026, 9, 6), zone);
        Assert.AreEqual(Utc.At(2026, 9, 6, 4), utc);
    }

    [TestMethod]
    public void Days_must_be_positive_and_now_must_be_utc()
    {
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => CalendarWindow.NextDays(Utc.At(2026, 11, 18), Zones.NewYork, 0));
        Assert.ThrowsExactly<ArgumentException>(() => CalendarWindow.NextDays(new DateTime(2026, 11, 18, 0, 0, 0, DateTimeKind.Local), Zones.NewYork, 7));
    }
}
