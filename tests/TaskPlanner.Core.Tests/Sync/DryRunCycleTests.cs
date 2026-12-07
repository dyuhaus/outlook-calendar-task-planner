using System.Net;
using TaskPlanner.Core.Identity;
using TaskPlanner.Core.Planning;
using TaskPlanner.Core.Tests.Support;
using TaskPlanner.Infrastructure.Graph;
using TaskPlanner.Infrastructure.Storage;
using TaskPlanner.Infrastructure.Sync;

namespace TaskPlanner.Core.Tests.Sync;

[TestClass]
public class DryRunCycleTests
{
    private static readonly DateTime Now = Planning.SchedulerTests.L(11, 18, 7, 55);

    private static TasksFile Tasks(params TaskItem[] tasks)
    {
        var f = new TasksFile();
        f.Tasks.AddRange(tasks);
        return f;
    }

    private static DryRunOptions Options(int startDays = 14) => new() { Zone = Zones.NewYork, Binding = BindingStatus.Match, StartDays = startDays };

    private static GraphReader Reader(FakeGraph graph) => new(graph, _ => Task.FromResult(Fake.AccessToken), new MemoryLog(), new RecordingDelay());

    [TestMethod]
    public async Task Plans_around_the_meetings_it_reads_keeps_the_plan_and_writes_nothing()
    {
        var meeting = GraphJson.Event("m1", Planning.SchedulerTests.L(11, 18, 9), Planning.SchedulerTests.L(11, 18, 10), extra: "\"subject\":\"Weekly sync\"");
        var graph = new FakeGraph((_, _) => GraphJson.Ok(GraphJson.Page(null, meeting)));
        var tasks = Tasks(Planning.SchedulerTests.T("a", 120));

        var outcome = await DryRunCycle.RunAsync(Reader(graph), tasks, Options(), Now, new MemoryLog(), CancellationToken.None);

        Assert.AreEqual(ReadOutcome.Complete, outcome.ReadOutcome);
        CollectionAssert.AreEqual(new[] { Planning.SchedulerTests.L(11, 18, 8), Planning.SchedulerTests.L(11, 18, 10, 5) }, tasks.Blocks.Select(b => b.StartUtc).ToArray());
        Assert.AreEqual(2, outcome.WouldCreate);
        Assert.IsTrue(outcome.Gate!.Refused.All(r => r.Value.Rule == "C10"));
        Assert.AreEqual(0, outcome.Gate.Attempted);
        Assert.IsTrue(graph.Requests.All(r => r.Method == HttpMethod.Get));
        Assert.AreEqual("Weekly sync", outcome.Read!.Titles["m1"]);
    }

    [TestMethod]
    public async Task C4_a_failed_read_leaves_the_kept_plan_untouched()
    {
        var graph = FakeGraph.Sequence(
            () => GraphJson.Ok(GraphJson.Page(GraphJson.Next(2))),
            () => GraphJson.Status(HttpStatusCode.InternalServerError));
        var tasks = Tasks(Planning.SchedulerTests.T("a", 60));
        var kept = new PlannedBlock { BlockId = "k", TaskId = "a", StartUtc = Planning.SchedulerTests.L(11, 18, 15), EndUtc = Planning.SchedulerTests.L(11, 18, 16) };
        tasks.Blocks.Add(kept);

        var outcome = await DryRunCycle.RunAsync(Reader(graph), tasks, Options(), Now, new MemoryLog(), CancellationToken.None);

        Assert.AreEqual(ReadOutcome.Failed, outcome.ReadOutcome);
        Assert.IsNull(outcome.Plan);
        Assert.AreSame(kept, tasks.Blocks.Single());
    }

    [TestMethod]
    public async Task The_apps_own_managed_events_are_not_meetings_but_unknown_tagged_events_block_time()
    {
        // M2: an event with the app's tag that the event map does not hold (data lost, a crash) cannot be managed (C1),
        // so it counts as busy time; the app's own managed blocks do not.
        var own = GraphJson.Event("ev1", Planning.SchedulerTests.L(11, 18, 8), Planning.SchedulerTests.L(11, 18, 9), tag: "v1|old-block");
        var graph = new FakeGraph((_, _) => GraphJson.Ok(GraphJson.Page(null, own)));
        var tasks = Tasks(Planning.SchedulerTests.T("a", 60));
        await DryRunCycle.RunAsync(Reader(graph), tasks, Options(), Now, new MemoryLog(), CancellationToken.None);
        Assert.AreEqual(Planning.SchedulerTests.L(11, 18, 9, 5), tasks.Blocks.Single().StartUtc, "unknown tagged event: busy");

        var managed = Tasks(Planning.SchedulerTests.T("a", 60));
        managed.Booked.Add(new TaskPlanner.Core.Safety.BookedBlock { BlockId = "old-block", TaskId = "gone", EventId = "ev1", StartUtc = Planning.SchedulerTests.L(11, 18, 8), EndUtc = Planning.SchedulerTests.L(11, 18, 9) });
        await DryRunCycle.RunAsync(Reader(graph), managed, Options(), Now, new MemoryLog(), CancellationToken.None);
        Assert.AreEqual(Planning.SchedulerTests.L(11, 18, 8), managed.Blocks.Where(b => b.TaskId == "a").Single().StartUtc, "managed block: not a meeting");
    }

    [TestMethod]
    public async Task The_window_grows_a_week_at_a_time_until_the_work_fits()
    {
        var graph = new FakeGraph((_, _) => GraphJson.Ok(GraphJson.Page(null)));
        // Each workday takes at most 430 minutes (80 % rule); 3 days of window cannot hold 4 x 525 minutes.
        var tasks = Tasks(Enumerable.Range(1, 4).Select(i => Planning.SchedulerTests.T("t" + i, 525, createdOrder: i)).ToArray());

        var outcome = await DryRunCycle.RunAsync(Reader(graph), tasks, Options(startDays: 3), Now, new MemoryLog(), CancellationToken.None);

        Assert.AreEqual(10, outcome.WindowDays);
        Assert.AreEqual(2, graph.Requests.Count);
        Assert.IsTrue(outcome.Plan!.Status.Values.All(s => s.State == TaskState.Scheduled));
    }

    [TestMethod]
    public async Task An_occurrence_that_does_not_fit_its_day_does_not_grow_the_window()
    {
        var allDay = GraphJson.Event("m1", Planning.SchedulerTests.L(11, 18, 8), Planning.SchedulerTests.L(11, 18, 17));
        var graph = new FakeGraph((_, _) => GraphJson.Ok(GraphJson.Page(null, allDay)));
        var series = new TaskItem { Id = "s", Title = "series", EstimateMinutes = 30, Recurrence = new RecurrenceRule { Kind = RecurrenceKind.Daily, StartDate = new DateTime(2026, 11, 1) } };
        var tasks = Tasks(series);
        Series.Refresh(tasks.Tasks, new DateTime(2026, 11, 18), new PlanningRules());

        var outcome = await DryRunCycle.RunAsync(Reader(graph), tasks, Options(startDays: 14), Now, new MemoryLog(), CancellationToken.None);

        Assert.AreEqual(TaskState.DoesNotFit, outcome.Plan!.Status["s@20261118"].State);
        Assert.AreEqual(14, outcome.WindowDays);
        Assert.AreEqual(1, graph.Requests.Count);
    }
}
