using TaskPlanner.Core.Calendar;
using TaskPlanner.Core.Planning;
using TaskPlanner.Core.Tests.Support;
using TaskPlanner.Core.Views;
using static TaskPlanner.Core.Tests.Planning.SchedulerTests;

namespace TaskPlanner.Core.Tests.Views;

/// <summary>The Week screen (mockup "Week"): one column per workday, lanes for overlaps, all-day strip, hours to show.</summary>
[TestClass]
public class WeekViewTests
{
    private static readonly TimeZoneInfo Ny = Zones.NewYork;
    private static readonly DateTime Monday = new(2026, 11, 16);
    private static readonly DateTime Now = L(11, 18, 10, 52);
    private static readonly UtcRange Window = CalendarWindow.NextDays(Now, Ny, 14);

    private static WeekModel Build(IEnumerable<CalendarEvent>? meetings = null, IEnumerable<PlannedBlock>? blocks = null) =>
        WeekView.Build(Monday, Now, Ny, new PlanningRules(), (meetings ?? Array.Empty<CalendarEvent>()).ToList(), (blocks ?? Array.Empty<PlannedBlock>()).ToList(), Window);

    [TestMethod]
    public void Weeks_start_on_monday()
    {
        Assert.AreEqual(Monday, WeekView.StartOfWeek(new DateTime(2026, 11, 18)));
        Assert.AreEqual(Monday, WeekView.StartOfWeek(new DateTime(2026, 11, 16)));
        Assert.AreEqual(Monday, WeekView.StartOfWeek(new DateTime(2026, 11, 22)), "Sunday belongs to the week that started on Monday");
    }

    [TestMethod]
    public void A_plain_week_shows_the_workdays_and_working_hours()
    {
        var week = Build();
        CollectionAssert.AreEqual(new[] { 16, 17, 18, 19, 20 }, week.Days.Select(d => d.Date.Day).ToArray());
        Assert.IsTrue(week.Days[0].IsPast && week.Days[1].IsPast);
        Assert.IsFalse(week.Days[0].IsRead, "days before the read window were not read, so they cannot claim to be empty");
        Assert.IsTrue(week.Days[2].IsToday && week.Days[2].IsRead && !week.Days[2].IsPast);
        Assert.AreEqual(8, week.FirstHour);
        Assert.AreEqual(17, week.LastHour);
        Assert.AreEqual(new DateTime(2026, 11, 18, 10, 52, 0), week.NowLocal);
    }

    [TestMethod]
    public void Weekend_days_and_early_or_late_items_widen_the_grid()
    {
        var week = Build(new[]
        {
            Meet("sat", L(11, 21, 10), L(11, 21, 11)),
            Meet("early", L(11, 19, 7, 15), L(11, 19, 7, 45)),
            Meet("late", L(11, 19, 17, 30), L(11, 19, 18, 30)),
        });
        CollectionAssert.AreEqual(new[] { 16, 17, 18, 19, 20, 21 }, week.Days.Select(d => d.Date.Day).ToArray());
        Assert.IsFalse(week.Days[5].IsWorkday);
        Assert.AreEqual(7, week.FirstHour);
        Assert.AreEqual(19, week.LastHour);
    }

    [TestMethod]
    public void Overlapping_items_share_the_column_and_blocks_are_numbered_across_the_task()
    {
        var week = Build(
            new[] { Meet("free", L(11, 19, 9), L(11, 19, 10), FreeBusyStatus.Free) },
            new[]
            {
                B("b1", "t", L(11, 18, 11, 5), L(11, 18, 12)),
                B("b2", "t", L(11, 19, 9, 30), L(11, 19, 10, 30)),
                B("b3", "t", L(11, 24, 9), L(11, 24, 10)),
            });
        var thu = week.Days.Single(d => d.Date.Day == 19);
        Assert.AreEqual(2, thu.Items.Count);
        Assert.IsTrue(thu.Items.All(i => i.Lanes == 2));
        CollectionAssert.AreEquivalent(new[] { 0, 1 }, thu.Items.Select(i => i.Lane).ToArray());
        var block = thu.Items.Single(i => i.Kind == WeekItemKind.Block);
        Assert.AreEqual(2, block.BlockNumber);
        Assert.AreEqual(3, block.BlockCount, "the count includes the task's blocks in later weeks");
        Assert.AreEqual(1, week.Days.Single(d => d.Date.Day == 18).Items.Single().Lanes);
    }

    [TestMethod]
    public void All_day_events_go_to_the_strip_of_every_day_they_cover()
    {
        var week = Build(new[]
        {
            Meet("oof", Utc.At(2026, 11, 19), Utc.At(2026, 11, 21), FreeBusyStatus.OutOfOffice, allDay: true),
        });
        Assert.AreEqual(0, week.Days.Single(d => d.Date.Day == 18).AllDay.Count);
        Assert.AreEqual("oof", week.Days.Single(d => d.Date.Day == 19).AllDay.Single().EventId);
        Assert.AreEqual("oof", week.Days.Single(d => d.Date.Day == 20).AllDay.Single().EventId);
        Assert.IsTrue(week.Days.All(d => d.Items.Count == 0), "all-day events are not drawn in the hour grid");
    }

    [TestMethod]
    public void Past_items_are_marked_past()
    {
        var week = Build(new[] { Meet("m", L(11, 18, 8), L(11, 18, 8, 30)), Meet("n", L(11, 18, 13), L(11, 18, 14)) });
        var wed = week.Days.Single(d => d.IsToday);
        Assert.IsTrue(wed.Items.Single(i => i.EventId == "m").IsPast);
        Assert.IsFalse(wed.Items.Single(i => i.EventId == "n").IsPast);
    }
}
