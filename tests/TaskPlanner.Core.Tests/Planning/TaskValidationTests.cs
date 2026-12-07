using TaskPlanner.Core.Planning;

namespace TaskPlanner.Core.Tests.Planning;

[TestClass]
public class TaskValidationTests
{
    private static TaskItem T(string id, int minutes = 60, params string[] waitsFor) =>
        new() { Id = id, Title = "Task " + id, EstimateMinutes = minutes, WaitsFor = waitsFor.ToList() };

    [TestMethod]
    public void A_complete_task_is_valid() => Assert.AreEqual(0, TaskValidation.Validate(T("a"), new[] { T("a") }).Count);

    [TestMethod]
    [DataRow("")]
    [DataRow("   ")]
    public void A_title_is_required(string title)
    {
        var t = T("a");
        t.Title = title;
        Assert.AreEqual(1, TaskValidation.Validate(t, new[] { t }).Count);
    }

    [TestMethod]
    public void Titles_are_at_most_200_characters()
    {
        var t = T("a");
        t.Title = new string('x', 201);
        Assert.AreEqual(1, TaskValidation.Validate(t, new[] { t }).Count);
    }

    [TestMethod]
    [DataRow(0)]
    [DataRow(10)]
    [DataRow(50)]
    [DataRow(540)]
    public void Estimates_are_15_minute_steps_from_15_minutes_to_8_h_45_m(int minutes)
        => Assert.AreEqual(1, TaskValidation.Validate(T("a", minutes), new[] { T("a", minutes) }).Count);

    [TestMethod]
    [DataRow(15)]
    [DataRow(525)]
    public void The_estimate_limits_are_allowed(int minutes) => Assert.AreEqual(0, TaskValidation.Validate(T("a", minutes), new[] { T("a", minutes) }).Count);

    [TestMethod]
    public void A_task_cannot_wait_for_itself_or_an_unknown_task()
    {
        Assert.AreEqual(1, TaskValidation.Validate(T("a", 60, "a"), new[] { T("a", 60, "a") }).Count);
        Assert.AreEqual(1, TaskValidation.Validate(T("a", 60, "zzz"), new[] { T("a", 60, "zzz") }).Count);
    }

    [TestMethod]
    public void Circular_waits_are_rejected()
    {
        var a = T("a", 60, "c");
        var b = T("b", 60, "a");
        var c = T("c", 60, "b");
        Assert.AreEqual(1, TaskValidation.Validate(a, new[] { a, b, c }).Count);
        var b2 = T("b", 60, "a");
        Assert.AreEqual(1, TaskValidation.Validate(b2, new[] { T("a", 60, "b"), b2 }).Count);
    }

    [TestMethod]
    public void A_deadline_needs_its_date()
    {
        var t = T("a");
        t.DeadlineKind = DeadlineKind.At;
        Assert.AreEqual(1, TaskValidation.Validate(t, new[] { t }).Count);
        t.DeadlineLocal = new DateTime(2026, 11, 18, 15, 30, 0);
        Assert.AreEqual(0, TaskValidation.Validate(t, new[] { t }).Count);
    }
}
