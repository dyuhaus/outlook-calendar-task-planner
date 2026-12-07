using TaskPlanner.Core.Safety;
using TaskPlanner.Core.Tests.Support;
using static TaskPlanner.Core.Tests.Safety.PermitTests;

namespace TaskPlanner.Core.Tests.Safety;

/// <summary>Review findings on v0.3.0 before release: the gate reads Pause, the clock and the event as they are at each write.</summary>
[TestClass]
public class GateLiveTests
{
    private static Task<RunReport> Run(GateContext ctx, SimulatedCalendar cal, params WriteIntent[] intents) => WriteRunner.RunAsync(intents, ctx, cal, CancellationToken.None);

    [TestMethod]
    public async Task C10_pause_pressed_during_a_sync_stops_the_remaining_writes()
    {
        var paused = false;
        var cal = new SimulatedCalendar { AfterWrite = () => paused = true };
        var ctx = Live();
        ctx.StopRequested = () => paused;

        var report = await Run(ctx, cal, Create("b1", 21), Create("b2", 22), Create("b3", 23));

        Assert.AreEqual(1, cal.WriteCount);
        Assert.AreEqual(2, report.Refused.Count(r => r.Value.Rule == "C10"));
    }

    [TestMethod]
    public async Task C7_the_gate_reads_the_clock_at_each_write()
    {
        var now = Utc.At(2026, 11, 18, 19);
        var cal = new SimulatedCalendar { AfterWrite = () => now = now.AddMinutes(30) };
        var ctx = Live();
        ctx.Clock = () => now;
        var first = new WriteIntent { Kind = WriteKind.Create, BlockId = "b1", TaskId = "t", StartUtc = Utc.At(2026, 11, 18, 19, 20), EndUtc = Utc.At(2026, 11, 18, 19, 50) };
        var second = new WriteIntent { Kind = WriteKind.Create, BlockId = "b2", TaskId = "t", StartUtc = Utc.At(2026, 11, 18, 19, 25), EndUtc = Utc.At(2026, 11, 18, 19, 55) };

        var report = await Run(ctx, cal, first, second);

        Assert.AreEqual(1, cal.WriteCount);
        Assert.AreEqual("C7", report.Refused.Single().Value.Rule, "by the second write it is 19:30, and b2 starts at 19:25");
    }

    [TestMethod]
    public void C7_nothing_is_written_for_an_event_about_to_start()
    {
        var ctx = Live();
        var soon = new WriteIntent { Kind = WriteKind.Create, BlockId = "b1", TaskId = "t", StartUtc = ctx.NowUtc.AddSeconds(30), EndUtc = ctx.NowUtc.AddMinutes(30) };
        var later = new WriteIntent { Kind = WriteKind.Create, BlockId = "b2", TaskId = "t", StartUtc = ctx.NowUtc.AddMinutes(2), EndUtc = ctx.NowUtc.AddMinutes(32) };
        Assert.AreEqual("C7", SafetyGate.Check(soon, ctx, null).Rule);
        Assert.IsTrue(SafetyGate.Check(later, ctx, null).Allowed);
    }

    [TestMethod]
    public async Task C11_a_401_on_the_re_read_stops_every_further_write()
    {
        var cal = new SimulatedCalendar { ReReadAuthFails = true };
        cal.Add("ev1", Utc.At(2026, 11, 18, 21), Utc.At(2026, 11, 18, 22), "v1|b1");
        var ctx = Live(Booked("b1", "ev1", 21));

        var report = await Run(ctx, cal, Move("b1", "ev1", 22), Create("b2", 23));

        Assert.IsTrue(report.StoppedByAuth);
        Assert.IsTrue(ctx.AuthStopped);
        Assert.AreEqual(0, cal.WriteCount);
        Assert.IsTrue(report.Refused.All(r => r.Value.Rule == "C11"), string.Join(",", report.Refused.Select(r => r.Value.Rule)));
    }

    [TestMethod]
    public async Task A_failed_re_read_writes_nothing_for_that_event()
    {
        var cal = new SimulatedCalendar { ReReadFails = true };
        cal.Add("ev1", Utc.At(2026, 11, 18, 21), Utc.At(2026, 11, 18, 22), "v1|b1");
        var report = await Run(Live(Booked("b1", "ev1", 21)), cal, Delete("b1", "ev1", 21));
        Assert.AreEqual(0, cal.WriteCount);
        Assert.AreEqual("C4", report.Refused.Single().Value.Rule);
    }

    [TestMethod]
    public async Task An_event_changed_in_outlook_after_the_read_is_left_alone_and_pinned()
    {
        var cal = new SimulatedCalendar();
        cal.Add("ev1", Utc.At(2026, 11, 18, 22), Utc.At(2026, 11, 18, 23), "v1|b1"); // the owner moved it from 21:00
        var booked = new List<BookedBlock> { Booked("b1", "ev1", 21) };
        var ctx = Live(booked.ToArray());

        var report = await Run(ctx, cal, Move("b1", "ev1", 20));

        Assert.AreEqual(0, cal.WriteCount, "the owner's change wins");
        Assert.AreEqual("b1", report.Refused.Single().Key.BlockId);
        Assert.AreEqual(Utc.At(2026, 11, 18, 22), report.ChangedSinceRead.Single().StartUtc);
        EventMap.Apply(booked, report);
        Assert.IsTrue(booked.Single().Pinned);
        Assert.AreEqual(Utc.At(2026, 11, 18, 22), booked.Single().StartUtc);
    }

    [TestMethod]
    public void A_pinned_block_is_never_moved_even_if_a_plan_asks()
    {
        var pinned = Booked("b1", "ev1", 21);
        pinned.Pinned = true;
        var d = SafetyGate.Check(Move("b1", "ev1", 22), Live(pinned), Ev("ev1", "b1", 21));
        Assert.IsFalse(d.Allowed);
        Assert.AreEqual("C1", d.Rule);
        Assert.IsTrue(SafetyGate.Check(Delete("b1", "ev1", 21), Live(pinned), Ev("ev1", "b1", 21)).Allowed, "a pinned block of a Done task may still be deleted");
    }
}
