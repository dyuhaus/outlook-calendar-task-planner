using TaskPlanner.Core.Planning;
using TaskPlanner.Core.Tests.Support;
using TaskPlanner.Infrastructure.Storage;

namespace TaskPlanner.Core.Tests.Storage;

/// <summary>SPEC section 13: daily copies, 7 kept, the two data files only, restore loads without writing.</summary>
[TestClass]
public class BackupTests
{
    private static AppPaths Paths(TempDir dir)
    {
        var paths = new AppPaths(dir.Path);
        paths.EnsureCreated();
        var tasks = new TasksFile();
        tasks.Tasks.Add(new TaskItem { Id = "t1", Title = "Made-up task", EstimateMinutes = 60 });
        JsonFileStore.Save(paths.TasksFile, tasks);
        JsonFileStore.Save(paths.SettingsFile, new AppSettings());
        File.WriteAllText(Path.Combine(paths.LogsDirectory, "taskplanner.log"), "log line");
        return paths;
    }

    [TestMethod]
    public void One_daily_copy_per_day_with_only_the_two_data_files()
    {
        using var dir = new TempDir();
        var paths = Paths(dir);
        var first = BackupService.CreateDailyBackup(paths, new DateTime(2026, 12, 7));
        Assert.IsNotNull(first);
        CollectionAssert.AreEquivalent(new[] { "settings.json", "tasks.json" }, Directory.GetFiles(first!).Select(Path.GetFileName).ToArray());
        Assert.IsNull(BackupService.CreateDailyBackup(paths, new DateTime(2026, 12, 7)), "once a day");
        Assert.IsFalse(Directory.GetDirectories(paths.BackupsDirectory).Any(d => Path.GetFileName(d).StartsWith('.')), "no temporary folder left");
    }

    [TestMethod]
    public void The_last_seven_daily_copies_are_kept_and_one_pre_upgrade_copy()
    {
        using var dir = new TempDir();
        var paths = Paths(dir);
        BackupService.CreatePreUpgradeBackup(paths, "0.3.2", new DateTime(2026, 11, 1, 0, 0, 0, DateTimeKind.Utc));
        Thread.Sleep(20);
        BackupService.CreatePreUpgradeBackup(paths, "0.3.3", new DateTime(2026, 12, 7, 0, 0, 0, DateTimeKind.Utc));
        for (var d = 1; d <= 10; d++)
        {
            BackupService.CreateDailyBackup(paths, new DateTime(2026, 12, d));
        }

        var names = Directory.GetDirectories(paths.BackupsDirectory).Select(Path.GetFileName).OrderBy(n => n).ToArray();
        CollectionAssert.AreEqual(new[] { "daily-20261204", "daily-20261205", "daily-20261206", "daily-20261207", "daily-20261208", "daily-20261209", "daily-20261210" },
            names.Where(n => n!.StartsWith("daily-")).ToArray());
        Assert.AreEqual(1, names.Count(n => n!.StartsWith("pre-upgrade-0.3.3")));
        Assert.AreEqual(0, names.Count(n => n!.StartsWith("pre-upgrade-0.3.2")));
    }

    [TestMethod]
    public void A_copy_to_a_chosen_folder_and_a_load_for_restore()
    {
        using var dir = new TempDir();
        using var target = new TempDir();
        var paths = Paths(dir);
        var folder = BackupService.SaveCopyTo(paths, target.Path, new DateTime(2026, 12, 7, 9, 30, 0));
        Assert.IsTrue(File.Exists(Path.Combine(folder, "tasks.json")));
        var (tasks, settings) = BackupService.Load(folder);
        Assert.AreEqual("t1", tasks.Tasks.Single().Id);
        Assert.IsNotNull(settings);
        Assert.AreEqual(0, BackupService.List(paths).Count, "a copy elsewhere is not in the app's list");
        BackupService.CreateDailyBackup(paths, new DateTime(2026, 12, 7));
        Assert.AreEqual("daily-20261207", BackupService.List(paths).Single().Name);
    }

    [TestMethod]
    public void A_backup_from_a_newer_version_is_refused()
    {
        using var dir = new TempDir();
        var folder = Path.Combine(dir.Path, "b");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "tasks.json"), "{\"formatVersion\": 99, \"tasks\": []}");
        Assert.ThrowsExactly<NewerDataFormatException>(() => BackupService.Load(folder));
    }
}
