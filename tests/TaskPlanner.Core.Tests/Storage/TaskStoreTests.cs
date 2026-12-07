using TaskPlanner.Core.Planning;
using TaskPlanner.Core.Tests.Support;
using TaskPlanner.Infrastructure.Storage;

namespace TaskPlanner.Core.Tests.Storage;

[TestClass]
public class TaskStoreTests
{
    [TestMethod]
    public void Loading_drops_blocks_the_screens_and_scheduler_cannot_use()
    {
        var data = new TasksFile();
        data.Tasks.Add(new TaskItem { Id = "t1", Title = "Made-up task", EstimateMinutes = 60 });
        data.Blocks.Add(new PlannedBlock { BlockId = "ok", TaskId = "t1", StartUtc = Utc.At(2026, 11, 18, 16), EndUtc = Utc.At(2026, 11, 18, 17) });
        data.Blocks.Add(new PlannedBlock { BlockId = "no-task", TaskId = null!, StartUtc = Utc.At(2026, 11, 18, 18), EndUtc = Utc.At(2026, 11, 18, 19) });
        data.Blocks.Add(new PlannedBlock { BlockId = "unknown-task", TaskId = "gone", StartUtc = Utc.At(2026, 11, 18, 18), EndUtc = Utc.At(2026, 11, 18, 19) });
        data.Blocks.Add(new PlannedBlock { BlockId = "backwards", TaskId = "t1", StartUtc = Utc.At(2026, 11, 18, 19), EndUtc = Utc.At(2026, 11, 18, 18) });
        data.Blocks.Add(new PlannedBlock { BlockId = "", TaskId = "t1", StartUtc = Utc.At(2026, 11, 18, 20), EndUtc = Utc.At(2026, 11, 18, 21) });
        var local = new DateTime(2026, 11, 19, 9, 0, 0, DateTimeKind.Local);
        data.Blocks.Add(new PlannedBlock { BlockId = "local", TaskId = "t1", StartUtc = local, EndUtc = local.AddHours(1) });
        data.Tasks.Add(null!);
        data.Tasks.Add(new TaskItem { Id = "t2", Title = "Other", EstimateMinutes = 30, WaitsFor = null! });

        var dropped = TasksFile.Sanitize(data);

        CollectionAssert.AreEqual(new[] { "ok", "local" }, data.Blocks.Select(b => b.BlockId).ToArray());
        Assert.AreEqual(5, dropped, "four unusable blocks and one empty task entry");
        Assert.IsTrue(data.Blocks.All(b => b.StartUtc.Kind == DateTimeKind.Utc && b.EndUtc.Kind == DateTimeKind.Utc));
        Assert.AreEqual(local.ToUniversalTime(), data.Blocks[1].StartUtc);
        Assert.AreEqual(2, data.Tasks.Count);
        Assert.IsNotNull(data.Tasks[1].WaitsFor);
    }

    [TestMethod]
    public void Loading_repairs_the_event_map_and_keeps_it_through_a_save()
    {
        using var dir = new TempDir();
        var file = Path.Combine(dir.Path, "tasks.json");
        var data = new TasksFile { Booked = null! };
        Assert.AreEqual(0, TasksFile.Sanitize(data));
        Assert.IsNotNull(data.Booked);

        var local = new DateTime(2026, 11, 19, 9, 0, 0, DateTimeKind.Local);
        data.Booked.Add(new TaskPlanner.Core.Safety.BookedBlock { BlockId = "b1", TaskId = "t1", EventId = "ev1", StartUtc = local, EndUtc = local.AddHours(1), Pinned = true });
        data.Booked.Add(new TaskPlanner.Core.Safety.BookedBlock { BlockId = "", TaskId = "t1", EventId = "ev2", StartUtc = Utc.At(2026, 11, 19, 15), EndUtc = Utc.At(2026, 11, 19, 16) });
        data.Booked.Add(new TaskPlanner.Core.Safety.BookedBlock { BlockId = "b3", TaskId = "t1", EventId = "", StartUtc = Utc.At(2026, 11, 19, 15), EndUtc = Utc.At(2026, 11, 19, 16) });
        data.Booked.Add(null!);
        Assert.AreEqual(3, TasksFile.Sanitize(data), "an entry without a block or event ID cannot prove ownership (C1)");
        Assert.AreEqual(DateTimeKind.Utc, data.Booked.Single().StartUtc.Kind);

        JsonFileStore.Save(file, data);
        var loaded = JsonFileStore.Load<TasksFile>(file)!;
        Assert.AreEqual("ev1", loaded.Booked.Single().EventId);
        Assert.IsTrue(loaded.Booked.Single().Pinned);
    }

    [TestMethod]
    public void Tasks_and_planned_blocks_round_trip_with_readable_enums()
    {
        using var dir = new TempDir();
        var file = Path.Combine(dir.Path, "tasks.json");
        var data = new TasksFile();
        data.Tasks.Add(new TaskItem
        {
            Id = "t1", Title = "Made-up task", Notes = "made-up notes", EstimateMinutes = 90, Priority = Priority.High,
            DeadlineKind = DeadlineKind.At, DeadlineLocal = new DateTime(2026, 11, 20, 15, 30, 0), WaitsFor = { "t0" }, CreatedUtc = Utc.At(2026, 11, 18, 15),
        });
        data.Blocks.Add(new PlannedBlock { BlockId = "b1", TaskId = "t1", StartUtc = Utc.At(2026, 11, 18, 16), EndUtc = Utc.At(2026, 11, 18, 17) });

        JsonFileStore.Save(file, data);
        var text = File.ReadAllText(file);
        Assert.IsTrue(text.Contains("\"High\"") && text.Contains("\"At\""), text);

        var loaded = JsonFileStore.Load<TasksFile>(file)!;
        var t = loaded.Tasks.Single();
        Assert.AreEqual(Priority.High, t.Priority);
        Assert.AreEqual(DeadlineKind.At, t.DeadlineKind);
        Assert.AreEqual(new DateTime(2026, 11, 20, 15, 30, 0), t.DeadlineLocal);
        CollectionAssert.AreEqual(new[] { "t0" }, t.WaitsFor);
        Assert.AreEqual(Utc.At(2026, 11, 18, 16), loaded.Blocks.Single().StartUtc);
        Assert.AreEqual(DateTimeKind.Utc, loaded.Blocks.Single().StartUtc.Kind);
    }

    [TestMethod]
    public void Loading_registers_titles_and_notes_as_sensitive()
    {
        var data = new TasksFile();
        data.Tasks.Add(new TaskItem { Id = "t1", Title = "Made-up task TITLE-1", Notes = "made-up NOTES-1", EstimateMinutes = 30 });
        var sensitive = new TaskPlanner.Infrastructure.Logging.SensitiveValues();
        TasksFile.RegisterSensitive(data, sensitive);
        CollectionAssert.IsSubsetOf(new[] { "Made-up task TITLE-1", "made-up NOTES-1" }, sensitive.Snapshot().ToArray());
    }
}
