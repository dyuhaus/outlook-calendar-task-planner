using TaskPlanner.Core.Tests.Support;
using TaskPlanner.Core.Calendar;
using TaskPlanner.Core.Planning;
using TaskPlanner.Core.Safety;
using TaskPlanner.Core.Views;
using static TaskPlanner.Core.Tests.Planning.SchedulerTests;

namespace TaskPlanner.Core.Tests.Views;

/// <summary>Weekly export (v1.1, owner's request of 2026-12-07). "Today" is Wednesday Nov 18, 2026; its week is Mon Nov 16 to Sun Nov 22.</summary>
[TestClass]
public class WeekExportTests
{
    private static BookedBlock Bk(string block, string task, DateTime s, DateTime e, bool removed = false, bool pinned = false, bool released = false)
        => new() { BlockId = block, TaskId = task, EventId = "ev-" + block, StartUtc = s, EndUtc = e, Removed = removed, Pinned = pinned, Released = released };

    private static WeekExportModel Build(IEnumerable<TaskItem> tasks, IEnumerable<BookedBlock> booked, IEnumerable<PlannedBlock>? planned = null, DateTime? now = null)
        => WeekExport.Build(new DateTime(2026, 11, 18), Zones.NewYork, now ?? L(11, 18, 12), tasks, booked, planned ?? Array.Empty<PlannedBlock>());

    [TestMethod]
    public void The_week_runs_Monday_to_Sunday_in_local_time_and_nothing_outside_it_is_listed()
    {
        var a = T("a", 60);
        var m = Build(new[] { a }, new[]
        {
            Bk("sun-before", "a", L(11, 15, 23, 30), L(11, 16, 0, 30)),
            Bk("mon", "a", L(11, 16, 0), L(11, 16, 1)),
            Bk("sun", "a", L(11, 22, 23), L(11, 22, 23, 30)),
            Bk("next-mon", "a", L(11, 23, 0), L(11, 23, 1)),
        });
        Assert.AreEqual(new DateTime(2026, 11, 16), m.WeekStart);
        CollectionAssert.AreEqual(new[] { new DateTime(2026, 11, 16, 0, 0, 0), new DateTime(2026, 11, 22, 23, 0, 0) }, m.Rows.Select(r => r.StartLocal).ToList());
    }

    [TestMethod]
    public void Rows_carry_the_task_type_status_and_event_state_and_totals_count_time_per_task()
    {
        var a = T("a", 120);
        var done = T("d", 60, done: true);
        var occ = T("s@20261117", 30);
        occ.SeriesId = "s";
        var lunch = Lunch.Create("1", L(11, 18, 12), L(11, 18, 13), L(11, 18, 7));
        var m = Build(new[] { a, done, occ, lunch }, new[]
        {
            Bk("a1", "a", L(11, 16, 9), L(11, 16, 10)),
            Bk("a2", "a", L(11, 17, 9), L(11, 17, 9, 30), pinned: true),
            Bk("a3", "a", L(11, 17, 14), L(11, 17, 15), removed: true),
            Bk("d1", "d", L(11, 16, 11), L(11, 16, 12), released: true),
            Bk("o1", "s@20261117", L(11, 17, 8), L(11, 17, 8, 30)),
            Bk("l1", lunch.Id, L(11, 18, 12), L(11, 18, 13)),
            Bk("x1", "gone", L(11, 19, 9), L(11, 19, 9, 45)),
        });

        var a3 = m.Rows.Single(r => r.Event == "Deleted in Outlook");
        Assert.IsFalse(a3.Counts);
        Assert.AreEqual("Moved in Outlook", m.Rows.Single(r => r.StartLocal == new DateTime(2026, 11, 17, 9, 0, 0)).Event);
        var d = m.Rows.Single(r => r.Task == "title d");
        Assert.AreEqual(("Done", "Attendees added: no longer managed"), (d.TaskStatus, d.Event));
        Assert.AreEqual("Repeating", m.Rows.Single(r => r.Task == "title s@20261117").Type);
        var l = m.Rows.Single(r => r.Type == "Lunch");
        Assert.AreEqual(("Lunch", 60), (l.Task, l.Minutes));
        var x = m.Rows.Single(r => r.TaskStatus == "Deleted");
        Assert.AreEqual(WeekExport.Deleted, x.Task);

        Assert.AreEqual(90, m.Totals.Single(t => t.Task == "title a").Minutes, "the event deleted in Outlook is not counted");
        Assert.AreEqual(90 + 60 + 30 + 60 + 45, m.TotalMinutes);
    }

    [TestMethod]
    public void The_write_test_is_left_out_and_future_planned_blocks_not_in_Outlook_are_marked()
    {
        var a = T("a", 120);
        var m = Build(new[] { a },
            new[] { Bk("wt", WriteTest.TaskId, L(11, 17, 9), L(11, 17, 9, 15)), Bk("a1", "a", L(11, 16, 9), L(11, 16, 10)) },
            new[]
            {
                B("a1", "a", L(11, 16, 9), L(11, 16, 10)), // booked: listed once
                B("past", "a", L(11, 18, 8), L(11, 18, 9)), // planned in the past, never booked: not an event
                B("fut", "a", L(11, 19, 9), L(11, 19, 10)),
            });
        Assert.AreEqual(2, m.Rows.Count);
        Assert.IsTrue(m.Rows.Single(r => r.StartLocal.Day == 19).Event.StartsWith("Planned only", StringComparison.Ordinal));
    }

    [TestMethod]
    public void The_CSV_is_quoted_for_Excel_and_titles_cannot_run_as_formulas()
    {
        var evil = T("e", 60);
        evil.Title = "=HYPERLINK(\"http://x\",\"y\")";
        var plain = T("p", 60);
        plain.Title = "Report, \"Q4\"\r\nsecond line";
        var csv = WeekExport.ToCsv(Build(new[] { evil, plain }, new[] { Bk("e1", "e", L(11, 16, 9), L(11, 16, 10)), Bk("p1", "p", L(11, 16, 11), L(11, 16, 12)) }));
        StringAssert.StartsWith(csv, "﻿");
        StringAssert.Contains(csv, "\"2026-11-16\",\"Mon\",\"09:00\",\"10:00\",\"60\",\"'=HYPERLINK(\"\"http://x\"\",\"\"y\"\")\"");
        StringAssert.Contains(csv, "\"Report, \"\"Q4\"\" second line\"");
        StringAssert.Contains(csv, "\"Total\",\"\",\"120\",\"2.00\"\r\n");
        Assert.AreEqual("TaskPlanner-week-2026-11-16.csv", WeekExport.FileName(new DateTime(2026, 11, 16)));
    }

    [TestMethod]
    public void With_the_calendar_other_meetings_are_listed_with_title_and_status_and_the_apps_own_events_only_once()
    {
        // Owner decision of 2026-12-07 (C6 as revised in SPEC 0.22): the week's other meetings go into the export with their titles.
        var a = T("a", 60);
        var booked = new[] { Bk("a1", "a", L(11, 16, 9), L(11, 16, 10)) };
        var calendar = new[]
        {
            Meet("ev-a1", L(11, 16, 9), L(11, 16, 10)), // the app's own event, read back: listed once, as the task
            Meet("wt", L(11, 16, 11), L(11, 16, 11, 15)), // the write test: left out
            Meet("m1", L(11, 17, 10), L(11, 17, 11)),
            Meet("m2", L(11, 17, 13), L(11, 17, 13, 30), FreeBusyStatus.Tentative),
            Meet("m3", L(11, 18, 15), L(11, 18, 16), FreeBusyStatus.Free),
            Meet("m4", L(11, 19, 9), L(11, 19, 10), cancelled: true),
            Meet("m5", L(11, 20, 0), L(11, 21, 0), allDay: true),
            Meet("m6", L(11, 23, 9), L(11, 23, 10)), // next week
            new CalendarEvent("master", L(11, 17, 8), L(11, 17, 9), FreeBusyStatus.Busy, false, false, EventKind.SeriesMaster, null),
        };
        var titles = new Dictionary<string, string> { ["m1"] = "Board review", ["m2"] = "Vendor call", ["m3"] = "Focus", ["m4"] = "Old sync", ["m5"] = "Holiday", ["wt"] = "Task Planner write test (safe to delete)", ["ev-a1"] = "title a" };

        var m = WeekExport.Build(new DateTime(2026, 11, 18), Zones.NewYork, L(11, 18, 12), new[] { a }, booked, Array.Empty<PlannedBlock>(), calendar, titles, "wt");

        Assert.AreEqual(1, m.Rows.Count(r => r.Task == "title a"));
        CollectionAssert.AreEqual(new[] { "Board review", "Vendor call", "Focus", "Old sync", "Holiday" }, m.Rows.Where(r => r.IsMeeting).Select(r => r.Task).ToList());
        Assert.AreEqual("Tentative", m.Rows.Single(r => r.Task == "Vendor call").Event);
        Assert.AreEqual("Cancelled; Busy", m.Rows.Single(r => r.Task == "Old sync").Event);
        Assert.AreEqual(("All-day event", 0), (m.Rows.Single(r => r.Task == "Holiday").Type, m.Rows.Single(r => r.Task == "Holiday").Minutes));
        Assert.AreEqual(60 + 30, m.MeetingMinutes, "busy and tentative count; free, cancelled and all-day do not");
        Assert.AreEqual(60, m.TotalMinutes, "meetings never count as task time");

        var csv = WeekExport.ToCsv(m);
        StringAssert.Contains(csv, "\"Board review\",\"Meeting\",\"\",\"Busy\"");
        StringAssert.Contains(csv, "\"Meetings (busy time)\",\"Meeting\",\"90\",\"1.50\"");
        Assert.IsFalse(csv.Contains("write test"), "the write test is left out");
    }

    [TestMethod]
    public void A_meeting_without_a_title_says_so()
    {
        var m = WeekExport.Build(new DateTime(2026, 11, 18), Zones.NewYork, L(11, 18, 12), Array.Empty<TaskItem>(), Array.Empty<BookedBlock>(), Array.Empty<PlannedBlock>(),
            new[] { Meet("m1", L(11, 17, 10), L(11, 17, 11)) }, new Dictionary<string, string>(), null);
        Assert.AreEqual(WeekExport.NoTitle, m.Rows.Single().Task);
    }
}
