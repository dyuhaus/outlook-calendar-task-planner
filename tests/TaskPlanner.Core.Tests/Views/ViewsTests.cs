using System.Globalization;
using TaskPlanner.Core.Calendar;
using TaskPlanner.Core.Planning;
using TaskPlanner.Core.Tests.Support;
using TaskPlanner.Core.Views;
using static TaskPlanner.Core.Tests.Planning.SchedulerTests;

namespace TaskPlanner.Core.Tests.Views;

[TestClass]
public class ViewsTests
{
    private static readonly CultureInfo EnUs = CultureInfo.GetCultureInfo("en-US");
    private static readonly TimeZoneInfo Ny = Zones.NewYork;

    [TestMethod]
    [DataRow(275, "4 h 35 m")]
    [DataRow(45, "45 m")]
    [DataRow(120, "2 h")]
    [DataRow(0, "0 m")]
    public void Durations(int minutes, string text) => Assert.AreEqual(text, DurationText.Format(minutes));

    [TestMethod]
    public void Deadline_texts()
    {
        var now = L(11, 18, 10);
        var rules = new PlanningRules();
        Assert.AreEqual("None", DeadlineText.Describe(T("a", 60), now, Ny, rules, EnUs));
        Assert.AreEqual("Today, end of day", DeadlineText.Describe(T("a", 60, kind: DeadlineKind.EndOfDay, deadlineLocal: new DateTime(2026, 11, 18)), now, Ny, rules, EnUs));
        Assert.AreEqual("Fri, Nov 20", DeadlineText.Describe(T("a", 60, kind: DeadlineKind.EndOfDay, deadlineLocal: new DateTime(2026, 11, 20)), now, Ny, rules, EnUs));
        Assert.AreEqual("Fri, Nov 20, 3:30 PM", DeadlineText.Describe(T("a", 60, kind: DeadlineKind.At, deadlineLocal: new DateTime(2026, 11, 20, 15, 30, 0)), now, Ny, rules, EnUs));
        Assert.AreEqual("Overdue · Tue, Nov 17", DeadlineText.Describe(T("a", 60, kind: DeadlineKind.EndOfDay, deadlineLocal: new DateTime(2026, 11, 17)), now, Ny, rules, EnUs));
    }

    [TestMethod]
    public void Overlapping_items_split_their_cluster_and_others_take_the_full_width()
    {
        var slots = TimelineLayout.Assign(new[]
        {
            (L(11, 18, 9), L(11, 18, 10)),
            (L(11, 18, 9, 30), L(11, 18, 10, 30)),
            (L(11, 18, 9, 45), L(11, 18, 10)),
            (L(11, 18, 11), L(11, 18, 12)),
        });
        Assert.AreEqual(3, slots[0].Lanes);
        Assert.AreEqual(3, slots[1].Lanes);
        Assert.AreEqual(3, slots[2].Lanes);
        CollectionAssert.AreEquivalent(new[] { 0, 1, 2 }, slots.Take(3).Select(s => s.Lane).ToArray());
        Assert.AreEqual(0, slots[3].Lane);
        Assert.AreEqual(1, slots[3].Lanes);
    }

    [TestMethod]
    public void Today_lists_meetings_blocks_and_free_time_in_order()
    {
        var now = L(11, 18, 10, 52);
        var meetings = new List<CalendarEvent>
        {
            Meet("m1", L(11, 18, 8), L(11, 18, 8, 30)),
            Meet("m2", L(11, 18, 13), L(11, 18, 14)),
            Meet("other-day", L(11, 19, 9), L(11, 19, 10)),
        };
        var blocks = new List<PlannedBlock>
        {
            B("b1", "t", L(11, 18, 11, 5), L(11, 18, 12)),
            B("b2", "t", L(11, 18, 14, 5), L(11, 18, 15, 35)),
            B("b3", "t", L(11, 19, 8), L(11, 19, 9)),
        };
        var rows = TodayView.Rows(now, Ny, new PlanningRules(), meetings, blocks);

        var kinds = rows.Select(r => r.Kind + "@" + r.StartLocal.ToString("HH:mm")).ToArray();
        CollectionAssert.AreEqual(new[]
        {
            "Meeting@08:00", "Free@08:30", "Block@11:05", "Free@12:00", "Meeting@13:00", "Free@14:00", "Block@14:05", "Free@15:35",
        }, kinds);
        var first = rows.Single(r => r.BlockId == "b1");
        Assert.AreEqual(1, first.BlockNumber);
        Assert.AreEqual(3, first.BlockCount);
        Assert.IsTrue(first.IsProtected, "starts in 13 minutes");
        Assert.IsFalse(rows.Single(r => r.BlockId == "b2").IsProtected);
        Assert.IsTrue(rows[0].IsPast);
        Assert.AreEqual(155, rows[1].Minutes);
        Assert.AreEqual(85, rows.Last().Minutes);
    }

    [TestMethod]
    public void Today_can_show_another_day()
    {
        var now = L(11, 18, 10, 52);
        var meetings = new List<CalendarEvent> { Meet("m1", L(11, 18, 8), L(11, 18, 8, 30)), Meet("next", L(11, 19, 9), L(11, 19, 10)) };
        var blocks = new List<PlannedBlock> { B("b1", "t", L(11, 18, 11, 5), L(11, 18, 12)), B("b3", "t", L(11, 19, 8), L(11, 19, 9)) };
        var rows = TodayView.Rows(now, Ny, new PlanningRules(), meetings, blocks, new DateTime(2026, 11, 19));
        CollectionAssert.AreEqual(new[] { "Block@08:00", "Meeting@09:00", "Free@10:00" }, rows.Select(r => r.Kind + "@" + r.StartLocal.ToString("HH:mm")).ToArray());
        Assert.IsFalse(rows.Any(r => r.IsPast), "tomorrow has not happened yet");
        Assert.IsFalse(TodayView.Summary(now, Ny, new PlanningRules(), null, new DateTime(2026, 11, 21)).IsWorkday, "Saturday");
    }

    [TestMethod]
    public void Today_summary_shows_booked_and_kept_free_time()
    {
        var now = L(11, 18, 7, 55);
        var plan = Scheduler.Plan(Req(now, new[] { T("a", 120) }, new[] { Meet("m", L(11, 18, 9), L(11, 18, 10)) }));
        var s = TodayView.Summary(now, Ny, new PlanningRules(), plan);
        Assert.IsTrue(s.IsWorkday);
        Assert.AreEqual(120, s.BookedMinutes);
        Assert.AreEqual(480 - 120, s.KeptFreeMinutes);
        Assert.AreEqual(new DateTime(2026, 11, 18, 8, 0, 0), s.WorkStartLocal);
    }

    [TestMethod]
    public void Schedule_texts_follow_the_tasks_state()
    {
        var now = L(11, 18, 7, 55);
        string Name(string id) => "Task " + id.ToUpperInvariant();

        var plan = Scheduler.Plan(Req(now, new[]
        {
            T("two", 120, kind: DeadlineKind.EndOfDay, deadlineLocal: new DateTime(2026, 11, 20)),
            T("big", 525, kind: DeadlineKind.EndOfDay, deadlineLocal: new DateTime(2026, 11, 18)),
            T("waits", 60, waitsFor: new[] { "rev" }),
            T("rev", 60),
            T("done", 60, done: true),
        }, existing: new[] { B("x", "rev", L(11, 17, 14), L(11, 17, 15)) }));

        string Text(string id) => TaskScheduleText.Describe(plan.Status[id] is var s ? new[] { T("two", 120), T("big", 525), T("waits", 60), T("rev", 60), T("done", 60, done: true) }.Single(t => t.Id == id) : null!, s, plan.Blocks, now, Ny, EnUs, Name);

        StringAssert.StartsWith(Text("big"), "At risk · ");
        StringAssert.Contains(Text("big"), " of 8 h 45 m fits");
        Assert.AreEqual("Waits for Task REV", Text("waits"));
        Assert.AreEqual("Waiting for your review", Text("rev"));
        Assert.AreEqual("Done", Text("done"));
        StringAssert.StartsWith(Text("two"), "Thu ");
    }
}
