using System.Net;
using TaskPlanner.Core.Calendar;
using TaskPlanner.Core.Identity;
using TaskPlanner.Core.Planning;
using TaskPlanner.Core.Safety;
using TaskPlanner.Core.Tests.Safety;
using TaskPlanner.Core.Tests.Support;
using TaskPlanner.Infrastructure.Graph;
using TaskPlanner.Infrastructure.Storage;
using TaskPlanner.Infrastructure.Sync;
using static TaskPlanner.Core.Tests.Planning.SchedulerTests;

namespace TaskPlanner.Core.Tests.Sync;

/// <summary>The write test (SPEC section 8; owner decision 2026-11-19) and Remove future Task Planner events (SPEC section 13).</summary>
[TestClass]
public class WriteTestTests
{
    private static readonly DateTime Now = L(11, 18, 9, 52); // Wednesday

    private static WriteTestOptions Options() => new() { Zone = Zones.NewYork, Binding = BindingStatus.Match };

    private static GraphReader ReaderOf(SimulatedCalendar cal) => SyncCycleTests.ReaderOf(cal);

    [TestMethod]
    public void The_test_slot_is_the_next_free_15_minutes_in_work_hours_at_least_30_minutes_ahead()
    {
        var rules = new PlanningRules();
        var events = new[] { Meet("m1", L(11, 18, 10, 15), L(11, 18, 11)), Meet("free", L(11, 18, 11), L(11, 18, 11, 10), FreeBusyStatus.Free) };
        Assert.AreEqual(L(11, 18, 11, 10), WriteTestSlot.Find(Now, Zones.NewYork, rules, events), "10:22 is 30 minutes ahead; 10:15-11:10 is taken, even by a Free event");
        Assert.AreEqual(L(11, 19, 8), WriteTestSlot.Find(L(11, 18, 16, 40), Zones.NewYork, rules, Array.Empty<CalendarEvent>()), "too late today: the next workday's start");
        Assert.AreEqual(L(11, 23, 8), WriteTestSlot.Find(L(11, 20, 16, 50), Zones.NewYork, rules, Array.Empty<CalendarEvent>()), "Friday evening: Monday");
        var allDay = new[] { Meet("oof", Utc.At(2026, 11, 19), Utc.At(2026, 11, 20), FreeBusyStatus.OutOfOffice, allDay: true) };
        Assert.AreEqual(L(11, 20, 8), WriteTestSlot.Find(L(11, 18, 16, 40), Zones.NewYork, rules, allDay), "an all-day event fills its day");
    }

    [TestMethod]
    public async Task Create_move_and_delete_touch_only_the_test_event_and_each_step_is_confirmed_by_its_id()
    {
        var cal = new SimulatedCalendar();
        cal.Add("meeting", L(11, 18, 10, 15), L(11, 18, 11));
        var state = new WriteTestState();

        var created = await WriteTestRunner.CreateAsync(ReaderOf(cal), cal, state, Options(), Now, new MemoryLog(), CancellationToken.None);
        Assert.IsTrue(created.Ok, created.Message);
        Assert.AreEqual(WriteTestStep.Created, state.Step);
        Assert.IsTrue(state.BlockId!.StartsWith(WriteTest.BlockIdPrefix, StringComparison.Ordinal));
        var ev = cal.Events[state.EventId!];
        Assert.AreEqual("v1|" + state.BlockId, ev.Tag);
        Assert.AreEqual(L(11, 18, 11), ev.Start);
        Assert.AreEqual(WriteTest.Minutes, (int)(ev.End - ev.Start).TotalMinutes);

        var moved = await WriteTestRunner.MoveAsync(ReaderOf(cal), cal, state, Options(), Now.AddMinutes(1), new MemoryLog(), CancellationToken.None);
        Assert.IsTrue(moved.Ok, moved.Message);
        Assert.AreEqual(WriteTestStep.Moved, state.Step);
        Assert.AreEqual(L(11, 18, 11, 15), cal.Events[state.EventId!].Start);

        var deleted = await WriteTestRunner.DeleteAsync(ReaderOf(cal), cal, state, Options(), Now.AddMinutes(2), new MemoryLog(), CancellationToken.None);
        Assert.IsTrue(deleted.Ok, deleted.Message);
        Assert.AreEqual(WriteTestStep.Passed, state.Step);
        Assert.AreEqual(Now.AddMinutes(2), state.PassedUtc);
        CollectionAssert.AreEqual(new[] { "meeting" }, cal.Events.Keys.ToArray(), "only the test event was touched");
        Assert.AreEqual(3, cal.WriteCount);
        Assert.IsTrue(cal.Requests.Count(r => r.StartsWith("GET", StringComparison.Ordinal)) >= 4, "each step re-read the event by its ID");
    }

    [TestMethod]
    public async Task The_test_continues_after_a_restart_from_its_saved_state()
    {
        var cal = new SimulatedCalendar();
        var state = new WriteTestState();
        await WriteTestRunner.CreateAsync(ReaderOf(cal), cal, state, Options(), Now, new MemoryLog(), CancellationToken.None);
        var saved = new WriteTestState { Step = state.Step, BlockId = state.BlockId, EventId = state.EventId, StartUtc = state.StartUtc, EndUtc = state.EndUtc };

        var deleted = await WriteTestRunner.DeleteAsync(ReaderOf(cal), cal, saved, Options(), Now.AddMinutes(5), new MemoryLog(), CancellationToken.None);
        Assert.IsTrue(deleted.Ok, deleted.Message);
        Assert.AreEqual(0, cal.Events.Count);
    }

    [TestMethod]
    public async Task C5_a_create_whose_answer_was_lost_is_found_again_not_made_twice()
    {
        var cal = new SimulatedCalendar { TimeOutAfterCreate = true };
        var state = new WriteTestState();
        WriteTestState? saved = null;
        var writesAtSave = -1;

        var first = await WriteTestRunner.CreateAsync(ReaderOf(cal), cal, state, Options(), Now, new MemoryLog(), CancellationToken.None, s =>
        {
            saved = new WriteTestState { Step = s.Step, PendingBlockId = s.PendingBlockId };
            writesAtSave = cal.WriteCount;
            return true;
        });
        Assert.IsFalse(first.Ok, "Outlook made the event, but the answer was lost");
        Assert.AreEqual(0, writesAtSave, "the block ID was saved before the POST");
        Assert.IsNotNull(saved!.PendingBlockId);
        Assert.AreEqual(1, cal.Events.Count);

        cal.TimeOutAfterCreate = false;
        var retry = await WriteTestRunner.CreateAsync(ReaderOf(cal), cal, saved, Options(), Now.AddMinutes(1), new MemoryLog(), CancellationToken.None, _ => true);
        Assert.IsTrue(retry.Ok, retry.Message);
        Assert.AreEqual(1, cal.Events.Count, "the retry found the first event by its tag");
        Assert.AreEqual(1, cal.WriteCount);
        Assert.AreEqual(WriteTestStep.Created, saved.Step);
        Assert.AreEqual(cal.Events.Keys.Single(), saved.EventId);
    }

    [TestMethod]
    public async Task C5_if_the_state_cannot_be_saved_the_test_writes_nothing()
    {
        var cal = new SimulatedCalendar();
        var result = await WriteTestRunner.CreateAsync(ReaderOf(cal), cal, new WriteTestState(), Options(), Now, new MemoryLog(), CancellationToken.None, _ => false);
        Assert.IsFalse(result.Ok);
        Assert.AreEqual(0, cal.WriteCount);
    }

    [TestMethod]
    public async Task Pause_and_a_different_account_stop_the_test_before_any_write()
    {
        var cal = new SimulatedCalendar();
        var paused = Options();
        paused.Paused = true;
        var r1 = await WriteTestRunner.CreateAsync(ReaderOf(cal), cal, new WriteTestState(), paused, Now, new MemoryLog(), CancellationToken.None);
        Assert.IsFalse(r1.Ok);
        Assert.AreEqual("C10", r1.Rule);

        var other = Options();
        other.Binding = BindingStatus.Mismatch;
        var r2 = await WriteTestRunner.CreateAsync(ReaderOf(cal), cal, new WriteTestState(), other, Now, new MemoryLog(), CancellationToken.None);
        Assert.IsFalse(r2.Ok);
        Assert.AreEqual("C8", r2.Rule);
        Assert.AreEqual(0, cal.WriteCount);
    }

    [TestMethod]
    public async Task A_test_event_deleted_by_hand_is_reported_and_never_recreated()
    {
        var cal = new SimulatedCalendar();
        var state = new WriteTestState();
        await WriteTestRunner.CreateAsync(ReaderOf(cal), cal, state, Options(), Now, new MemoryLog(), CancellationToken.None);
        cal.Events.Clear();
        var moved = await WriteTestRunner.MoveAsync(ReaderOf(cal), cal, state, Options(), Now.AddMinutes(1), new MemoryLog(), CancellationToken.None);
        Assert.IsFalse(moved.Ok);
        Assert.AreEqual(0, cal.Events.Count);
        Assert.AreEqual(1, cal.WriteCount, "only the first create");
    }

    [TestMethod]
    public async Task The_write_test_moves_its_event_when_the_read_shows_it_without_the_tag()
    {
        var cal = new SimulatedCalendar();
        var state = new WriteTestState();
        var created = await WriteTestRunner.CreateAsync(ReaderOf(cal), cal, state, Options(), Now, new MemoryLog(), CancellationToken.None);
        Assert.IsTrue(created.Ok, created.Message);
        Assert.AreEqual(1, cal.LookupCount, "C5: the tag is looked for before the create");

        // Gate 3 (2026-12-07): the calendar view drops the tag. Ownership is proven on the re-read by ID (C1).
        var untagged = SyncCycleTests.ReaderOf(cal, view: e => (e.Id, null));
        var moved = await WriteTestRunner.MoveAsync(untagged, cal, state, Options(), Now.AddMinutes(1), new MemoryLog(), CancellationToken.None);

        Assert.IsTrue(moved.Ok, moved.Message);
        Assert.AreEqual(WriteTestStep.Moved, state.Step);
        Assert.AreEqual(2, cal.WriteCount);
    }

    [TestMethod]
    public async Task C5_a_lost_write_test_create_is_found_by_the_tag_lookup()
    {
        var cal = new SimulatedCalendar { TimeOutAfterCreate = true };
        var state = new WriteTestState();
        var first = await WriteTestRunner.CreateAsync(ReaderOf(cal), cal, state, Options(), Now, new MemoryLog(), CancellationToken.None);
        Assert.IsFalse(first.Ok);
        cal.TimeOutAfterCreate = false;

        var untagged = SyncCycleTests.ReaderOf(cal, view: e => (e.Id, null));
        var second = await WriteTestRunner.CreateAsync(untagged, cal, state, Options(), Now, new MemoryLog(), CancellationToken.None);

        Assert.IsTrue(second.Ok, second.Message);
        Assert.AreEqual(1, cal.Events.Count, "no second test event");
        Assert.AreEqual(WriteTestStep.Created, state.Step);
    }

    [TestMethod]
    public async Task Removal_deletes_only_the_apps_own_future_events_even_in_preview()
    {
        var cal = new SimulatedCalendar();
        cal.Add("past", L(11, 18, 8), L(11, 18, 9), "v1|b-past");
        cal.Add("future", L(11, 19, 9), L(11, 19, 10), "v1|b-future");
        cal.Add("released", L(11, 19, 11), L(11, 19, 12), "v1|b-rel", attendees: true);
        cal.Add("someone-else", L(11, 19, 13), L(11, 19, 14));
        var tasks = new TasksFile();
        tasks.Tasks.Add(T("t", 180));
        tasks.Blocks.AddRange(new[] { B("b-past", "t", L(11, 18, 8), L(11, 18, 9)), B("b-future", "t", L(11, 19, 9), L(11, 19, 10)), B("b-rel", "t", L(11, 19, 11), L(11, 19, 12)) });
        tasks.Booked.AddRange(new[]
        {
            new BookedBlock { BlockId = "b-past", TaskId = "t", EventId = "past", StartUtc = L(11, 18, 8), EndUtc = L(11, 18, 9) },
            new BookedBlock { BlockId = "b-future", TaskId = "t", EventId = "future", StartUtc = L(11, 19, 9), EndUtc = L(11, 19, 10) },
            new BookedBlock { BlockId = "b-rel", TaskId = "t", EventId = "released", StartUtc = L(11, 19, 11), EndUtc = L(11, 19, 12), Released = true },
        });

        CollectionAssert.AreEqual(new[] { "b-future" }, FutureEventRemover.List(tasks, Now).Select(b => b.BlockId).ToArray());
        var result = await FutureEventRemover.RunAsync(ReaderOf(cal), cal, tasks, new[] { "b-future" }, Options(), Now, new MemoryLog(), CancellationToken.None);

        Assert.AreEqual(1, result.Removed);
        CollectionAssert.AreEquivalent(new[] { "past", "released", "someone-else" }, cal.Events.Keys.ToArray());
        Assert.IsFalse(tasks.Booked.Any(b => b.BlockId == "b-future"));
        Assert.AreEqual(1, cal.WriteCount);
    }

    [TestMethod]
    public async Task Removal_deletes_only_what_the_owner_confirmed()
    {
        var cal = new SimulatedCalendar();
        cal.Add("seen", L(11, 19, 9), L(11, 19, 10), "v1|b1");
        cal.Add("unseen", L(11, 19, 11), L(11, 19, 12), "v1|b2");
        var tasks = new TasksFile();
        tasks.Tasks.Add(T("t", 120));
        tasks.Blocks.AddRange(new[] { B("b1", "t", L(11, 19, 9), L(11, 19, 10)), B("b2", "t", L(11, 19, 11), L(11, 19, 12)) });
        tasks.Booked.Add(new BookedBlock { BlockId = "b1", TaskId = "t", EventId = "seen", StartUtc = L(11, 19, 9), EndUtc = L(11, 19, 10) });
        // b2 was booked by a sync that ran after the list was shown (it is adopted during removal's read)

        var result = await FutureEventRemover.RunAsync(ReaderOf(cal), cal, tasks, new[] { "b1" }, Options(), Now, new MemoryLog(), CancellationToken.None);

        Assert.AreEqual(1, result.Removed);
        CollectionAssert.AreEqual(new[] { "b1" }, result.RemovedBlockIds);
        CollectionAssert.AreEqual(new[] { "unseen" }, cal.Events.Keys.ToArray());
    }

    [TestMethod]
    public async Task Removal_is_blocked_by_pause()
    {
        var cal = new SimulatedCalendar();
        cal.Add("future", L(11, 19, 9), L(11, 19, 10), "v1|b1");
        var tasks = new TasksFile();
        tasks.Booked.Add(new BookedBlock { BlockId = "b1", TaskId = "t", EventId = "future", StartUtc = L(11, 19, 9), EndUtc = L(11, 19, 10) });
        var paused = Options();
        paused.Paused = true;
        var result = await FutureEventRemover.RunAsync(ReaderOf(cal), cal, tasks, new[] { "b1" }, paused, Now, new MemoryLog(), CancellationToken.None);
        Assert.AreEqual(0, result.Removed);
        Assert.AreEqual("C10", result.FirstRefusalRule);
        Assert.AreEqual(0, cal.WriteCount);
    }
}
