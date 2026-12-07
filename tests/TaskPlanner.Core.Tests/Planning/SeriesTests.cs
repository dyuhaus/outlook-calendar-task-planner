using TaskPlanner.Core.Planning;
using static TaskPlanner.Core.Tests.Planning.SchedulerTests;

namespace TaskPlanner.Core.Tests.Planning;

/// <summary>SPEC section 9, Recurrence: occurrences 2 weeks ahead, first on their own day, preferred time, missed not carried over, series edits future only.</summary>
[TestClass]
public class SeriesTests
{
    private static readonly DateTime Today = new(2026, 11, 18); // Wednesday

    private static TaskItem Daily(string id = "s", int minutes = 30, int? preferred = null, Priority p = Priority.Normal) => new()
    {
        Id = id,
        Title = "series " + id,
        EstimateMinutes = minutes,
        Priority = p,
        CreatedUtc = new DateTime(2026, 11, 1, 0, 0, 0, DateTimeKind.Utc),
        Recurrence = new RecurrenceRule { Kind = RecurrenceKind.Daily, StartDate = new DateTime(2026, 11, 1), PreferredStartMinutes = preferred },
    };

    [TestMethod]
    public void Refresh_adds_occurrences_for_two_weeks_of_work_days_once()
    {
        var tasks = new List<TaskItem> { Daily() };
        var first = Series.Refresh(tasks, Today, new PlanningRules());
        Assert.AreEqual(10, first.Added.Count); // Nov 18 to Dec 1: 10 work days
        Assert.AreEqual("s@20261118", first.Added[0]);
        var again = Series.Refresh(tasks, Today, new PlanningRules());
        Assert.IsFalse(again.Any);
        var o = tasks.Single(t => t.Id == "s@20261118");
        Assert.AreEqual(DeadlineKind.EndOfDay, o.DeadlineKind);
        Assert.AreEqual(Today, o.DeadlineLocal);
        Assert.IsNull(o.Recurrence);
    }

    [TestMethod]
    public void A_done_occurrence_is_never_made_again()
    {
        var tasks = new List<TaskItem> { Daily() };
        Series.Refresh(tasks, Today, new PlanningRules());
        tasks.Single(t => t.Id == "s@20261119").Done = true;
        Series.Refresh(tasks, Today, new PlanningRules());
        Assert.AreEqual(1, tasks.Count(t => t.Id == "s@20261119"));
        Assert.IsTrue(tasks.Single(t => t.Id == "s@20261119").Done);
    }

    [TestMethod]
    public void Series_edits_reach_today_and_later_but_not_the_past()
    {
        var tasks = new List<TaskItem> { Daily() };
        Series.Refresh(tasks, Today.AddDays(-1), new PlanningRules()); // occurrences from Nov 17
        tasks[0].Title = "renamed";
        tasks[0].EstimateMinutes = 60;
        var c = Series.Refresh(tasks, Today, new PlanningRules());
        Assert.AreEqual("series s", tasks.Single(t => t.Id == "s@20261117").Title);
        Assert.AreEqual("renamed", tasks.Single(t => t.Id == "s@20261118").Title);
        Assert.AreEqual(60, tasks.Single(t => t.Id == "s@20261201").EstimateMinutes);
        CollectionAssert.DoesNotContain(c.Updated, "s@20261117");
    }

    [TestMethod]
    public void Changing_the_rule_removes_future_occurrences_it_no_longer_gives_but_keeps_today()
    {
        var tasks = new List<TaskItem> { Daily() };
        Series.Refresh(tasks, Today, new PlanningRules());
        tasks[0].Recurrence = new RecurrenceRule { Kind = RecurrenceKind.Weekly, Days = { DayOfWeek.Monday }, StartDate = new DateTime(2026, 11, 1) };
        var c = Series.Refresh(tasks, Today, new PlanningRules());
        var left = tasks.Where(t => t.SeriesId == "s").Select(t => t.Id).OrderBy(x => x).ToArray();
        CollectionAssert.AreEqual(new[] { "s@20261118", "s@20261123", "s@20261130" }, left);
        Assert.AreEqual(7, c.Removed.Count); // 10 work days, less today, Nov 23 and Nov 30
    }

    [TestMethod]
    public void Deleting_or_ending_the_series_removes_occurrences_from_tomorrow()
    {
        var tasks = new List<TaskItem> { Daily() };
        Series.Refresh(tasks, Today, new PlanningRules());
        tasks.RemoveAt(0);
        Series.Refresh(tasks, Today, new PlanningRules());
        CollectionAssert.AreEqual(new[] { "s@20261118" }, tasks.Select(t => t.Id).ToArray());
    }

    [TestMethod]
    public void Old_occurrences_are_dropped_after_30_days()
    {
        var tasks = new List<TaskItem> { Daily() };
        Series.Refresh(tasks, Today, new PlanningRules());
        Series.Refresh(tasks, Today.AddDays(45), new PlanningRules());
        Assert.IsFalse(tasks.Any(t => t.OccurrenceDate != null && t.OccurrenceDate < Today.AddDays(15)));
    }

    // ---- Scheduler ----

    private static List<TaskItem> Expanded(params TaskItem[] items)
    {
        var tasks = items.ToList();
        Series.Refresh(tasks, Today, new PlanningRules());
        return tasks;
    }

    [TestMethod]
    public void The_series_itself_is_never_planned_and_each_occurrence_stays_on_its_day()
    {
        var plan = Scheduler.Plan(Req(L(11, 18, 7, 55), Expanded(Daily())));
        Assert.IsFalse(plan.Blocks.Any(b => b.TaskId == "s"));
        Assert.AreEqual(1, Blocks(plan, "s@20261118").Count);
        Assert.AreEqual(L(11, 18, 8), Blocks(plan, "s@20261118")[0].S);
        Assert.AreEqual(L(11, 19, 8), Blocks(plan, "s@20261119")[0].S);
    }

    [TestMethod]
    public void Recurring_tasks_go_first_on_their_own_day()
    {
        var plan = Scheduler.Plan(Req(L(11, 18, 7, 55), Expanded(Daily(p: Priority.Low)).Append(T("hi", 60, Priority.High)).ToList()));
        Assert.AreEqual(L(11, 18, 8), Blocks(plan, "s@20261118")[0].S);
        Assert.IsTrue(Blocks(plan, "hi")[0].S >= L(11, 18, 8, 30));
    }

    [TestMethod]
    public void Preferred_time_is_used_when_free()
    {
        var plan = Scheduler.Plan(Req(L(11, 18, 7, 55), Expanded(Daily(preferred: 14 * 60))));
        Assert.AreEqual((L(11, 18, 14), L(11, 18, 14, 30)), Blocks(plan, "s@20261118")[0]);
    }

    [TestMethod]
    public void Preferred_time_taken_by_a_meeting_uses_the_next_free_slot_that_day()
    {
        var plan = Scheduler.Plan(Req(L(11, 18, 7, 55), Expanded(Daily(preferred: 14 * 60)), new[] { Meet("m", L(11, 18, 14), L(11, 18, 15)) }));
        Assert.AreEqual(L(11, 18, 15, 5), Blocks(plan, "s@20261118")[0].S);
    }

    [TestMethod]
    public void Preferred_time_with_no_room_after_it_falls_back_to_earlier_that_day()
    {
        var plan = Scheduler.Plan(Req(L(11, 18, 7, 55), Expanded(Daily(preferred: 16 * 60)), new[] { Meet("m", L(11, 18, 15, 50), L(11, 18, 17)) }));
        var b = Blocks(plan, "s@20261118").Single();
        Assert.IsTrue(b.S < L(11, 18, 15, 50) && b.S >= L(11, 18, 8));
    }

    [TestMethod]
    public void A_full_day_does_not_push_an_occurrence_to_another_day()
    {
        var plan = Scheduler.Plan(Req(L(11, 18, 7, 55), Expanded(Daily()), new[] { Meet("m", L(11, 18, 8), L(11, 18, 17)) }));
        Assert.AreEqual(0, Blocks(plan, "s@20261118").Count);
        Assert.AreEqual(TaskState.DoesNotFit, plan.Status["s@20261118"].State);
        Assert.AreEqual(1, Blocks(plan, "s@20261119").Count);
    }

    [TestMethod]
    public void A_passed_day_with_nothing_placed_is_missed_not_carried_over()
    {
        var tasks = Expanded(Daily());
        var plan = Scheduler.Plan(Req(L(11, 18, 17, 30), tasks));
        Assert.AreEqual(TaskState.Missed, plan.Status["s@20261118"].State);
        Assert.AreEqual(0, Blocks(plan, "s@20261118").Count);
    }

    [TestMethod]
    public void A_passed_occurrence_with_work_done_waits_for_review()
    {
        var tasks = Expanded(Daily());
        var plan = Scheduler.Plan(Req(L(11, 18, 17, 30), tasks, existing: new[] { B("b1", "s@20261118", L(11, 18, 8), L(11, 18, 8, 30)) }));
        Assert.AreEqual(TaskState.AwaitingReview, plan.Status["s@20261118"].State);
    }

    [TestMethod]
    public void Validation_refuses_deadlines_and_waits_on_series()
    {
        var s = Daily();
        s.DeadlineKind = DeadlineKind.EndOfDay;
        s.DeadlineLocal = Today;
        Assert.IsTrue(TaskValidation.Validate(s, new[] { s }).Any(e => e.Contains("no deadline")));
        var t = T("t", 30, waitsFor: new[] { "s" });
        Assert.IsTrue(TaskValidation.Validate(t, new[] { Daily(), t }).Any(e => e.Contains("repeating")));
    }
}
