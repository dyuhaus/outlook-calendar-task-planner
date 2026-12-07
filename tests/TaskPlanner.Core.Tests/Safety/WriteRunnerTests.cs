using TaskPlanner.Core.Identity;
using TaskPlanner.Core.Planning;
using TaskPlanner.Core.Safety;
using TaskPlanner.Core.Tests.Support;

namespace TaskPlanner.Core.Tests.Safety;

/// <summary>SPEC section 8, "Test that proves it", against a simulated calendar that records each attempted write.</summary>
[TestClass]
public class WriteRunnerTests
{
    private static readonly DateTime Now = Utc.At(2026, 11, 18, 19); // 2:00 p.m. New York

    private static GateContext Live(params BookedBlock[] booked) => new()
    {
        DryRun = false, Paused = false, ReadComplete = true, TagsRead = true, Binding = BindingStatus.Match, NowUtc = Now,
        Booked = booked.ToDictionary(b => b.BlockId),
    };

    private static WriteIntent Create(string block, int hour, int minute = 0) => new()
    {
        Kind = WriteKind.Create, BlockId = block, TaskId = "t", StartUtc = Utc.At(2026, 11, 18, hour, minute), EndUtc = Utc.At(2026, 11, 18, hour, minute).AddMinutes(30),
    };

    private static BookedBlock Booked(string block, string ev, int hour) => new() { BlockId = block, TaskId = "t", EventId = ev, StartUtc = Utc.At(2026, 11, 18, hour), EndUtc = Utc.At(2026, 11, 18, hour + 1) };

    private static Task<RunReport> Run(IEnumerable<WriteIntent> intents, GateContext ctx, SimulatedCalendar cal) => WriteRunner.RunAsync(intents.ToList(), ctx, cal, CancellationToken.None);

    [TestMethod]
    public async Task A_create_books_an_event_with_the_blocks_tag()
    {
        var cal = new SimulatedCalendar();
        var report = await Run(new[] { Create("b1", 21) }, Live(), cal);
        Assert.AreEqual(1, report.Succeeded);
        var booked = report.NewlyBooked.Single();
        Assert.AreEqual("b1", booked.BlockId);
        Assert.AreEqual("v1|b1", cal.Events[booked.EventId].Tag);
    }

    [TestMethod]
    public async Task C1_an_external_event_that_looks_like_an_app_block_receives_zero_writes()
    {
        var cal = new SimulatedCalendar();
        cal.Add("lookalike", Utc.At(2026, 11, 18, 21), Utc.At(2026, 11, 18, 22), tag: null, subject: "Same title as a task");
        // A corrupt map entry pointing a block at the lookalike event must still not lead to a write.
        var ctx = Live(Booked("b1", "lookalike", 21));
        var intents = Reconciler.Diff(Array.Empty<PlannedBlock>(), ctx.Booked.Values.ToList(), Now);
        var report = await Run(intents, ctx, cal);
        Assert.AreEqual(0, cal.WriteCount);
        Assert.AreEqual("C1", report.Refused.Single().Value.Rule);
        Assert.IsTrue(cal.Events.ContainsKey("lookalike"));
    }

    [TestMethod]
    public async Task C2_an_app_event_that_gains_an_attendee_is_never_changed_and_is_released()
    {
        var cal = new SimulatedCalendar();
        cal.Add("ev1", Utc.At(2026, 11, 18, 21), Utc.At(2026, 11, 18, 22), "v1|b1", attendees: true);
        var ctx = Live(Booked("b1", "ev1", 21));
        var move = new WriteIntent { Kind = WriteKind.Move, BlockId = "b1", EventId = "ev1", StartUtc = Utc.At(2026, 11, 18, 22), EndUtc = Utc.At(2026, 11, 18, 23) };
        var delete = new WriteIntent { Kind = WriteKind.Delete, BlockId = "b1", EventId = "ev1", StartUtc = Utc.At(2026, 11, 18, 21), EndUtc = Utc.At(2026, 11, 18, 22) };
        var report = await Run(new[] { move, delete }, ctx, cal);
        Assert.AreEqual(0, cal.WriteCount);
        CollectionAssert.Contains(report.Released, "b1");
        Assert.AreEqual(Utc.At(2026, 11, 18, 21), cal.Events["ev1"].Start);
    }

    [TestMethod]
    public async Task C3_a_write_aimed_at_an_event_in_another_calendar_fails_safely()
    {
        var cal = new SimulatedCalendar();
        cal.Add("ev1", Utc.At(2026, 11, 18, 21), Utc.At(2026, 11, 18, 22), "v1|b1", calendar: "secondary");
        var ctx = Live(Booked("b1", "ev1", 21));
        var report = await Run(new[] { new WriteIntent { Kind = WriteKind.Delete, BlockId = "b1", EventId = "ev1", StartUtc = Utc.At(2026, 11, 18, 21) } }, ctx, cal);
        Assert.AreEqual(0, cal.WriteCount);
        Assert.AreEqual("C3", report.Refused.Single().Value.Rule);
    }

    [TestMethod]
    public async Task C4_a_failed_page_means_no_request_at_all()
    {
        var cal = new SimulatedCalendar();
        var ctx = Live();
        ctx.ReadComplete = false;
        var report = await Run(new[] { Create("b1", 21), Create("b2", 22) }, ctx, cal);
        Assert.AreEqual(0, cal.Requests.Count);
        Assert.AreEqual(2, report.Refused.Count);
    }

    [TestMethod]
    public async Task C5_a_timeout_after_a_successful_create_then_a_retry_leaves_exactly_one_event()
    {
        var cal = new SimulatedCalendar { TimeOutAfterCreate = true };
        await Run(new[] { Create("b1", 21) }, Live(), cal);
        Assert.AreEqual(1, cal.Events.Count);

        // Next cycle: the complete read sees the tag, so the retry is refused and nothing is duplicated.
        cal.TimeOutAfterCreate = false;
        var ctx = Live();
        ctx.TagsInCalendar = cal.Events.Values.Select(e => e.Tag!).ToList();
        var retry = await Run(new[] { Create("b1", 21) }, ctx, cal);
        Assert.AreEqual(1, cal.Events.Count);
        Assert.AreEqual("C5", retry.Refused.Single().Value.Rule);
    }

    [TestMethod]
    public async Task C7_a_replan_at_2pm_leaves_every_event_before_2pm_untouched()
    {
        var cal = new SimulatedCalendar();
        cal.Add("morning", Utc.At(2026, 11, 18, 15), Utc.At(2026, 11, 18, 16), "v1|b-morning");
        cal.Add("evening", Utc.At(2026, 11, 18, 21), Utc.At(2026, 11, 18, 22), "v1|b-evening");
        var ctx = Live(Booked("b-morning", "morning", 15), Booked("b-evening", "evening", 21));
        var intents = Reconciler.Diff(Array.Empty<PlannedBlock>(), ctx.Booked.Values.ToList(), Now);
        await Run(intents, ctx, cal);
        Assert.IsTrue(cal.Events.ContainsKey("morning"));
        Assert.IsFalse(cal.Events.ContainsKey("evening"));
        Assert.IsFalse(cal.Requests.Any(r => r.Contains("morning")));
    }

    [TestMethod]
    public async Task C8_a_sign_in_as_a_different_account_produces_zero_writes()
    {
        var cal = new SimulatedCalendar();
        var ctx = Live();
        ctx.Binding = BindingStatus.Mismatch;
        await Run(new[] { Create("b1", 21) }, ctx, cal);
        Assert.AreEqual(0, cal.Requests.Count);
    }

    [TestMethod]
    public async Task C9_a_runaway_plan_stops_at_50_writes_and_pauses()
    {
        var cal = new SimulatedCalendar();
        var intents = Enumerable.Range(0, 60).Select(i => Create("b" + i, 20, 0).With(i)).ToList();
        var report = await Run(intents, Live(), cal);
        Assert.AreEqual(50, cal.WriteCount);
        Assert.IsTrue(report.PausedByCap);
        Assert.AreEqual(10, report.Refused.Count(r => r.Value.Rule == "C9"));
    }

    [TestMethod]
    public async Task C10_zero_writes_while_paused_or_in_dry_run()
    {
        var cal = new SimulatedCalendar();
        var dry = Live();
        dry.DryRun = true;
        await Run(new[] { Create("b1", 21) }, dry, cal);
        var paused = Live();
        paused.Paused = true;
        await Run(new[] { Create("b2", 21) }, paused, cal);
        Assert.AreEqual(0, cal.Requests.Count);
    }

    [TestMethod]
    public async Task C11_a_revoked_consent_produces_zero_further_write_attempts()
    {
        var cal = new SimulatedCalendar { FailWithAuth = true };
        var report = await Run(new[] { Create("b1", 21), Create("b2", 22), Create("b3", 23) }, Live(), cal);
        Assert.AreEqual(1, cal.WriteCount);
        Assert.IsTrue(report.StoppedByAuth);
        Assert.AreEqual(2, report.Refused.Count(r => r.Value.Rule == "C11"));
    }
}

internal static class IntentExtensions
{
    /// <summary>Spreads made-up blocks five minutes apart, all in the future.</summary>
    public static WriteIntent With(this WriteIntent intent, int i)
    {
        intent.StartUtc = intent.StartUtc.AddMinutes(5 * i);
        intent.EndUtc = intent.StartUtc.AddMinutes(30);
        return intent;
    }
}
