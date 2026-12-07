using TaskPlanner.Core.Planning;
using static TaskPlanner.Core.Tests.Planning.SchedulerTests;

namespace TaskPlanner.Core.Tests.Planning;

[TestClass]
public class MorningReviewTests
{
    private static readonly DayOfWeek[] Work = { DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday };

    [TestMethod]
    public void Due_once_per_work_day()
    {
        var wed = new DateTime(2026, 11, 18);
        Assert.IsTrue(MorningReview.Due(null, wed, Work));
        Assert.IsTrue(MorningReview.Due(wed.AddDays(-1), wed, Work));
        Assert.IsFalse(MorningReview.Due(wed, wed, Work));
        Assert.IsFalse(MorningReview.Due(null, new DateTime(2026, 11, 21), Work), "Saturday is not a work day");
    }

    [TestMethod]
    public void Lists_tasks_whose_time_has_passed_but_not_lunch_or_done()
    {
        var tasks = new[] { T("a", 30), Lunch.Create("1", L(11, 17, 12), L(11, 17, 13), L(11, 17, 7)), T("d", 30, done: true) };
        var plan = Scheduler.Plan(Req(L(11, 18, 7, 55), tasks, existing: new[]
        {
            B("b1", "a", L(11, 17, 8), L(11, 17, 8, 30)),
            B("b2", "lunch-1", L(11, 17, 12), L(11, 17, 13)),
        }));
        CollectionAssert.AreEqual(new[] { "a" }, MorningReview.TasksToReview(plan.Status, tasks).ToArray());
    }
}
