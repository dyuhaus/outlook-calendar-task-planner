using TaskPlanner.Core.Calendar;
using TaskPlanner.Core.Planning;
using TaskPlanner.Core.Safety;
using TaskPlanner.Core.Tests.Support;
using static TaskPlanner.Core.Tests.Planning.SchedulerTests;

namespace TaskPlanner.Core.Tests.Safety;

/// <summary>SPEC section 9, "Changes made in Outlook", and C5 across restarts: the event map follows what the owner did in Outlook.</summary>
[TestClass]
public class EventMapTests
{
    private static readonly DateTime Now = L(11, 18, 7, 55);
    private static readonly UtcRange Window = CalendarWindow.NextDays(Now, Zones.NewYork, 14);

    private static BookedBlock Bk(string block, string ev, DateTime s, DateTime e) => new() { BlockId = block, TaskId = "t", EventId = ev, StartUtc = s, EndUtc = e };

    private static CalendarEvent Tagged(string ev, string block, DateTime s, DateTime e) => new(ev, s, e, FreeBusyStatus.Busy, false, false, EventKind.SingleInstance, "v1|" + block);

    private static Dictionary<string, string> Planned(params string[] blocks) => blocks.ToDictionary(b => b, _ => "t");

    private static CalendarEvent Untagged(string ev, DateTime s, DateTime e) => new(ev, s, e, FreeBusyStatus.Busy, false, false, EventKind.SingleInstance, null);

    // Gate 3 log, 2026-12-07: the read did not recognise the app's 10 booked events, so they counted as busy time and every
    // sync moved every block away from its own appointment. The read must recognise them by ID or by tag (v0.3.2).
    [TestMethod]
    public void The_apps_event_read_back_under_another_id_is_recognised_by_its_tag()
    {
        var booked = new List<BookedBlock> { Bk("b1", "ev1", L(11, 18, 9), L(11, 18, 10)) };
        var read = new[] { Tagged("view-ev1", "b1", L(11, 18, 9), L(11, 18, 10)), Untagged("m1", L(11, 18, 11), L(11, 18, 12)) };

        var match = EventMap.Match(booked, read);
        Assert.AreEqual(1, match.TagOnly);
        Assert.IsFalse(match.TagsMissing);
        Assert.AreEqual(0, EventMap.MissingFromRead(booked, read, Window).Count, "nothing to re-read");
        CollectionAssert.AreEqual(new[] { "m1" }, EventMap.Meetings(read, booked).Select(e => e.Id).ToArray(), "its own appointment is not busy time");
        var changes = EventMap.FollowOutlook(booked, read, Window, Planned("b1"));
        Assert.AreEqual(0, changes.MovedInOutlook.Count + changes.DeletedInOutlook.Count + changes.Adopted.Count);
        Assert.AreEqual("ev1", booked[0].EventId, "writes keep the ID Outlook gave at creation: C1 checks it on the re-read");
    }

    [TestMethod]
    public void The_apps_event_read_back_without_its_tag_is_recognised_by_its_id_and_the_missing_tag_is_reported()
    {
        var booked = new List<BookedBlock> { Bk("b1", "ev1", L(11, 18, 9), L(11, 18, 10)) };
        var read = new[] { Untagged("ev1", L(11, 18, 9), L(11, 18, 10)) };

        var match = EventMap.Match(booked, read);
        Assert.AreEqual(1, match.IdOnly);
        Assert.IsTrue(match.TagsMissing, "the tag lookup before a create (C5) cannot see this read's tags");
        Assert.AreEqual(0, EventMap.MissingFromRead(booked, read, Window).Count);
        Assert.AreEqual(0, EventMap.Meetings(read, booked).Count);
    }

    [TestMethod]
    public void A_move_in_outlook_is_followed_when_the_read_shows_the_event_under_another_id()
    {
        var booked = new List<BookedBlock> { Bk("b1", "ev1", L(11, 18, 9), L(11, 18, 10)) };
        var read = new[] { Tagged("view-ev1", "b1", L(11, 18, 15), L(11, 18, 16)) };

        var changes = EventMap.FollowOutlook(booked, read, Window, Planned("b1"));

        CollectionAssert.AreEqual(new[] { "b1" }, changes.MovedInOutlook);
        Assert.AreEqual(L(11, 18, 15), booked[0].StartUtc);
        Assert.IsTrue(booked[0].Pinned);
        Assert.AreEqual("ev1", booked[0].EventId);
    }

    [TestMethod]
    public void Nothing_is_concluded_from_two_events_with_one_tag_or_from_the_booked_id_with_another_blocks_tag()
    {
        var booked = new List<BookedBlock> { Bk("b1", "ev1", L(11, 18, 9), L(11, 18, 10)), Bk("b2", "ev2", L(11, 18, 13), L(11, 18, 14)) };
        var read = new[]
        {
            Tagged("x1", "b1", L(11, 18, 9), L(11, 18, 10)), Tagged("x2", "b1", L(11, 18, 15), L(11, 18, 16)), // a copy made in Outlook keeps the tag
            Tagged("ev2", "b9", L(11, 18, 13), L(11, 18, 14)),
        };

        var match = EventMap.Match(booked, read);
        Assert.AreEqual(2, match.Unmatched);
        CollectionAssert.AreEquivalent(new[] { "b1", "b2" }, EventMap.MissingFromRead(booked, read, Window).Select(b => b.BlockId).ToArray(), "each is re-read by its ID");
        var changes = EventMap.FollowOutlook(booked, read, Window, Planned("b1", "b2"));
        Assert.AreEqual(0, changes.MovedInOutlook.Count + changes.DeletedInOutlook.Count);
        Assert.AreEqual(L(11, 18, 9), booked[0].StartUtc);
    }

    [TestMethod]
    public void A_block_moved_or_resized_in_outlook_keeps_its_new_time_and_is_pinned()
    {
        var booked = new List<BookedBlock> { Bk("b1", "ev1", L(11, 18, 9), L(11, 18, 10)), Bk("b2", "ev2", L(11, 18, 13), L(11, 18, 14)) };
        var read = new[] { Tagged("ev1", "b1", L(11, 18, 15), L(11, 18, 16)), Tagged("ev2", "b2", L(11, 18, 13), L(11, 18, 14, 30)) };

        var changes = EventMap.FollowOutlook(booked, read, Window, Planned("b1", "b2"));

        CollectionAssert.AreEquivalent(new[] { "b1", "b2" }, changes.MovedInOutlook);
        Assert.AreEqual(L(11, 18, 15), booked[0].StartUtc);
        Assert.IsTrue(booked[0].Pinned);
        Assert.AreEqual(L(11, 18, 14, 30), booked[1].EndUtc, "a resized block keeps its new length");
        Assert.IsTrue(booked[1].Pinned);
    }

    [TestMethod]
    public void A_block_deleted_in_outlook_is_never_recreated()
    {
        var booked = new List<BookedBlock> { Bk("b1", "ev1", L(11, 18, 9), L(11, 18, 10)) };
        CollectionAssert.AreEqual(new[] { "b1" }, EventMap.MissingFromRead(booked, Array.Empty<CalendarEvent>(), Window).Select(b => b.BlockId).ToArray());
        var changes = EventMap.FollowOutlook(booked, Array.Empty<CalendarEvent>(), Window, Planned("b1"), new Dictionary<string, LiveRead> { ["ev1"] = LiveRead.Of(ReReadStatus.NotFound) });
        CollectionAssert.AreEqual(new[] { "b1" }, changes.DeletedInOutlook);
        Assert.IsTrue(booked[0].Removed);

        var kept = new List<PlannedBlock> { B("b1", "t", L(11, 18, 9), L(11, 18, 10)) };
        Assert.AreEqual(0, EventMap.PlanningBlocks(kept, booked, Now, booking: true).Count, "its work goes to another slot");
        var intents = Reconciler.Diff(new[] { B("b1", "t", L(11, 18, 9), L(11, 18, 10)) }, booked, Now);
        Assert.AreEqual(0, intents.Count, "even if a plan held the block again, it is not recreated");
    }

    [TestMethod]
    public void A_block_moved_outside_the_read_window_is_found_by_its_id_and_kept()
    {
        var booked = new List<BookedBlock> { Bk("b1", "ev1", L(11, 20, 9), L(11, 20, 10)) };
        var moved = new LiveEvent { EventId = "ev1", OwnershipTag = "v1|b1", StartUtc = L(12, 18, 9), EndUtc = L(12, 18, 10) };
        var changes = EventMap.FollowOutlook(booked, Array.Empty<CalendarEvent>(), Window, Planned("b1"), new Dictionary<string, LiveRead> { ["ev1"] = LiveRead.Found(moved) });
        Assert.AreEqual(0, changes.DeletedInOutlook.Count);
        CollectionAssert.AreEqual(new[] { "b1" }, changes.MovedInOutlook);
        Assert.IsFalse(booked.Single().Removed);
        Assert.IsTrue(booked.Single().Pinned);
        Assert.AreEqual(L(12, 18, 9), booked.Single().StartUtc);
    }

    [TestMethod]
    public void A_missing_event_is_never_taken_as_deleted_without_a_confirmation()
    {
        foreach (var confirmations in new IReadOnlyDictionary<string, LiveRead>?[]
        {
            null,
            new Dictionary<string, LiveRead> { ["ev1"] = LiveRead.Of(ReReadStatus.Failed) },
            new Dictionary<string, LiveRead> { ["ev1"] = LiveRead.Of(ReReadStatus.AuthFailed) },
        })
        {
            var booked = new List<BookedBlock> { Bk("b1", "ev1", L(11, 18, 9), L(11, 18, 10)) };
            var changes = EventMap.FollowOutlook(booked, Array.Empty<CalendarEvent>(), Window, Planned("b1"), confirmations);
            Assert.AreEqual(0, changes.DeletedInOutlook.Count);
            Assert.IsFalse(booked.Single().Removed);
        }
    }

    [TestMethod]
    public void A_slot_the_owner_cleared_in_outlook_stays_free()
    {
        var booked = new List<BookedBlock> { new() { BlockId = "b1", TaskId = "t", EventId = "ev1", StartUtc = L(11, 18, 9), EndUtc = L(11, 18, 10), Removed = true } };
        var busy = EventMap.Meetings(Array.Empty<CalendarEvent>(), booked).Single();
        Assert.AreEqual(L(11, 18, 9), busy.StartUtc);
        Assert.AreEqual(L(11, 18, 10), busy.EndUtc);
        Assert.IsTrue(FreeBusy.BlocksTime(busy.ShowAs));
    }

    [TestMethod]
    public void A_booked_event_outside_the_read_window_is_not_taken_as_deleted()
    {
        var booked = new List<BookedBlock> { Bk("old", "ev0", L(11, 17, 9), L(11, 17, 10)), Bk("late", "ev9", L(12, 30, 9), L(12, 30, 10)) };
        var changes = EventMap.FollowOutlook(booked, Array.Empty<CalendarEvent>(), Window, Planned("old", "late"));
        Assert.AreEqual(0, changes.DeletedInOutlook.Count);
        Assert.IsFalse(booked.Any(b => b.Removed));
    }

    [TestMethod]
    public void C5_a_tagged_event_of_a_planned_block_missing_from_the_map_is_adopted_not_created_again()
    {
        var booked = new List<BookedBlock>();
        var read = new[] { Tagged("ev7", "b1", L(11, 18, 9), L(11, 18, 10)), Tagged("ev8", "stranger", L(11, 18, 11), L(11, 18, 12)) };
        var changes = EventMap.FollowOutlook(booked, read, Window, Planned("b1"));
        CollectionAssert.AreEqual(new[] { "b1" }, changes.Adopted);
        Assert.AreEqual("ev7", booked.Single().EventId);
        Assert.AreEqual("t", booked.Single().TaskId);
        Assert.AreEqual(0, Reconciler.Diff(new[] { B("b1", "t", L(11, 18, 9), L(11, 18, 10)) }, booked, Now).Count);
        Assert.IsTrue(EventMap.Meetings(read, booked).Any(e => e.Id == "ev8"), "a tagged event the app does not manage still blocks time");
        Assert.IsFalse(EventMap.Meetings(read, booked).Any(e => e.Id == "ev7"), "the app's own managed block is not a meeting");
    }

    [TestMethod]
    public void Booked_times_win_and_pinned_or_released_blocks_are_fixed()
    {
        var kept = new List<PlannedBlock> { B("b1", "t", L(11, 18, 9), L(11, 18, 10)), B("b2", "t", L(11, 18, 13), L(11, 18, 14)), B("b3", "t", L(11, 18, 15), L(11, 18, 16)) };
        var booked = new List<BookedBlock>
        {
            new() { BlockId = "b1", TaskId = "t", EventId = "ev1", StartUtc = L(11, 18, 10), EndUtc = L(11, 18, 11), Pinned = true },
            new() { BlockId = "b2", TaskId = "t", EventId = "ev2", StartUtc = L(11, 18, 13), EndUtc = L(11, 18, 14), Released = true },
        };
        var result = EventMap.PlanningBlocks(kept, booked, Now, booking: true);
        var b1 = result.Single(b => b.BlockId == "b1");
        Assert.AreEqual(L(11, 18, 10), b1.StartUtc);
        Assert.IsTrue(b1.Fixed);
        Assert.IsTrue(result.Single(b => b.BlockId == "b2").Fixed);
        Assert.IsFalse(result.Single(b => b.BlockId == "b3").Fixed);
    }

    [TestMethod]
    public void A_booked_block_the_plan_lost_comes_back_so_the_scheduler_can_keep_or_remove_it()
    {
        var booked = new List<BookedBlock> { Bk("b1", "ev1", L(11, 18, 9), L(11, 18, 10)) };
        var result = EventMap.PlanningBlocks(new List<PlannedBlock>(), booked, Now, booking: true);
        Assert.AreEqual("b1", result.Single().BlockId);
    }

    [TestMethod]
    public void While_booking_only_booked_time_counts_as_worked()
    {
        var kept = new List<PlannedBlock> { B("past-unbooked", "t", L(11, 17, 9), L(11, 17, 10)), B("past-booked", "t", L(11, 17, 11), L(11, 17, 12)), B("future", "t", L(11, 18, 9), L(11, 18, 10)) };
        var booked = new List<BookedBlock> { Bk("past-booked", "ev1", L(11, 17, 11), L(11, 17, 12)) };
        CollectionAssert.AreEquivalent(new[] { "past-booked", "future" }, EventMap.PlanningBlocks(kept, booked, Now, booking: true).Select(b => b.BlockId).ToArray());
        Assert.AreEqual(3, EventMap.PlanningBlocks(kept, booked, Now, booking: false).Count, "in Preview, planned time counts as in M1");
    }

    [TestMethod]
    public void Released_events_count_as_busy_time()
    {
        var booked = new List<BookedBlock> { new() { BlockId = "b1", TaskId = "t", EventId = "ev1", StartUtc = L(11, 18, 9), EndUtc = L(11, 18, 10), Released = true } };
        var read = new[] { Tagged("ev1", "b1", L(11, 18, 9), L(11, 18, 10)) };
        Assert.AreEqual("ev1", EventMap.Meetings(read, booked).Single().Id);
    }

    [TestMethod]
    public void Apply_records_bookings_moves_deletes_and_releases()
    {
        var booked = new List<BookedBlock> { Bk("b1", "ev1", L(11, 18, 9), L(11, 18, 10)), Bk("b2", "ev2", L(11, 18, 11), L(11, 18, 12)), Bk("b3", "ev3", L(11, 18, 13), L(11, 18, 14)) };
        var report = new RunReport();
        report.NewlyBooked.Add(Bk("b4", "ev4", L(11, 18, 15), L(11, 18, 16)));
        report.Moved.Add(new WriteIntent { Kind = WriteKind.Move, BlockId = "b1", EventId = "ev1", StartUtc = L(11, 18, 10), EndUtc = L(11, 18, 11) });
        report.Deleted.Add(new WriteIntent { Kind = WriteKind.Delete, BlockId = "b2", EventId = "ev2" });
        report.Released.Add("b3");

        EventMap.Apply(booked, report);

        CollectionAssert.AreEquivalent(new[] { "b1", "b3", "b4" }, booked.Select(b => b.BlockId).ToArray());
        Assert.AreEqual(L(11, 18, 10), booked.Single(b => b.BlockId == "b1").StartUtc);
        Assert.IsTrue(booked.Single(b => b.BlockId == "b3").Released);
    }
}
