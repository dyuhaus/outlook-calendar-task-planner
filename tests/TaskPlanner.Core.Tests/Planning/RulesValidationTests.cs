using TaskPlanner.Core.Planning;

namespace TaskPlanner.Core.Tests.Planning;

/// <summary>Settings › Work schedule and Planning rules refuse values the scheduler cannot work with.</summary>
[TestClass]
public class RulesValidationTests
{
    private static IReadOnlyList<string> Check(Action<PlanningRules> change)
    {
        var rules = new PlanningRules();
        change(rules);
        return RulesValidation.Validate(rules);
    }

    [TestMethod]
    public void The_defaults_are_valid() => Assert.AreEqual(0, RulesValidation.Validate(new PlanningRules()).Count);

    [TestMethod]
    public void Bad_values_are_refused_with_a_reason()
    {
        Assert.AreEqual(1, Check(r => r.WorkDays.Clear()).Count, "no work days");
        Assert.AreEqual(1, Check(r => r.DayEndMinutes = r.DayStartMinutes).Count, "day ends when it starts");
        Assert.AreEqual(1, Check(r => { r.DayStartMinutes = 9 * 60; r.DayEndMinutes = 9 * 60 + 20; }).Count, "day shorter than the shortest block");
        Assert.AreEqual(1, Check(r => r.DayEndMinutes = 24 * 60 + 15).Count, "day ends after midnight");
        Assert.AreEqual(1, Check(r => r.MinBlockMinutes = 10).Count, "shortest block under 15");
        Assert.AreEqual(1, Check(r => { r.MinBlockMinutes = 60; r.MaxBlockMinutes = 45; }).Count, "shortest longer than longest");
        Assert.AreEqual(1, Check(r => r.MaxBlockMinutes = 300).Count, "longest block over 4 h");
        Assert.AreEqual(1, Check(r => r.GapMinutes = -5).Count, "negative gap");
        Assert.AreEqual(1, Check(r => r.MeetingBufferMinutes = 90).Count, "buffer over 60");
        Assert.AreEqual(1, Check(r => r.KeepFreePercent = 60).Count, "keep free over 50 %");
        Assert.AreEqual(1, Check(r => r.ProtectMinutes = 200).Count, "protection over 2 h");
    }
}
