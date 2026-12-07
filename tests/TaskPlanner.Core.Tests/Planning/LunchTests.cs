using TaskPlanner.Core.Planning;
using static TaskPlanner.Core.Tests.Planning.SchedulerTests;

namespace TaskPlanner.Core.Tests.Planning;

/// <summary>SPEC section 9, Lunch: fixed time, refused over a meeting, other work planned around it, never moved by the app.</summary>
[TestClass]
public class LunchTests
{
    private static TaskItem LunchAt(int hour, int minute = 0, int minutes = 60) =>
        Lunch.Create("1", L(11, 18, hour, minute), L(11, 18, hour, minute).AddMinutes(minutes), L(11, 18, 7));

    [TestMethod]
    public void Lunch_is_placed_at_its_time_once()
    {
        var plan = Scheduler.Plan(Req(L(11, 18, 7, 55), new[] { LunchAt(12) }));
        Assert.AreEqual((L(11, 18, 12), L(11, 18, 13)), Blocks(plan, "lunch-1").Single());
        Assert.AreEqual(TaskState.Scheduled, plan.Status["lunch-1"].State);
    }

    [TestMethod]
    public void Other_work_is_planned_around_lunch_with_the_meeting_buffer()
    {
        var plan = Scheduler.Plan(Req(L(11, 18, 11, 0), new[] { LunchAt(12), T("a", 120) }));
        var a = Blocks(plan, "a");
        Assert.IsFalse(a.Any(b => b.S < L(11, 18, 13, 5) && L(11, 18, 11, 55) < b.E), string.Join(", ", a));
    }

    [TestMethod]
    public void Replanning_keeps_lunch_where_it_is_with_the_same_block()
    {
        var first = Scheduler.Plan(Req(L(11, 18, 7, 55), new[] { LunchAt(12) }));
        var existing = first.Blocks.ToList();
        var second = Scheduler.Plan(Req(L(11, 18, 9), new[] { LunchAt(12), T("a", 240, Priority.High) }, existing: existing));
        var lunch = second.Blocks.Single(b => b.TaskId == "lunch-1");
        Assert.AreEqual(existing.Single().BlockId, lunch.BlockId);
        Assert.AreEqual(L(11, 18, 12), lunch.StartUtc);
    }

    [TestMethod]
    public void A_lunch_moved_in_Outlook_keeps_its_new_time_and_frees_the_old_one()
    {
        var moved = new PlannedBlock { BlockId = "bl", TaskId = "lunch-1", StartUtc = L(11, 18, 13), EndUtc = L(11, 18, 14), Fixed = true };
        var plan = Scheduler.Plan(Req(L(11, 18, 7, 55), new[] { LunchAt(12) }, existing: new[] { moved }));
        Assert.AreEqual((L(11, 18, 13), L(11, 18, 14)), Blocks(plan, "lunch-1").Single());
    }

    [TestMethod]
    public void A_done_or_past_lunch_is_not_placed()
    {
        var done = LunchAt(12);
        done.Done = true;
        Assert.AreEqual(0, Blocks(Scheduler.Plan(Req(L(11, 18, 7, 55), new[] { done })), "lunch-1").Count);
        Assert.AreEqual(0, Blocks(Scheduler.Plan(Req(L(11, 18, 13, 30), new[] { LunchAt(12) })), "lunch-1").Count);
    }

    [TestMethod]
    public void Check_refuses_overlap_with_a_meeting_another_lunch_or_a_started_time()
    {
        var busy = new[] { (L(11, 18, 12, 30), L(11, 18, 13)) };
        Assert.IsNotNull(Lunch.Check(L(11, 18, 12), L(11, 18, 13), L(11, 18, 9), busy, Array.Empty<TaskItem>()));
        Assert.IsNotNull(Lunch.Check(L(11, 18, 11), L(11, 18, 12), L(11, 18, 9), Array.Empty<(DateTime, DateTime)>(), new[] { LunchAt(11, 30) }));
        Assert.IsNotNull(Lunch.Check(L(11, 18, 8), L(11, 18, 9), L(11, 18, 9), Array.Empty<(DateTime, DateTime)>(), Array.Empty<TaskItem>()));
        Assert.IsNull(Lunch.Check(L(11, 18, 11), L(11, 18, 12), L(11, 18, 9), busy, Array.Empty<TaskItem>()));
        // Within the gate's 1-minute start margin counts as started (C7), so such a lunch could never be booked.
        Assert.IsNotNull(Lunch.Check(L(11, 18, 11), L(11, 18, 12), L(11, 18, 11).AddSeconds(-30), Array.Empty<(DateTime, DateTime)>(), Array.Empty<TaskItem>()));
    }

    [TestMethod]
    public void Lunch_is_recognised_by_id_prefix_and_times()
    {
        Assert.IsTrue(Lunch.Is(LunchAt(12)));
        Assert.IsFalse(Lunch.Is(T("lunch-but-a-task", 30)));
    }

    [TestMethod]
    public void Old_lunches_are_dropped_after_30_days()
    {
        var tasks = new List<TaskItem> { LunchAt(12) };
        Assert.IsFalse(Series.Refresh(tasks, new DateTime(2026, 12, 1), new PlanningRules()).Any);
        Series.Refresh(tasks, new DateTime(2027, 1, 1), new PlanningRules());
        Assert.AreEqual(0, tasks.Count);
    }
}
