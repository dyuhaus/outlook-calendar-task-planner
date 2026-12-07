using TaskPlanner.Core.Calendar;
using TaskPlanner.Core.Planning;
using TaskPlanner.Core.Tests.Support;

namespace TaskPlanner.Core.Tests.Planning;

/// <summary>
/// SPEC section 9, rule by rule. Times are New York local (EST, UTC-5 in November). "Today" is Wednesday Nov 18, 2026.
/// Working hours 8:00-17:00, Mon-Fri; blocks 30-90 min; 10 min between blocks; 5 min around meetings; 80 % cap.
/// </summary>
[TestClass]
public class SchedulerTests
{
    private static readonly TimeZoneInfo Ny = Zones.NewYork;

    internal static DateTime L(int month, int day, int hour, int minute = 0) =>
        TimeZoneInfo.ConvertTimeToUtc(new DateTime(2026, month, day, hour, minute, 0, DateTimeKind.Unspecified), Ny);

    internal static TaskItem T(string id, int minutes, Priority p = Priority.Normal, DeadlineKind kind = DeadlineKind.None, DateTime? deadlineLocal = null,
        string[]? waitsFor = null, int createdOrder = 0, bool done = false) => new()
    {
        Id = id,
        Title = "title " + id,
        EstimateMinutes = minutes,
        Priority = p,
        DeadlineKind = kind,
        DeadlineLocal = deadlineLocal,
        WaitsFor = (waitsFor ?? Array.Empty<string>()).ToList(),
        CreatedUtc = Utc.At(2026, 11, 1).AddMinutes(createdOrder),
        Done = done,
    };

    internal static CalendarEvent Meet(string id, DateTime startUtc, DateTime endUtc, FreeBusyStatus s = FreeBusyStatus.Busy, bool allDay = false, bool cancelled = false)
        => new(id, startUtc, endUtc, s, allDay, cancelled, EventKind.SingleInstance, null);

    internal static PlannedBlock B(string id, string task, DateTime s, DateTime e) => new() { BlockId = id, TaskId = task, StartUtc = s, EndUtc = e };

    internal static ScheduleRequest Req(DateTime now, IEnumerable<TaskItem> tasks, IEnumerable<CalendarEvent>? cal = null, IEnumerable<PlannedBlock>? existing = null, int days = 14)
    {
        var n = 0;
        return new ScheduleRequest
        {
            NowUtc = now,
            Zone = Ny,
            Rules = new PlanningRules(),
            Tasks = tasks.ToList(),
            Calendar = (cal ?? Array.Empty<CalendarEvent>()).ToList(),
            ExistingBlocks = (existing ?? Array.Empty<PlannedBlock>()).ToList(),
            Window = CalendarWindow.NextDays(now, Ny, days),
            NewBlockId = () => "new" + (++n),
        };
    }

    internal static List<(DateTime S, DateTime E)> Blocks(SchedulePlan plan, string task) =>
        plan.Blocks.Where(b => b.TaskId == task).OrderBy(b => b.StartUtc).Select(b => (b.StartUtc, b.EndUtc)).ToList();

    private static void AssertBlocks(SchedulePlan plan, string task, params (DateTime S, DateTime E)[] expected) =>
        CollectionAssert.AreEqual(expected.ToList(), Blocks(plan, task), string.Join(", ", Blocks(plan, task).Select(b => TimeZoneInfo.ConvertTimeFromUtc(b.S, Ny).ToString("ddd HH:mm") + "-" + TimeZoneInfo.ConvertTimeFromUtc(b.E, Ny).ToString("HH:mm"))));

    // ---- Block sizes ----

    [TestMethod]
    public void A_one_hour_task_on_an_empty_day_starts_at_the_start_of_work()
        => AssertBlocks(Scheduler.Plan(Req(L(11, 18, 7, 55), new[] { T("a", 60) })), "a", (L(11, 18, 8), L(11, 18, 9)));

    [TestMethod]
    public void A_new_block_never_starts_at_the_current_moment()
    {
        // C7: the gate never creates an event at a time that has started, so the plan must not place one there.
        AssertBlocks(Scheduler.Plan(Req(L(11, 18, 8), new[] { T("a", 60) })), "a", (L(11, 18, 8, 5), L(11, 18, 9, 5)));
    }

    [TestMethod]
    public void A_new_block_never_starts_within_the_gates_one_minute_margin()
    {
        // Gate 4 run, 2026-12-07: planned at 13:24:40 for 13:25, the gate refused the create under C7 (a start within
        // GateContext.StartMargin counts as started). The plan must leave that margin, so every create it plans can pass.
        var now = L(11, 18, 10, 54).AddSeconds(40);
        AssertBlocks(Scheduler.Plan(Req(now, new[] { T("a", 60) })), "a", (L(11, 18, 11), L(11, 18, 12)));
    }

    [TestMethod]
    public void Every_planned_create_passes_the_gates_start_margin_at_any_second()
    {
        for (var sec = 0; sec < 600; sec += 5)
        {
            var now = L(11, 18, 10, 50).AddSeconds(sec);
            var first = Scheduler.Plan(Req(now, new[] { T("a", 60) })).Blocks.Min(b => b.StartUtc);
            Assert.IsTrue(first > now + TaskPlanner.Core.Safety.GateContext.StartMargin, "planned at +" + sec + "s");
        }
    }

    [TestMethod]
    public void Start_time_rounds_up_to_the_next_five_minutes()
        => AssertBlocks(Scheduler.Plan(Req(L(11, 18, 10, 52), new[] { T("a", 60) })), "a", (L(11, 18, 10, 55), L(11, 18, 11, 55)));

    [TestMethod]
    public void A_15_minute_task_still_gets_a_30_minute_block()
        => AssertBlocks(Scheduler.Plan(Req(L(11, 18, 7, 55), new[] { T("a", 15) })), "a", (L(11, 18, 8), L(11, 18, 8, 30)));

    [TestMethod]
    public void A_95_minute_task_splits_into_65_plus_30_with_a_10_minute_gap()
        => AssertBlocks(Scheduler.Plan(Req(L(11, 18, 7, 55), new[] { T("a", 95) })), "a",
            (L(11, 18, 8), L(11, 18, 9, 5)), (L(11, 18, 9, 15), L(11, 18, 9, 45)));

    [TestMethod]
    public void No_block_is_longer_than_90_minutes()
        => AssertBlocks(Scheduler.Plan(Req(L(11, 18, 7, 55), new[] { T("a", 180) })), "a",
            (L(11, 18, 8), L(11, 18, 9, 30)), (L(11, 18, 9, 40), L(11, 18, 11, 10)));

    // ---- Meetings, buffers, gaps ----

    [TestMethod]
    public void Blocks_keep_5_minutes_from_meetings()
    {
        var plan = Scheduler.Plan(Req(L(11, 18, 7, 55), new[] { T("a", 120) }, new[] { Meet("m", L(11, 18, 9), L(11, 18, 10)) }));
        AssertBlocks(plan, "a", (L(11, 18, 8), L(11, 18, 8, 55)), (L(11, 18, 10, 5), L(11, 18, 11, 10)));
    }

    [TestMethod]
    public void Gaps_under_30_minutes_stay_empty()
    {
        var plan = Scheduler.Plan(Req(L(11, 18, 7, 55), new[] { T("a", 60) },
            new[] { Meet("m1", L(11, 18, 8), L(11, 18, 10)), Meet("m2", L(11, 18, 10, 30), L(11, 18, 11)) }));
        AssertBlocks(plan, "a", (L(11, 18, 11, 5), L(11, 18, 12, 5)));
    }

    [TestMethod]
    [DataRow(FreeBusyStatus.Free, false, 8, 0)]
    [DataRow(FreeBusyStatus.WorkingElsewhere, false, 8, 0)]
    [DataRow(FreeBusyStatus.Busy, true, 8, 0)]
    [DataRow(FreeBusyStatus.Busy, false, 12, 5)]
    [DataRow(FreeBusyStatus.Tentative, false, 12, 5)]
    [DataRow(FreeBusyStatus.OutOfOffice, false, 12, 5)]
    [DataRow(FreeBusyStatus.Unknown, false, 12, 5)]
    public void Busy_tentative_oof_and_unknown_block_time_free_working_elsewhere_and_canceled_do_not(FreeBusyStatus status, bool cancelled, int hour, int minute)
    {
        var plan = Scheduler.Plan(Req(L(11, 18, 7, 55), new[] { T("a", 60) }, new[] { Meet("m", L(11, 18, 8), L(11, 18, 12), status, cancelled: cancelled) }));
        Assert.AreEqual(L(11, 18, hour, minute), Blocks(plan, "a")[0].S);
    }

    [TestMethod]
    public void An_all_day_out_of_office_event_is_a_day_off()
    {
        var dayOff = Meet("off", Utc.At(2026, 11, 18), Utc.At(2026, 11, 19), FreeBusyStatus.OutOfOffice, allDay: true);
        AssertBlocks(Scheduler.Plan(Req(L(11, 18, 7, 55), new[] { T("a", 60) }, new[] { dayOff })), "a", (L(11, 19, 8), L(11, 19, 9)));
    }

    [TestMethod]
    public void Weekends_are_skipped()
        => AssertBlocks(Scheduler.Plan(Req(L(11, 20, 15, 58), new[] { T("a", 120) })), "a",
            (L(11, 20, 16), L(11, 20, 17)), (L(11, 23, 8), L(11, 23, 9)));

    [TestMethod]
    public void Working_hours_follow_daylight_saving()
    {
        // Friday Oct 30 is EDT (UTC-4); Monday Nov 2 is EST (UTC-5).
        var plan = Scheduler.Plan(Req(L(10, 30, 16, 28), new[] { T("a", 120) }));
        AssertBlocks(plan, "a", (L(10, 30, 16, 30), L(10, 30, 17)), (L(11, 2, 8), L(11, 2, 9, 30)));
        Assert.AreEqual(Utc.At(2026, 10, 30, 20, 30), Blocks(plan, "a")[0].S);
        Assert.AreEqual(Utc.At(2026, 11, 2, 13), Blocks(plan, "a")[1].S);
    }

    // ---- Reserve ----

    [TestMethod]
    public void No_more_than_80_percent_of_a_days_free_time_is_booked_and_the_rest_falls_at_the_end()
    {
        var plan = Scheduler.Plan(Req(L(11, 18, 7, 55), new[] { T("a", 525) }));
        var wed = plan.Days.Single(d => d.Date == new DateTime(2026, 11, 18));
        Assert.AreEqual(540, wed.FreeWorkMinutes);
        Assert.AreEqual(432, wed.CapMinutes);
        Assert.AreEqual(430, wed.BookedMinutes);
        AssertBlocks(plan, "a",
            (L(11, 18, 8), L(11, 18, 9, 30)), (L(11, 18, 9, 40), L(11, 18, 11, 10)), (L(11, 18, 11, 20), L(11, 18, 12, 50)),
            (L(11, 18, 13), L(11, 18, 14, 30)), (L(11, 18, 14, 40), L(11, 18, 15, 50)),
            (L(11, 19, 8), L(11, 19, 9, 5)), (L(11, 19, 9, 15), L(11, 19, 9, 45)));
    }

    [TestMethod]
    public void Meetings_reduce_the_free_time_the_cap_is_taken_from()
    {
        var plan = Scheduler.Plan(Req(L(11, 18, 7, 55), new[] { T("a", 60) }, new[] { Meet("m", L(11, 18, 9), L(11, 18, 12)) }));
        var wed = plan.Days.Single(d => d.Date == new DateTime(2026, 11, 18));
        Assert.AreEqual(360, wed.FreeWorkMinutes);
        Assert.AreEqual(288, wed.CapMinutes);
    }

    // ---- Ordering ----

    [TestMethod]
    public void Priority_orders_the_queue()
    {
        var plan = Scheduler.Plan(Req(L(11, 18, 7, 55), new[] { T("low", 60, Priority.Low), T("high", 60, Priority.High), T("normal", 60) }));
        AssertBlocks(plan, "high", (L(11, 18, 8), L(11, 18, 9)));
        AssertBlocks(plan, "normal", (L(11, 18, 9, 10), L(11, 18, 10, 10)));
        AssertBlocks(plan, "low", (L(11, 18, 10, 20), L(11, 18, 11, 20)));
    }

    [TestMethod]
    public void Earlier_deadline_then_oldest_first_within_a_priority()
    {
        var plan = Scheduler.Plan(Req(L(11, 18, 7, 55), new[]
        {
            T("none-old", 60, createdOrder: 1),
            T("fri", 60, kind: DeadlineKind.EndOfDay, deadlineLocal: new DateTime(2026, 11, 20), createdOrder: 2),
            T("thu", 60, kind: DeadlineKind.EndOfDay, deadlineLocal: new DateTime(2026, 11, 19), createdOrder: 3),
            T("none-new", 60, createdOrder: 4),
        }));
        Assert.AreEqual(L(11, 18, 8), Blocks(plan, "thu")[0].S);
        Assert.AreEqual(L(11, 18, 9, 10), Blocks(plan, "fri")[0].S);
        Assert.AreEqual(L(11, 18, 10, 20), Blocks(plan, "none-old")[0].S);
        Assert.AreEqual(L(11, 18, 11, 30), Blocks(plan, "none-new")[0].S);
    }

    // ---- Deadlines ----

    [TestMethod]
    public void A_task_that_would_miss_its_deadline_goes_first_and_then_makes_it()
    {
        var plan = Scheduler.Plan(Req(L(11, 18, 7, 55), new[]
        {
            T("high", 300, Priority.High),
            T("due", 240, kind: DeadlineKind.EndOfDay, deadlineLocal: new DateTime(2026, 11, 18)),
        }));
        Assert.AreEqual(L(11, 18, 8), Blocks(plan, "due")[0].S);
        Assert.IsFalse(plan.Status["due"].AtRisk);
        Assert.IsTrue(Blocks(plan, "due").Last().E <= L(11, 18, 17));
    }

    [TestMethod]
    public void A_task_that_cannot_make_its_deadline_is_at_risk_and_says_how_much_fits()
    {
        var plan = Scheduler.Plan(Req(L(11, 18, 7, 55), new[] { T("due", 525, kind: DeadlineKind.EndOfDay, deadlineLocal: new DateTime(2026, 11, 18)) }));
        var s = plan.Status["due"];
        Assert.IsTrue(s.AtRisk);
        Assert.IsFalse(s.Overdue);
        Assert.AreEqual(430, s.MinutesBeforeDeadline);
        Assert.AreEqual(TaskState.Scheduled, s.State);
        Assert.AreEqual(L(11, 18, 17), s.DeadlineUtc);
    }

    [TestMethod]
    public void A_task_past_its_deadline_is_overdue_and_still_scheduled_first()
    {
        var plan = Scheduler.Plan(Req(L(11, 18, 7, 55), new[]
        {
            T("high", 60, Priority.High),
            T("late", 60, Priority.Low, DeadlineKind.EndOfDay, new DateTime(2026, 11, 17)),
        }));
        Assert.IsTrue(plan.Status["late"].Overdue);
        Assert.AreEqual(L(11, 18, 8), Blocks(plan, "late")[0].S);
    }

    [TestMethod]
    public void Deadlines_convert_to_utc_in_the_planning_zone()
    {
        var rules = new PlanningRules();
        Assert.AreEqual(L(11, 18, 17), Scheduler.DeadlineUtc(T("a", 60, kind: DeadlineKind.EndOfDay, deadlineLocal: new DateTime(2026, 11, 18)), Ny, rules));
        Assert.AreEqual(L(11, 18, 15, 30), Scheduler.DeadlineUtc(T("a", 60, kind: DeadlineKind.At, deadlineLocal: new DateTime(2026, 11, 18, 15, 30, 0)), Ny, rules));
        Assert.IsNull(Scheduler.DeadlineUtc(T("a", 60), Ny, rules));
    }

    // ---- Dependencies ----

    [TestMethod]
    public void A_prerequisite_is_placed_before_the_task_that_waits_for_it()
    {
        var plan = Scheduler.Plan(Req(L(11, 18, 7, 55), new[] { T("b", 60, Priority.High, waitsFor: new[] { "a" }), T("a", 60, Priority.Low) }));
        AssertBlocks(plan, "a", (L(11, 18, 8), L(11, 18, 9)));
        AssertBlocks(plan, "b", (L(11, 18, 9, 10), L(11, 18, 10, 10)));
    }

    [TestMethod]
    public void A_task_waits_while_its_prerequisite_waits_for_review()
    {
        var plan = Scheduler.Plan(Req(L(11, 18, 7, 55), new[] { T("a", 60), T("b", 60, waitsFor: new[] { "a" }) },
            existing: new[] { B("x1", "a", L(11, 17, 14), L(11, 17, 15)) }));
        Assert.AreEqual(TaskState.AwaitingReview, plan.Status["a"].State);
        Assert.AreEqual(TaskState.Waiting, plan.Status["b"].State);
        Assert.AreEqual("a", plan.Status["b"].WaitingForTaskId);
        Assert.AreEqual(0, Blocks(plan, "b").Count);
    }

    [TestMethod]
    public void A_done_prerequisite_releases_the_task()
    {
        var plan = Scheduler.Plan(Req(L(11, 18, 7, 55), new[] { T("a", 60, done: true), T("b", 60, waitsFor: new[] { "a" }) }));
        AssertBlocks(plan, "b", (L(11, 18, 8), L(11, 18, 9)));
    }

    // ---- Kept plan: history, protection, review ----

    [TestMethod]
    public void Done_drops_future_blocks_and_keeps_past_ones()
    {
        var plan = Scheduler.Plan(Req(L(11, 18, 7, 55), new[] { T("a", 120, done: true) },
            existing: new[] { B("past", "a", L(11, 17, 14), L(11, 17, 15)), B("future", "a", L(11, 18, 10), L(11, 18, 11)) }));
        CollectionAssert.AreEqual(new[] { "past" }, plan.Blocks.Select(b => b.BlockId).ToArray());
        Assert.AreEqual(TaskState.Done, plan.Status["a"].State);
    }

    [TestMethod]
    public void Blocks_that_have_started_count_as_worked()
    {
        var plan = Scheduler.Plan(Req(L(11, 18, 7, 55), new[] { T("a", 120) }, existing: new[] { B("past", "a", L(11, 17, 14), L(11, 17, 15)) }));
        Assert.AreEqual(60, plan.Status["a"].WorkedMinutes);
        AssertBlocks(plan, "a", (L(11, 17, 14), L(11, 17, 15)), (L(11, 18, 8), L(11, 18, 9)));
    }

    [TestMethod]
    public void When_every_block_has_passed_the_task_waits_for_review_and_not_done_returns_the_full_estimate()
    {
        var past = B("past", "a", L(11, 17, 14), L(11, 17, 15));
        var waiting = Scheduler.Plan(Req(L(11, 18, 7, 55), new[] { T("a", 60) }, existing: new[] { past }));
        Assert.AreEqual(TaskState.AwaitingReview, waiting.Status["a"].State);
        Assert.AreEqual(1, Blocks(waiting, "a").Count);

        var notDone = T("a", 60);
        notDone.WorkResetUtc = L(11, 18, 7);
        var replanned = Scheduler.Plan(Req(L(11, 18, 7, 55), new[] { notDone }, existing: new[] { past }));
        Assert.AreEqual(TaskState.Scheduled, replanned.Status["a"].State);
        Assert.AreEqual(0, replanned.Status["a"].WorkedMinutes);
        Assert.AreEqual(L(11, 18, 8), Blocks(replanned, "a").Last().S);
    }

    [TestMethod]
    public void A_block_starting_within_15_minutes_is_not_moved_by_routine_replanning()
    {
        var plan = Scheduler.Plan(Req(L(11, 18, 7, 55), new[] { T("n", 60), T("h", 60, Priority.High) },
            existing: new[] { B("kept", "n", L(11, 18, 8, 10), L(11, 18, 9, 10)) }));
        AssertBlocks(plan, "n", (L(11, 18, 8, 10), L(11, 18, 9, 10)));
        Assert.AreEqual("kept", plan.Blocks.Single(b => b.TaskId == "n").BlockId);
        AssertBlocks(plan, "h", (L(11, 18, 9, 20), L(11, 18, 10, 20)));
    }

    [TestMethod]
    public void A_later_block_is_replanned_and_keeps_its_id()
    {
        var plan = Scheduler.Plan(Req(L(11, 18, 7, 55), new[] { T("n", 60), T("h", 60, Priority.High) },
            existing: new[] { B("movable", "n", L(11, 18, 8, 30), L(11, 18, 9, 30)) }));
        AssertBlocks(plan, "h", (L(11, 18, 8), L(11, 18, 9)));
        AssertBlocks(plan, "n", (L(11, 18, 9, 10), L(11, 18, 10, 10)));
        Assert.AreEqual("movable", plan.Blocks.Single(b => b.TaskId == "n").BlockId);
    }

    [TestMethod]
    public void A_meeting_takes_precedence_over_a_protected_block()
    {
        var plan = Scheduler.Plan(Req(L(11, 18, 7, 55), new[] { T("n", 60) }, new[] { Meet("m", L(11, 18, 8, 30), L(11, 18, 9)) },
            existing: new[] { B("kept", "n", L(11, 18, 8, 10), L(11, 18, 9, 10)) }));
        AssertBlocks(plan, "n", (L(11, 18, 9, 5), L(11, 18, 10, 5)));
    }

    [TestMethod]
    public void C7_a_block_that_has_started_is_never_moved()
    {
        var plan = Scheduler.Plan(Req(L(11, 18, 8, 30), new[] { T("n", 60) }, new[] { Meet("m", L(11, 18, 8, 45), L(11, 18, 9, 15)) },
            existing: new[] { B("started", "n", L(11, 18, 8), L(11, 18, 9)) }));
        AssertBlocks(plan, "n", (L(11, 18, 8), L(11, 18, 9)));
    }

    // ---- Window, determinism ----

    [TestMethod]
    public void Work_that_does_not_fit_in_the_window_is_reported()
    {
        var plan = Scheduler.Plan(Req(L(11, 18, 7, 55), new[] { T("a", 525) }, days: 1));
        Assert.AreEqual(TaskState.DoesNotFit, plan.Status["a"].State);
        Assert.AreEqual(95, plan.Status["a"].UnplacedMinutes);
        Assert.AreEqual(430, plan.Status["a"].PlannedMinutes);
    }

    [TestMethod]
    public void The_same_request_gives_the_same_plan_and_replanning_a_plan_changes_nothing()
    {
        var tasks = new[] { T("a", 95), T("b", 60, Priority.High), T("c", 120, kind: DeadlineKind.EndOfDay, deadlineLocal: new DateTime(2026, 11, 19)) };
        var meetings = new[] { Meet("m", L(11, 18, 11), L(11, 18, 12)) };
        var first = Scheduler.Plan(Req(L(11, 18, 7, 55), tasks, meetings));
        var again = Scheduler.Plan(Req(L(11, 18, 7, 55), tasks, meetings));
        var replanned = Scheduler.Plan(Req(L(11, 18, 7, 55), tasks, meetings, first.Blocks));

        string Show(SchedulePlan p) => string.Join(";", p.Blocks.OrderBy(b => b.StartUtc).Select(b => b.BlockId + "@" + b.TaskId + ":" + b.StartUtc.ToString("o") + "-" + b.EndUtc.ToString("o")));
        Assert.AreEqual(Show(first), Show(again));
        Assert.AreEqual(Show(first), Show(replanned));
    }

    [TestMethod]
    public void Blocks_never_overlap_meetings_or_each_other_and_stay_in_working_hours()
    {
        var tasks = Enumerable.Range(1, 8).Select(i => T("t" + i, 45 + 15 * i, (Priority)(i % 3), createdOrder: i)).ToArray();
        var meetings = new[] { Meet("m1", L(11, 18, 9), L(11, 18, 9, 30)), Meet("m2", L(11, 18, 13), L(11, 18, 14)), Meet("m3", L(11, 19, 10), L(11, 19, 12)) };
        var plan = Scheduler.Plan(Req(L(11, 18, 7, 55), tasks, meetings));
        var blocks = plan.Blocks.OrderBy(b => b.StartUtc).ToList();
        for (var i = 1; i < blocks.Count; i++)
        {
            Assert.IsTrue(blocks[i].StartUtc >= blocks[i - 1].EndUtc.AddMinutes(10), "gap between blocks");
        }

        foreach (var b in blocks)
        {
            var len = (b.EndUtc - b.StartUtc).TotalMinutes;
            Assert.IsTrue(len >= 30 && len <= 90, "block size " + len);
            var s = TimeZoneInfo.ConvertTimeFromUtc(b.StartUtc, Ny);
            var e = TimeZoneInfo.ConvertTimeFromUtc(b.EndUtc, Ny);
            Assert.AreEqual(s.Date, e.Date);
            Assert.IsTrue(s.TimeOfDay >= TimeSpan.FromHours(8) && e.TimeOfDay <= TimeSpan.FromHours(17));
            foreach (var m in meetings)
            {
                Assert.IsTrue(b.EndUtc.AddMinutes(5) <= m.StartUtc || b.StartUtc >= m.EndUtc.AddMinutes(5), "5 minutes from meetings");
            }
        }

        foreach (var d in plan.Days)
        {
            Assert.IsTrue(d.BookedMinutes <= d.CapMinutes, d.Date + " over the 80 % cap");
        }
    }

    [TestMethod]
    public void A_fixed_block_keeps_its_time_even_over_a_meeting_and_goes_when_its_task_is_done()
    {
        var now = L(11, 18, 7, 55);
        var fixedBlock = new PlannedBlock { BlockId = "f", TaskId = "a", StartUtc = L(11, 18, 9), EndUtc = L(11, 18, 10), Fixed = true };
        var meeting = Meet("m", L(11, 18, 9, 30), L(11, 18, 10, 30));

        var plan = Scheduler.Plan(Req(now, new[] { T("a", 120) }, new[] { meeting }, new[] { fixedBlock }));
        var kept = plan.Blocks.Single(b => b.BlockId == "f");
        Assert.AreEqual(L(11, 18, 9), kept.StartUtc, "the owner chose this time in Outlook");
        Assert.AreEqual(120, plan.Blocks.Where(b => b.TaskId == "a").Sum(b => (int)(b.EndUtc - b.StartUtc).TotalMinutes), "it counts toward the estimate");

        var done = Scheduler.Plan(Req(now, new[] { T("a", 120, done: true) }, new[] { meeting }, new[] { fixedBlock }));
        Assert.IsFalse(done.Blocks.Any(b => b.BlockId == "f"), "Done removes the task's future blocks");
    }
}
