using TaskPlanner.Core.Identity;
using TaskPlanner.Core.Safety;
using TaskPlanner.Core.Tests.Support;

namespace TaskPlanner.Core.Tests.Safety;

/// <summary>SPEC section 8: one test per control for the gate's decision.</summary>
[TestClass]
public class SafetyGateTests
{
    private static readonly DateTime Now = Utc.At(2026, 11, 18, 19);

    private static GateContext Live(params BookedBlock[] booked) => new()
    {
        DryRun = false, Paused = false, ReadComplete = true, TagsRead = true, Binding = BindingStatus.Match, NowUtc = Now,
        Booked = booked.ToDictionary(b => b.BlockId),
        RequireTagLookup = false, // direct gate checks; the look for the tag before a create is covered by its own tests
    };

    private static BookedBlock Booked(string block, string ev, int hour) => new() { BlockId = block, TaskId = "t", EventId = ev, StartUtc = Utc.At(2026, 11, 18, hour), EndUtc = Utc.At(2026, 11, 18, hour + 1) };

    private static WriteIntent Create(string block, int hour) => new() { Kind = WriteKind.Create, BlockId = block, TaskId = "t", StartUtc = Utc.At(2026, 11, 18, hour), EndUtc = Utc.At(2026, 11, 18, hour + 1) };

    private static WriteIntent Move(string block, string ev, int toHour) => new() { Kind = WriteKind.Move, BlockId = block, TaskId = "t", EventId = ev, StartUtc = Utc.At(2026, 11, 18, toHour), EndUtc = Utc.At(2026, 11, 18, toHour + 1) };

    private static LiveEvent Ev(string id, string? tag, int hour, bool attendees = false) => new() { EventId = id, OwnershipTag = tag, StartUtc = Utc.At(2026, 11, 18, hour), EndUtc = Utc.At(2026, 11, 18, hour + 1), HasAttendees = attendees };

    private static void Refused(GateDecision d, string rule)
    {
        Assert.IsFalse(d.Allowed);
        Assert.AreEqual(rule, d.Rule, d.Reason);
    }

    [TestMethod]
    public void C5_a_create_needs_the_look_for_its_tag_to_have_found_nothing()
    {
        var ctx = Live();
        ctx.RequireTagLookup = true;
        Refused(SafetyGate.Check(Create("b1", 21), ctx, null), "C5");
        ctx.TagLookedUpAbsent.Add("b2");
        Refused(SafetyGate.Check(Create("b1", 21), ctx, null), "C5");
        var allowed = SafetyGate.Check(Create("b2", 21), ctx, null);
        Assert.IsTrue(allowed.Allowed);
        Assert.IsNotNull(allowed.Permit);
        Assert.IsTrue(new GateContext().RequireTagLookup, "on by default");
    }

    private static WriteIntent Rename(string block, string ev, int hour) => new() { Kind = WriteKind.Rename, BlockId = block, TaskId = "t", EventId = ev, StartUtc = Utc.At(2026, 11, 18, hour), EndUtc = Utc.At(2026, 11, 18, hour + 1), SubjectHash = "h" };

    [TestMethod]
    public void A_rename_passes_the_same_rules_as_a_move_and_changes_no_time()
    {
        var ctx = Live(Booked("b1", "ev1", 21));
        var ok = SafetyGate.Check(Rename("b1", "ev1", 21), ctx, Ev("ev1", "v1|b1", 21));
        Assert.IsTrue(ok.Allowed);
        Assert.AreEqual("PATCH", ok.Permit!.Method);
        Refused(SafetyGate.Check(Rename("b1", "ev1", 22), ctx, Ev("ev1", "v1|b1", 21)), "C1"); // a rename never carries a new time
        Refused(SafetyGate.Check(Rename("b1", "ev9", 21), ctx, Ev("ev9", "v1|b1", 21)), "C1");
        Refused(SafetyGate.Check(Rename("b1", "ev1", 21), ctx, Ev("ev1", "v1|other", 21)), "C1");
        Refused(SafetyGate.Check(Rename("b1", "ev1", 21), ctx, Ev("ev1", "v1|b1", 21, attendees: true)), "C2");
        Refused(SafetyGate.Check(Rename("b1", "ev1", 21), ctx, null), "C3");
        var started = Live(Booked("b1", "ev1", Now.Hour));
        Refused(SafetyGate.Check(Rename("b1", "ev1", Now.Hour), started, Ev("ev1", "v1|b1", Now.Hour)), "C7");
        var dry = Live(Booked("b1", "ev1", 21));
        dry.DryRun = true;
        Refused(SafetyGate.Check(Rename("b1", "ev1", 21), dry, Ev("ev1", "v1|b1", 21)), "C10");
    }

    [TestMethod]
    public void A_future_create_and_a_proven_move_are_allowed()
    {
        Assert.IsTrue(SafetyGate.Check(Create("b1", 21), Live(), null).Allowed);
        var ctx = Live(Booked("b1", "ev1", 21));
        Assert.IsTrue(SafetyGate.Check(Move("b1", "ev1", 22), ctx, Ev("ev1", "v1|b1", 21)).Allowed);
    }

    [TestMethod]
    public void C10_dry_run_and_pause_refuse_everything()
    {
        var dry = Live();
        dry.DryRun = true;
        Refused(SafetyGate.Check(Create("b1", 21), dry, null), "C10");
        var paused = Live();
        paused.Paused = true;
        Refused(SafetyGate.CheckCycle(paused), "C10");
    }

    [TestMethod]
    public void C11_after_a_401_or_403_nothing_is_written()
    {
        var ctx = Live();
        ctx.AuthStopped = true;
        Refused(SafetyGate.Check(Create("b1", 21), ctx, null), "C11");
    }

    [TestMethod]
    [DataRow(BindingStatus.Mismatch)]
    [DataRow(BindingStatus.NotBound)]
    public void C8_wrong_or_unbound_account_writes_nothing(BindingStatus binding)
    {
        var ctx = Live();
        ctx.Binding = binding;
        Refused(SafetyGate.Check(Create("b1", 21), ctx, null), "C8");
    }

    [TestMethod]
    public void C4_a_partial_read_or_a_read_without_tags_writes_nothing()
    {
        var partial = Live();
        partial.ReadComplete = false;
        Refused(SafetyGate.Check(Create("b1", 21), partial, null), "C4");
        var untagged = Live();
        untagged.TagsRead = false;
        Refused(SafetyGate.Check(Create("b1", 21), untagged, null), "C4");
    }

    [TestMethod]
    public void C9_the_51st_write_of_a_sync_is_refused()
    {
        var ctx = Live();
        ctx.WritesThisCycle = 50;
        Refused(SafetyGate.Check(Create("b1", 21), ctx, null), "C9");
    }

    [TestMethod]
    public void C5_no_create_when_the_blocks_tag_is_already_in_the_calendar()
    {
        var ctx = Live();
        ctx.TagsInCalendar = new[] { "v1|b1" };
        Refused(SafetyGate.Check(Create("b1", 21), ctx, null), "C5");
    }

    [TestMethod]
    public void C7_nothing_is_created_moved_or_deleted_in_the_past()
    {
        Refused(SafetyGate.Check(Create("b1", 18), Live(), null), "C7");
        var ctx = Live(Booked("b1", "ev1", 18));
        Refused(SafetyGate.Check(Move("b1", "ev1", 22), ctx, Ev("ev1", "v1|b1", 18)), "C7");
        var future = Live(Booked("b2", "ev2", 21));
        Refused(SafetyGate.Check(Move("b2", "ev2", 17), future, Ev("ev2", "v1|b2", 21)), "C7");
        var delete = new WriteIntent { Kind = WriteKind.Delete, BlockId = "b1", EventId = "ev1", StartUtc = Utc.At(2026, 11, 18, 18), EndUtc = Utc.At(2026, 11, 18, 19) };
        Refused(SafetyGate.Check(delete, ctx, Ev("ev1", "v1|b1", 18)), "C7");
    }

    [TestMethod]
    public void C1_a_move_needs_the_event_map_and_the_matching_tag_on_the_event_itself()
    {
        Refused(SafetyGate.Check(Move("b1", "ev1", 22), Live(), Ev("ev1", "v1|b1", 21)), "C1");
        var ctx = Live(Booked("b1", "ev1", 21));
        Refused(SafetyGate.Check(Move("b1", "ev1", 22), ctx, Ev("ev1", null, 21)), "C1");
        Refused(SafetyGate.Check(Move("b1", "ev1", 22), ctx, Ev("ev1", "v1|other", 21)), "C1");
        Refused(SafetyGate.Check(Move("b1", "ev-x", 22), ctx, Ev("ev-x", "v1|b1", 21)), "C1");
    }

    [TestMethod]
    public void C3_an_event_not_found_in_the_primary_calendar_is_not_written()
    {
        var ctx = Live(Booked("b1", "ev1", 21));
        Refused(SafetyGate.Check(Move("b1", "ev1", 22), ctx, null), "C3");
    }

    [TestMethod]
    public void C2_an_event_with_attendees_is_released_never_changed()
    {
        var ctx = Live(Booked("b1", "ev1", 21));
        Refused(SafetyGate.Check(Move("b1", "ev1", 22), ctx, Ev("ev1", "v1|b1", 21, attendees: true)), "C2");
    }
}
