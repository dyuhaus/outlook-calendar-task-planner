using System.Net;
using TaskPlanner.Core.Identity;
using TaskPlanner.Core.Planning;
using TaskPlanner.Core.Tests.Safety;
using TaskPlanner.Core.Tests.Support;
using TaskPlanner.Infrastructure.Graph;
using TaskPlanner.Infrastructure.Storage;
using TaskPlanner.Infrastructure.Sync;
using static TaskPlanner.Core.Tests.Planning.SchedulerTests;

namespace TaskPlanner.Core.Tests.Sync;

/// <summary>M2 live sync against a simulated calendar that records every write (SPEC sections 8, 9 and 16; Gate 3).</summary>
[TestClass]
public class SyncCycleTests
{
    private static readonly DateTime Now = L(11, 18, 7, 55);

    private static TasksFile Tasks(params TaskItem[] tasks)
    {
        var f = new TasksFile();
        f.Tasks.AddRange(tasks);
        return f;
    }

    private static SyncOptions Options(bool booking = true) => new() { Zone = Zones.NewYork, Binding = BindingStatus.Match, Booking = booking };

    /// <summary>
    /// calendarView answered from the simulated calendar, tags included, so reads see what earlier writes did. Only events
    /// inside the requested window are returned; a single event is answered by its ID (or 404).
    /// </summary>
    internal static GraphReader ReaderOf(SimulatedCalendar cal, Func<int, bool>? fail = null, Func<HttpRequestMessage, bool>? failEvent = null,
        Func<SimulatedCalendar.SimEvent, (string Id, string? Tag)>? view = null) => new(
        new FakeGraph((req, i) =>
        {
            if (fail != null && fail(i))
            {
                return GraphJson.Status(HttpStatusCode.InternalServerError);
            }

            var path = req.RequestUri!.AbsolutePath;
            if (path.StartsWith("/v1.0/me/calendar/events/", StringComparison.Ordinal))
            {
                if (failEvent != null && failEvent(req))
                {
                    return GraphJson.Status(HttpStatusCode.InternalServerError);
                }

                var id = Uri.UnescapeDataString(path.Substring("/v1.0/me/calendar/events/".Length));
                return cal.Events.TryGetValue(id, out var ev)
                    ? GraphJson.Ok(GraphJson.Event(ev.Id, ev.Start, ev.End, tag: ev.Tag))
                    : GraphJson.Status(HttpStatusCode.NotFound, "{\"error\":{\"code\":\"ErrorItemNotFound\"}}");
            }

            var q = System.Web.HttpUtility.ParseQueryString(req.RequestUri.Query);
            var from = DateTime.Parse(q["startDateTime"]!, null, System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal);
            var to = DateTime.Parse(q["endDateTime"]!, null, System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal);
            // view: how calendarView shows each event, when it differs from a read by ID (another ID, or no tag)
            return GraphJson.Ok(GraphJson.Page(null, cal.Events.Values.Where(e => e.End > from && e.Start < to)
                .Select(e =>
                {
                    var shown = view == null ? (e.Id, e.Tag) : view(e);
                    return GraphJson.Event(shown.Item1, e.Start, e.End, tag: shown.Item2);
                }).ToArray()));
        }),
        _ => Task.FromResult(Fake.AccessToken), new MemoryLog(), new RecordingDelay());

    private static Task<SyncOutcome> Sync(SimulatedCalendar cal, TasksFile tasks, SyncOptions? options = null, DateTime? now = null) =>
        SyncCycle.RunAsync(ReaderOf(cal), cal, tasks, options ?? Options(), now ?? Now, new MemoryLog(), CancellationToken.None);

    [TestMethod]
    public async Task Booking_books_the_plan_and_the_next_sync_writes_nothing()
    {
        var cal = new SimulatedCalendar();
        var tasks = Tasks(T("a", 120));

        var first = await Sync(cal, tasks);
        Assert.AreEqual(2, first.Created);
        Assert.AreEqual(2, cal.Events.Count);
        CollectionAssert.AreEquivalent(tasks.Blocks.Select(b => "v1|" + b.BlockId).ToArray(), cal.Events.Values.Select(e => e.Tag).ToArray());
        Assert.AreEqual(2, tasks.Booked.Count);

        var writes = cal.WriteCount;
        var second = await Sync(cal, tasks);
        Assert.AreEqual(writes, cal.WriteCount, "a stable plan makes no further writes");
        Assert.AreEqual(0, second.Created + second.Moved + second.Deleted);
    }

    // Gate 3 log, 2026-12-07 (v0.3.0 on the work PC): after booking, each sync re-read all 10 booked events by ID and moved
    // all 10, because the calendar read did not recognise the app's own appointments. Either half of the match may be what failed.
    [TestMethod]
    public async Task Booked_blocks_stay_put_when_the_read_shows_the_apps_events_under_other_ids()
    {
        var cal = new SimulatedCalendar();
        var tasks = Tasks(T("a", 120));
        var reader = ReaderOf(cal, view: e => ("view-" + e.Id, e.Tag));
        var log = new MemoryLog();
        var first = await SyncCycle.RunAsync(reader, cal, tasks, Options(), Now, log, CancellationToken.None);
        Assert.AreEqual(2, first.Created);
        var writes = cal.WriteCount;

        for (var i = 0; i < 3; i++)
        {
            var next = await SyncCycle.RunAsync(reader, cal, tasks, Options(), Now, log, CancellationToken.None);
            Assert.AreEqual(0, next.WouldCreate + next.WouldMove + next.WouldDelete, "sync " + (i + 2));
        }

        Assert.AreEqual(writes, cal.WriteCount, "a stable plan makes no further writes");
        Assert.IsTrue(log.Lines.Any(l => l.Contains("sync.match") && l.Contains("tagOnly=2")), "the log says how the read showed the app's events");
    }

    [TestMethod]
    public async Task C5_a_read_that_drops_the_tags_books_new_blocks_only_after_looking_for_their_tags()
    {
        var cal = new SimulatedCalendar();
        var tasks = Tasks(T("a", 120));
        await Sync(cal, tasks);
        var events = cal.Events.Count;
        tasks.Tasks.Add(T("b", 60));
        var log = new MemoryLog();

        // Gate 3 (2026-12-07): the calendar view returns the app's events under their IDs, without their tag.
        var outcome = await SyncCycle.RunAsync(ReaderOf(cal, view: e => (e.Id, null)), cal, tasks, Options(), Now, log, CancellationToken.None);

        Assert.AreEqual(0, outcome.WouldMove, "the app's own appointments are known by their IDs and are not busy time");
        Assert.AreEqual(0, outcome.Gate!.Refused.Count, string.Join(",", outcome.Gate.Refused.Select(r => r.Value.Rule)));
        Assert.AreEqual(1, outcome.Created);
        Assert.AreEqual(events + 1, cal.Events.Count);
        var newBlock = cal.Requests.Last(r => r.StartsWith("POST ", StringComparison.Ordinal)).Substring(5);
        var lookup = cal.Requests.IndexOf("GET tag:" + newBlock);
        Assert.IsTrue(lookup >= 0 && lookup < cal.Requests.IndexOf("POST " + newBlock), "C5: the tag is looked for just before the create");
        Assert.IsTrue(log.Lines.Any(l => l.Contains("sync.view-without-tags")));
        Assert.IsFalse(log.Lines.Any(l => l.Contains("sync.tags-missing")));

        var again = await SyncCycle.RunAsync(ReaderOf(cal, view: e => (e.Id, null)), cal, tasks, Options(), Now, new MemoryLog(), CancellationToken.None);
        Assert.AreEqual(0, again.Created + again.Moved + again.Deleted, "the next sync writes nothing");
    }

    [TestMethod]
    public async Task C5_a_lost_create_answer_is_found_by_the_tag_lookup_and_adopted_not_created_twice()
    {
        var cal = new SimulatedCalendar { TimeOutAfterCreate = true };
        var tasks = Tasks(T("a", 60));
        await Sync(cal, tasks);
        Assert.AreEqual(1, cal.Events.Count, "Outlook made the event; its answer was lost");
        cal.TimeOutAfterCreate = false;
        var log = new MemoryLog();

        var outcome = await SyncCycle.RunAsync(ReaderOf(cal, view: e => (e.Id, null)), cal, tasks, Options(), Now, log, CancellationToken.None);

        Assert.AreEqual(1, cal.Events.Count, "no second event");
        Assert.AreEqual(0, outcome.Created);
        Assert.AreEqual(1, outcome.OutlookChanges!.Adopted.Count);
        Assert.AreEqual(1, tasks.Booked.Count(b => !b.Removed));
        Assert.IsTrue(log.Lines.Any(l => l.Contains("sync.adopted")));
    }

    [TestMethod]
    public async Task C4_a_failed_tag_lookup_creates_nothing()
    {
        var cal = new SimulatedCalendar { LookupFails = true };
        var tasks = Tasks(T("a", 120));
        var outcome = await Sync(cal, tasks);
        Assert.AreEqual(0, cal.WriteCount);
        Assert.IsTrue(outcome.Gate!.Refused.Count > 0 && outcome.Gate.Refused.All(r => r.Value.Rule == "C4"));
    }

    [TestMethod]
    public async Task C11_a_401_or_403_on_the_tag_lookup_stops_writes()
    {
        var cal = new SimulatedCalendar { LookupAuthFails = true };
        var tasks = Tasks(T("a", 120));
        var outcome = await Sync(cal, tasks);
        Assert.AreEqual(0, cal.WriteCount);
        Assert.IsTrue(outcome.StoppedByAuth);
        Assert.AreEqual(1, cal.LookupCount, "nothing more after the 401/403");
    }

    [TestMethod]
    public async Task C10_preview_makes_no_tag_lookups()
    {
        var cal = new SimulatedCalendar();
        await Sync(cal, Tasks(T("a", 120)), Options(booking: false));
        Assert.AreEqual(0, cal.LookupCount);
    }

    [TestMethod]
    public async Task C10_pause_pressed_while_a_sync_writes_stops_the_rest()
    {
        var paused = false;
        var cal = new SimulatedCalendar { AfterWrite = () => paused = true };
        var tasks = Tasks(T("a", 300));
        var options = Options();
        options.StopRequested = () => paused;

        var outcome = await Sync(cal, tasks, options);

        Assert.AreEqual(1, cal.WriteCount);
        Assert.IsTrue(outcome.Gate!.Refused.Count > 0 && outcome.Gate.Refused.All(r => r.Value.Rule == "C10"));
    }

    [TestMethod]
    public async Task C10_preview_writes_nothing_even_with_a_writer()
    {
        var cal = new SimulatedCalendar();
        var tasks = Tasks(T("a", 120));
        var outcome = await Sync(cal, tasks, Options(booking: false));
        Assert.AreEqual(0, cal.WriteCount);
        Assert.AreEqual(2, outcome.WouldCreate);
        Assert.IsTrue(outcome.Gate!.Refused.All(r => r.Value.Rule == "C10"));
    }

    [TestMethod]
    public async Task C5_a_lost_answer_to_a_create_then_another_sync_leaves_exactly_one_event()
    {
        var cal = new SimulatedCalendar { TimeOutAfterCreate = true };
        var tasks = Tasks(T("a", 60));
        await Sync(cal, tasks);
        Assert.AreEqual(1, cal.Events.Count, "Outlook created it, but the app never heard back");
        Assert.AreEqual(0, tasks.Booked.Count);

        cal.TimeOutAfterCreate = false;
        var second = await Sync(cal, tasks);
        Assert.AreEqual(1, cal.Events.Count, "the tag is found and adopted, not created again");
        Assert.AreEqual(1, second.OutlookChanges!.Adopted.Count);
        Assert.AreEqual(cal.Events.Keys.Single(), tasks.Booked.Single().EventId);
    }

    [TestMethod]
    public async Task A_block_moved_in_outlook_keeps_its_new_time_and_is_not_moved_back()
    {
        var cal = new SimulatedCalendar();
        var tasks = Tasks(T("a", 60));
        await Sync(cal, tasks);
        var ev = cal.Events.Values.Single();
        ev.Start = L(11, 19, 14);
        ev.End = L(11, 19, 15);
        var writes = cal.WriteCount;

        var outcome = await Sync(cal, tasks);

        Assert.AreEqual(writes, cal.WriteCount, "the owner's new time is kept: no write");
        Assert.AreEqual(1, outcome.OutlookChanges!.MovedInOutlook.Count);
        Assert.AreEqual(L(11, 19, 14), tasks.Blocks.Single().StartUtc);
        Assert.IsTrue(tasks.Booked.Single().Pinned);
    }

    [TestMethod]
    public async Task A_block_deleted_in_outlook_is_never_recreated_and_its_work_moves_to_a_new_block()
    {
        var cal = new SimulatedCalendar();
        var tasks = Tasks(T("a", 60));
        await Sync(cal, tasks);
        var oldBlock = tasks.Blocks.Single().BlockId;
        cal.Events.Clear();

        var outcome = await Sync(cal, tasks);

        Assert.AreEqual(1, outcome.OutlookChanges!.DeletedInOutlook.Count);
        Assert.AreEqual(1, cal.Events.Count);
        Assert.AreNotEqual("v1|" + oldBlock, cal.Events.Values.Single().Tag, "a new block, not the deleted one again");
        var old = tasks.Booked.Single(b => b.BlockId == oldBlock);
        Assert.IsFalse(cal.Events.Values.Single().Start < old.EndUtc && old.StartUtc < cal.Events.Values.Single().End, "in a different slot: the owner cleared that time");
        Assert.IsTrue(tasks.Booked.Single(b => b.BlockId == oldBlock).Removed);
    }

    [TestMethod]
    public async Task Renaming_a_task_renames_its_future_events_once_and_nothing_else()
    {
        var cal = new SimulatedCalendar();
        var tasks = Tasks(T("a", 120), T("b", 60));
        await Sync(cal, tasks);
        Assert.IsTrue(tasks.Booked.All(b => b.SubjectHash != null), "the title hash is kept from the create");
        tasks.Tasks.Single(t => t.Id == "a").Title = "a new title";
        cal.Requests.Clear();

        var outcome = await Sync(cal, tasks);

        Assert.AreEqual(2, outcome.Renamed);
        Assert.AreEqual(2, cal.Requests.Count(r => r.StartsWith("RENAME ", StringComparison.Ordinal) && r.EndsWith(" a", StringComparison.Ordinal)), string.Join("; ", cal.Requests));
        Assert.IsFalse(cal.Requests.Any(r => r.StartsWith("POST", StringComparison.Ordinal) || r.StartsWith("DELETE", StringComparison.Ordinal) || r.StartsWith("PATCH", StringComparison.Ordinal)));
        cal.Requests.Clear();
        Assert.AreEqual(0, (await Sync(cal, tasks)).Renamed, "renamed once");
    }

    [TestMethod]
    public async Task Events_booked_before_v1_have_no_title_hash_and_are_not_renamed()
    {
        var cal = new SimulatedCalendar();
        var tasks = Tasks(T("a", 60));
        await Sync(cal, tasks);
        tasks.Booked.ForEach(b => b.SubjectHash = null);
        tasks.Tasks[0].Title = "changed";
        Assert.AreEqual(0, (await Sync(cal, tasks)).Renamed);
    }

    [TestMethod]
    public async Task Lunch_is_booked_once_and_when_deleted_in_outlook_is_not_booked_again()
    {
        var cal = new SimulatedCalendar();
        var lunch = Lunch.Create("1", L(11, 18, 12), L(11, 18, 13), Now);
        var tasks = Tasks(lunch, T("a", 60));
        await Sync(cal, tasks);
        var ev = cal.Events.Values.Single(e => e.Start == L(11, 18, 12));
        Assert.AreEqual(2, cal.Events.Count);
        Assert.AreEqual(0, (await Sync(cal, tasks)).Created, "kept: nothing written again");

        cal.Events.Remove(ev.Id);
        var outcome = await Sync(cal, tasks);
        Assert.AreEqual(0, outcome.Created);
        Assert.IsFalse(cal.Events.Values.Any(e => e.Start == L(11, 18, 12)), "the owner deleted lunch: not recreated");
    }

    [TestMethod]
    public async Task A_block_moved_beyond_the_read_window_is_kept_and_not_booked_again()
    {
        var cal = new SimulatedCalendar();
        var tasks = Tasks(T("a", 60));
        await Sync(cal, tasks);
        var ev = cal.Events.Values.Single();
        ev.Start = L(12, 28, 9); // 40 days on: outside the 14-day read
        ev.End = L(12, 28, 10);
        var writes = cal.WriteCount;

        var outcome = await Sync(cal, tasks);

        Assert.AreEqual(writes, cal.WriteCount, "nothing booked again");
        Assert.AreEqual(1, cal.Events.Count);
        Assert.AreEqual(0, outcome.OutlookChanges!.DeletedInOutlook.Count);
        Assert.IsTrue(tasks.Booked.Single().Pinned);
        Assert.AreEqual(L(12, 28, 9), tasks.Booked.Single().StartUtc);
    }

    [TestMethod]
    public async Task C4_a_confirmation_read_that_fails_writes_nothing_and_concludes_nothing()
    {
        var cal = new SimulatedCalendar();
        var tasks = Tasks(T("a", 60));
        await Sync(cal, tasks);
        cal.Events.Clear();
        var writes = cal.WriteCount;

        var outcome = await SyncCycle.RunAsync(ReaderOf(cal, failEvent: _ => true), cal, tasks, Options(), Now, new MemoryLog(), CancellationToken.None);

        Assert.AreEqual(ReadOutcome.Failed, outcome.ReadOutcome);
        Assert.AreEqual(writes, cal.WriteCount);
        Assert.IsFalse(tasks.Booked.Single().Removed);
    }

    [TestMethod]
    public async Task C5_the_plan_is_saved_before_any_create_so_a_crash_cannot_duplicate()
    {
        var cal = new SimulatedCalendar();
        var tasks = Tasks(T("a", 120));
        List<PlannedBlock>? savedPlan = null;
        var writesAtSave = -1;

        await SyncCycle.RunAsync(ReaderOf(cal), cal, tasks, Options(), Now, new MemoryLog(), CancellationToken.None, t =>
        {
            savedPlan = t.Blocks.Select(b => new PlannedBlock { BlockId = b.BlockId, TaskId = b.TaskId, StartUtc = b.StartUtc, EndUtc = b.EndUtc }).ToList();
            writesAtSave = cal.WriteCount;
            return true;
        });

        Assert.AreEqual(0, writesAtSave, "saved before the first write");
        Assert.AreEqual(2, savedPlan!.Count);

        // The PC loses power after the creates and before the event map is saved: only the plan saved before the writes survives.
        var restarted = Tasks(T("a", 120));
        restarted.Blocks.AddRange(savedPlan);
        var outcome = await Sync(cal, restarted);
        Assert.AreEqual(2, cal.Events.Count, "found again by their tags, not created twice");
        Assert.AreEqual(2, outcome.OutlookChanges!.Adopted.Count);
        Assert.AreEqual(0, outcome.Created);
    }

    [TestMethod]
    public async Task C5_when_the_plan_cannot_be_saved_nothing_is_written()
    {
        var cal = new SimulatedCalendar();
        var tasks = Tasks(T("a", 60));
        var outcome = await SyncCycle.RunAsync(ReaderOf(cal), cal, tasks, Options(), Now, new MemoryLog(), CancellationToken.None, _ => false);
        Assert.AreEqual(0, cal.WriteCount);
        Assert.IsTrue(outcome.Gate!.Refused.All(r => r.Value.Rule == "C5"));
    }

    [TestMethod]
    public async Task Done_deletes_the_tasks_future_events()
    {
        var cal = new SimulatedCalendar();
        var tasks = Tasks(T("a", 120));
        await Sync(cal, tasks);
        tasks.Tasks.Single().Done = true;

        var outcome = await Sync(cal, tasks);

        Assert.AreEqual(2, outcome.Deleted);
        Assert.AreEqual(0, cal.Events.Count);
        Assert.AreEqual(0, tasks.Booked.Count);
    }

    [TestMethod]
    public async Task C11_a_401_on_a_write_stops_the_sync()
    {
        var cal = new SimulatedCalendar { FailWithAuth = true };
        var tasks = Tasks(T("a", 120));
        var outcome = await Sync(cal, tasks);
        Assert.IsTrue(outcome.StoppedByAuth);
        Assert.AreEqual(1, cal.WriteCount, "nothing after the 401");
    }

    [TestMethod]
    public async Task C4_a_failed_read_writes_nothing_and_keeps_the_map()
    {
        var cal = new SimulatedCalendar();
        var tasks = Tasks(T("a", 60));
        await Sync(cal, tasks);
        var map = tasks.Booked.Single();
        tasks.Tasks.Single().Done = true;
        var writes = cal.WriteCount;

        var outcome = await SyncCycle.RunAsync(ReaderOf(cal, _ => true), cal, tasks, Options(), Now, new MemoryLog(), CancellationToken.None);

        Assert.AreEqual(ReadOutcome.Failed, outcome.ReadOutcome);
        Assert.AreEqual(writes, cal.WriteCount);
        Assert.AreSame(map, tasks.Booked.Single());
    }
}
