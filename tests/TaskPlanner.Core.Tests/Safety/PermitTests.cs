using TaskPlanner.Core.Identity;
using TaskPlanner.Core.Safety;
using TaskPlanner.Core.Tests.Support;

namespace TaskPlanner.Core.Tests.Safety;

/// <summary>SPEC 0.11: every write needs a single-use permit from the gate; Preview allows only the two confirmed user actions (C10).</summary>
[TestClass]
public class PermitTests
{
    private static readonly DateTime Now = Utc.At(2026, 11, 18, 19);

    internal static GateContext Live(params BookedBlock[] booked) => new()
    {
        DryRun = false, Paused = false, ReadComplete = true, TagsRead = true, Binding = BindingStatus.Match, NowUtc = Now,
        Booked = booked.ToDictionary(b => b.BlockId),
        RequireTagLookup = false, // direct gate checks; the look for the tag before a create is covered by its own tests
    };

    internal static BookedBlock Booked(string block, string ev, int hour, string task = "t") => new() { BlockId = block, TaskId = task, EventId = ev, StartUtc = Utc.At(2026, 11, 18, hour), EndUtc = Utc.At(2026, 11, 18, hour).AddHours(1) };

    internal static WriteIntent Create(string block, int hour, string task = "t") => new() { Kind = WriteKind.Create, BlockId = block, TaskId = task, StartUtc = Utc.At(2026, 11, 18, hour), EndUtc = Utc.At(2026, 11, 18, hour).AddHours(1) };

    internal static WriteIntent Move(string block, string ev, int toHour, string task = "t") => new() { Kind = WriteKind.Move, BlockId = block, TaskId = task, EventId = ev, StartUtc = Utc.At(2026, 11, 18, toHour), EndUtc = Utc.At(2026, 11, 18, toHour).AddHours(1) };

    internal static WriteIntent Delete(string block, string ev, int hour, string task = "t") => new() { Kind = WriteKind.Delete, BlockId = block, TaskId = task, EventId = ev, StartUtc = Utc.At(2026, 11, 18, hour), EndUtc = Utc.At(2026, 11, 18, hour).AddHours(1) };

    internal static LiveEvent Ev(string id, string block, int hour) => new() { EventId = id, OwnershipTag = "v1|" + block, StartUtc = Utc.At(2026, 11, 18, hour), EndUtc = Utc.At(2026, 11, 18, hour).AddHours(1) };

    /// <summary>A permit as the gate issues it, for tests of the writer and its guard.</summary>
    internal static WritePermit PermitFor(WriteIntent intent)
    {
        if (intent.Kind == WriteKind.Create)
        {
            return SafetyGate.Check(intent, Live(), null).Permit!;
        }

        var hour = 23;
        var ctx = Live(new BookedBlock { BlockId = intent.BlockId, TaskId = intent.TaskId, EventId = intent.EventId!, StartUtc = Utc.At(2026, 11, 18, hour), EndUtc = Utc.At(2026, 11, 18, hour).AddHours(1) });
        return SafetyGate.Check(intent, ctx, Ev(intent.EventId!, intent.BlockId, hour)).Permit!;
    }

    [TestMethod]
    public void An_allowed_create_carries_a_permit_for_exactly_that_create()
    {
        var d = SafetyGate.Check(Create("b1", 21), Live(), null);
        Assert.IsTrue(d.Allowed);
        var p = d.Permit!;
        Assert.AreEqual(WriteKind.Create, p.Kind);
        Assert.AreEqual("POST", p.Method);
        Assert.AreEqual("b1", p.BlockId);
        Assert.IsTrue(p.Matches("POST", "/v1.0/me/calendar/events"));
        Assert.IsFalse(p.Matches("POST", "/v1.0/me/calendar/events/x"));
        Assert.IsFalse(p.Matches("PATCH", "/v1.0/me/calendar/events"));
        Assert.IsFalse(p.Matches("POST", "/v1.0/me/calendars/other/events"));
    }

    [TestMethod]
    public void A_move_or_delete_permit_matches_only_its_own_event()
    {
        var ctx = Live(Booked("b1", "ev1", 21));
        var move = SafetyGate.Check(Move("b1", "ev1", 22), ctx, Ev("ev1", "b1", 21)).Permit!;
        Assert.AreEqual("PATCH", move.Method);
        Assert.IsTrue(move.Matches("PATCH", "/v1.0/me/calendar/events/ev1"));
        Assert.IsFalse(move.Matches("PATCH", "/v1.0/me/calendar/events/ev2"));
        Assert.IsFalse(move.Matches("DELETE", "/v1.0/me/calendar/events/ev1"));
        var delete = SafetyGate.Check(Delete("b1", "ev1", 21), ctx, Ev("ev1", "b1", 21)).Permit!;
        Assert.AreEqual("DELETE", delete.Method);
        Assert.IsTrue(delete.Matches("DELETE", "/v1.0/me/calendar/events/ev1"));
    }

    [TestMethod]
    public void A_refused_write_has_no_permit()
    {
        var dry = Live();
        dry.DryRun = true;
        Assert.IsNull(SafetyGate.Check(Create("b1", 21), dry, null).Permit);
        Assert.IsNull(SafetyGate.Check(Create("b1", 18), Live(), null).Permit, "C7");
    }

    [TestMethod]
    public void A_permit_allows_a_few_retries_and_nothing_once_finished()
    {
        var p = SafetyGate.Check(Create("b1", 21), Live(), null).Permit!;
        Assert.IsFalse(p.IsFinished);
        for (var i = 0; i < WritePermit.MaxSends; i++)
        {
            Assert.IsTrue(p.TryUse(), "send " + (i + 1));
        }

        Assert.IsFalse(p.TryUse(), "no more sends than the retry budget");
        var q = SafetyGate.Check(Create("b2", 21), Live(), null).Permit!;
        Assert.IsTrue(q.TryUse());
        q.Finish();
        Assert.IsTrue(q.IsFinished);
        Assert.IsFalse(q.TryUse(), "a finished permit is spent");
    }

    [TestMethod]
    public void C10_preview_refuses_scheduler_writes_and_allows_only_the_write_test_event()
    {
        var ctx = Live();
        ctx.DryRun = true;
        Assert.AreEqual("C10", SafetyGate.Check(Create("b1", 21), ctx, null).Rule, "a scheduler write in Preview");

        ctx.Action = UserAction.WriteTest;
        ctx.WriteTestBlockId = WriteTest.BlockIdPrefix + "1";
        Assert.IsTrue(SafetyGate.Check(Create(WriteTest.BlockIdPrefix + "1", 21, WriteTest.TaskId), ctx, null).Allowed);
        Assert.AreEqual("C10", SafetyGate.Check(Create("b1", 21), ctx, null).Rule, "the write test touches only its own event");
        Assert.AreEqual("C10", SafetyGate.Check(Create(WriteTest.BlockIdPrefix + "2", 21, WriteTest.TaskId), ctx, null).Rule, "and only this run's event");

        ctx.Paused = true;
        Assert.AreEqual("C10", SafetyGate.Check(Create(WriteTest.BlockIdPrefix + "1", 21, WriteTest.TaskId), ctx, null).Rule, "Pause blocks the write test too");
    }

    [TestMethod]
    public void C10_preview_removal_may_only_delete()
    {
        var ctx = Live(Booked("b1", "ev1", 21), Booked("b2", "ev2", 22));
        ctx.DryRun = true;
        ctx.Action = UserAction.RemoveFutureEvents;
        Assert.IsTrue(SafetyGate.Check(Delete("b1", "ev1", 21), ctx, Ev("ev1", "b1", 21)).Allowed);
        Assert.AreEqual("C10", SafetyGate.Check(Move("b2", "ev2", 23), ctx, Ev("ev2", "b2", 22)).Rule);
        Assert.AreEqual("C10", SafetyGate.Check(Create("b3", 21), ctx, null).Rule);
        Assert.AreEqual("C1", SafetyGate.Check(Delete("other", "ev9", 21), ctx, Ev("ev9", "other", 21)).Rule, "removal still deletes only the app's own mapped events");

        ctx.Paused = true;
        Assert.AreEqual("C10", SafetyGate.Check(Delete("b1", "ev1", 21), ctx, Ev("ev1", "b1", 21)).Rule, "Pause blocks removal too");
    }

    [TestMethod]
    public async Task The_runner_hands_each_write_its_permit_and_reports_what_outlook_confirmed()
    {
        var cal = new SimulatedCalendar();
        cal.Add("evA", Utc.At(2026, 11, 18, 21), Utc.At(2026, 11, 18, 22), "v1|b1");
        cal.Add("evB", Utc.At(2026, 11, 18, 22), Utc.At(2026, 11, 18, 23), "v1|b2");
        var ctx = Live(Booked("b1", "evA", 21), Booked("b2", "evB", 22), Booked("b3", "gone", 23));
        var intents = new[] { Move("b1", "evA", 20), Delete("b2", "evB", 22), Create("b4", 21) };

        var report = await WriteRunner.RunAsync(intents, ctx, cal, CancellationToken.None);

        Assert.AreEqual(3, report.Succeeded);
        Assert.AreEqual("b1", report.Moved.Single().BlockId);
        Assert.AreEqual("b2", report.Deleted.Single().BlockId);
        Assert.AreEqual("b4", report.NewlyBooked.Single().BlockId);
        Assert.AreEqual(Utc.At(2026, 11, 18, 20), cal.Events["evA"].Start);
        Assert.IsFalse(cal.Events.ContainsKey("evB"));
    }
}
