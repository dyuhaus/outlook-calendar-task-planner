using TaskPlanner.Core.Identity;
using TaskPlanner.Core.Tests.Support;
using TaskPlanner.Infrastructure.Storage;

namespace TaskPlanner.Core.Tests.Storage;

/// <summary>SPEC section 16 "Data safety": atomic saves, refusal to open newer-format data.</summary>
[TestClass]
public class JsonFileStoreTests
{
    [TestMethod]
    public void Settings_round_trip()
    {
        using var dir = new TempDir();
        var file = Path.Combine(dir.Path, "settings.json");
        var s = new AppSettings
        {
            TenantId = Fake.TenantId,
            ClientId = Fake.ClientId,
            StartAtSignIn = true,
            Binding = new AccountBinding { TenantId = Fake.TenantId, UserObjectId = Fake.UserObjectId, CalendarId = Fake.CalendarId, BoundAtUtc = Utc.At(2026, 11, 18, 15) },
        };

        JsonFileStore.Save(file, s);
        var loaded = JsonFileStore.Load<AppSettings>(file)!;

        Assert.AreEqual(Fake.TenantId, loaded.TenantId);
        Assert.AreEqual(Fake.ClientId, loaded.ClientId);
        Assert.IsTrue(loaded.StartAtSignIn);
        Assert.AreEqual("Eastern Standard Time", loaded.TimeZoneId);
        Assert.AreEqual(Fake.CalendarId, loaded.Binding!.CalendarId);
        Assert.AreEqual(Utc.At(2026, 11, 18, 15), loaded.Binding.BoundAtUtc);
        Assert.AreEqual(DateTimeKind.Utc, loaded.Binding.BoundAtUtc.Kind);
        Assert.IsTrue(File.ReadAllText(file).Contains("\"formatVersion\": 1"));
    }

    [TestMethod]
    public void Planning_rules_round_trip_and_v01_files_get_the_defaults()
    {
        using var dir = new TempDir();
        var file = Path.Combine(dir.Path, "settings.json");
        var s = new AppSettings();
        s.Rules.WorkDays = new List<DayOfWeek> { DayOfWeek.Monday, DayOfWeek.Saturday };
        s.Rules.DayStartMinutes = 7 * 60 + 30;
        s.Rules.KeepFreePercent = 25;
        JsonFileStore.Save(file, s);
        var loaded = JsonFileStore.Load<AppSettings>(file)!;
        CollectionAssert.AreEqual(new[] { DayOfWeek.Monday, DayOfWeek.Saturday }, loaded.Rules.WorkDays);
        Assert.AreEqual(450, loaded.Rules.DayStartMinutes);
        Assert.AreEqual(25, loaded.Rules.KeepFreePercent);
        Assert.IsTrue(File.ReadAllText(file).Contains("\"Saturday\""), "days are stored by name");

        // A settings.json written by v0.1 has no rules: it loads with the SPEC section 9 defaults.
        File.WriteAllText(file, "{ \"formatVersion\": 1, \"timeZoneId\": \"Eastern Standard Time\" }");
        var old = JsonFileStore.Load<AppSettings>(file)!;
        CollectionAssert.AreEqual(new[] { DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday }, old.Rules.WorkDays);
        Assert.AreEqual(480, old.Rules.DayStartMinutes);
        Assert.AreEqual(1020, old.Rules.DayEndMinutes);
        Assert.AreEqual(0, TaskPlanner.Core.Planning.RulesValidation.Validate(old.Rules).Count);
    }

    [TestMethod]
    public void Window_size_round_trips_and_v03_files_have_none()
    {
        using var dir = new TempDir();
        var file = Path.Combine(dir.Path, "settings.json");
        var s = new AppSettings { WindowWidth = 900.5, WindowHeight = 640, WindowMaximized = true, WindowLeft = -1500, WindowTop = 12 };
        JsonFileStore.Save(file, s);
        var loaded = JsonFileStore.Load<AppSettings>(file)!;
        Assert.AreEqual(900.5, loaded.WindowWidth);
        Assert.AreEqual(640.0, loaded.WindowHeight);
        Assert.IsTrue(loaded.WindowMaximized);
        Assert.AreEqual(-1500.0, loaded.WindowLeft, "v0.3.2: the place is kept too");
        Assert.AreEqual(12.0, loaded.WindowTop);

        // A settings.json written by v0.3.0 has no window size: the window opens at the default size.
        File.WriteAllText(file, "{ \"formatVersion\": 1, \"timeZoneId\": \"Eastern Standard Time\" }");
        var old = JsonFileStore.Load<AppSettings>(file)!;
        Assert.IsNull(old.WindowWidth);
        Assert.IsNull(old.WindowHeight);
        Assert.IsFalse(old.WindowMaximized);
        Assert.IsNull(old.WindowLeft);
        Assert.IsNull(old.WindowTop);
    }

    [TestMethod]
    public void Missing_file_loads_as_null() => Assert.IsNull(JsonFileStore.Load<AppSettings>(Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".json")));

    [TestMethod]
    public void Data_from_a_newer_version_is_refused_and_left_untouched()
    {
        using var dir = new TempDir();
        var file = Path.Combine(dir.Path, "settings.json");
        const string newer = "{\"formatVersion\": 2, \"tenantId\": \"x\"}";
        File.WriteAllText(file, newer);
        Assert.ThrowsExactly<NewerDataFormatException>(() => JsonFileStore.Load<AppSettings>(file));
        Assert.AreEqual(newer, File.ReadAllText(file));
    }

    [TestMethod]
    public void Corrupt_data_is_refused_and_left_untouched()
    {
        using var dir = new TempDir();
        var file = Path.Combine(dir.Path, "settings.json");
        File.WriteAllText(file, "{not json");
        Assert.ThrowsExactly<DataFileCorruptException>(() => JsonFileStore.Load<AppSettings>(file));
        Assert.AreEqual("{not json", File.ReadAllText(file));
    }

    [TestMethod]
    public void Save_replaces_atomically_and_leaves_no_temp_files()
    {
        using var dir = new TempDir();
        var file = Path.Combine(dir.Path, "settings.json");
        JsonFileStore.Save(file, new AppSettings { TenantId = "first" });
        JsonFileStore.Save(file, new AppSettings { TenantId = "second" });
        Assert.AreEqual("second", JsonFileStore.Load<AppSettings>(file)!.TenantId);
        CollectionAssert.AreEqual(new[] { "settings.json" }, Directory.GetFiles(dir.Path).Select(Path.GetFileName).ToArray());
    }

    [TestMethod]
    public void Pre_upgrade_backup_copies_the_data_files_only()
    {
        using var dir = new TempDir();
        var paths = new AppPaths(dir.Path);
        paths.EnsureCreated();
        File.WriteAllText(paths.SettingsFile, "{\"formatVersion\":1}");
        File.WriteAllText(paths.TasksFile, "{\"formatVersion\":1}");
        File.WriteAllText(Path.Combine(paths.LogsDirectory, "taskplanner-20261118.log"), "log");

        var backup = BackupService.CreatePreUpgradeBackup(paths, "0.1.0", Utc.At(2026, 11, 18, 15, 30));

        Assert.IsNotNull(backup);
        StringAssert.StartsWith(backup, paths.BackupsDirectory);
        Assert.IsTrue(Path.GetFileName(backup)!.StartsWith("pre-upgrade-0.1.0-20261118T153000Z"), backup);
        CollectionAssert.AreEquivalent(new[] { "settings.json", "tasks.json" }, Directory.GetFiles(backup!).Select(Path.GetFileName).ToArray());
    }

    [TestMethod]
    public void Pre_upgrade_backup_with_no_data_returns_null()
    {
        using var dir = new TempDir();
        Assert.IsNull(BackupService.CreatePreUpgradeBackup(new AppPaths(dir.Path), "0.1.0", Utc.At(2026, 11, 18)));
    }
}
