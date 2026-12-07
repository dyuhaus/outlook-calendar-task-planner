using TaskPlanner.Core.Tests.Support;
using TaskPlanner.Infrastructure.Diagnostics;
using TaskPlanner.Infrastructure.Logging;
using TaskPlanner.Infrastructure.Storage;

namespace TaskPlanner.Core.Tests.Diagnostics;

/// <summary>SPEC section 12 "Export for troubleshooting".</summary>
[TestClass]
public class LogExporterTests
{
    [TestMethod]
    public void Export_holds_recent_logs_about_and_masked_settings_only()
    {
        using var dir = new TempDir();
        var paths = new AppPaths(dir.Path);
        paths.EnsureCreated();
        File.WriteAllText(Path.Combine(paths.LogsDirectory, "taskplanner-20261118.log"), "today\n");
        File.WriteAllText(Path.Combine(paths.LogsDirectory, "taskplanner-20261029.log"), "old\n");
        File.WriteAllText(paths.TasksFile, "{\"formatVersion\":1}");
        Directory.CreateDirectory(Path.Combine(dir.Path, "auth"));
        File.WriteAllText(Path.Combine(dir.Path, "auth", "msal.cache"), "secret");

        var settings = new AppSettings { TenantId = Fake.TenantId, ClientId = Fake.ClientId, Binding = new Core.Identity.AccountBinding { TenantId = Fake.TenantId, UserObjectId = Fake.UserObjectId, CalendarId = Fake.CalendarId } };
        var export = LogExporter.Build(paths, settings, new[] { new KeyValuePair<string, string>("Version", "0.1.0"), new KeyValuePair<string, string>("Sign-in", "WAM") }, new SensitiveValues(), Utc.At(2026, 11, 18, 16));

        CollectionAssert.AreEquivalent(new[] { "about.txt", "settings.json", "logs/taskplanner-20261118.log" }, export.Entries.Select(e => e.Name).ToArray());
        var about = export.Entries.Single(e => e.Name == "about.txt").Text;
        Assert.IsTrue(about.Contains("Version: 0.1.0"), about);
        Assert.IsTrue(about.Contains("Sign-in: WAM"), about);

        var s = export.Entries.Single(e => e.Name == "settings.json").Text;
        foreach (var id in new[] { Fake.TenantId, Fake.ClientId, Fake.UserObjectId, Fake.CalendarId })
        {
            Assert.IsFalse(s.Contains(id), s);
        }

        Assert.IsTrue(s.Contains(LogExporter.MaskIdentifier(Fake.TenantId)), s);
        Assert.IsTrue(s.Contains("Eastern Standard Time"), s);
    }

    [TestMethod]
    public void Zip_contains_exactly_the_previewed_entries()
    {
        using var dir = new TempDir();
        var paths = new AppPaths(dir.Path);
        paths.EnsureCreated();
        File.WriteAllText(Path.Combine(paths.LogsDirectory, "taskplanner-20261118.log"), "line\n");
        var export = LogExporter.Build(paths, null, Array.Empty<KeyValuePair<string, string>>(), new SensitiveValues(), Utc.At(2026, 11, 18));

        using var zip = new System.IO.Compression.ZipArchive(new MemoryStream(export.ToZip()));
        CollectionAssert.AreEquivalent(export.Entries.Select(e => e.Name).ToArray(), zip.Entries.Select(e => e.FullName).ToArray());
        foreach (var e in export.Entries)
        {
            using var r = new StreamReader(zip.GetEntry(e.Name)!.Open());
            Assert.AreEqual(e.Text, r.ReadToEnd());
        }
    }

    [TestMethod]
    public void The_export_shows_the_planning_rules_and_booking_state_with_event_ids_masked()
    {
        // Gate 2 log review: the planning rules were missing from the exported settings.json.
        using var dir = new TempDir();
        var paths = new AppPaths(dir.Path);
        paths.EnsureCreated();
        var eventId = "AAMkAGI2TG93AAA=-made-up-event-id-0001";
        var settings = new AppSettings
        {
            TenantId = Fake.TenantId,
            BookingEnabled = true,
            Paused = true,
            WriteTest = new TaskPlanner.Infrastructure.Sync.WriteTestState { Step = TaskPlanner.Infrastructure.Sync.WriteTestStep.Passed, BlockId = "write-test-abc", EventId = eventId, PassedUtc = Utc.At(2026, 11, 19, 15) },
        };
        settings.Rules.DayEndMinutes = 960;
        settings.Rules.KeepFreePercent = 25;

        var s = LogExporter.Build(paths, settings, Array.Empty<KeyValuePair<string, string>>(), new SensitiveValues(), Utc.At(2026, 11, 19, 16)).Entries.Single(e => e.Name == "settings.json").Text;

        StringAssert.Contains(s, "\"dayEndMinutes\": 960");
        StringAssert.Contains(s, "\"keepFreePercent\": 25");
        StringAssert.Contains(s, "\"Monday\"");
        StringAssert.Contains(s, "\"bookingEnabled\": true");
        StringAssert.Contains(s, "\"paused\": true");
        StringAssert.Contains(s, "\"step\": \"Passed\"");
        Assert.IsFalse(s.Contains(eventId), s);
        StringAssert.Contains(s, LogExporter.MaskIdentifier(eventId));
    }

    [TestMethod]
    public void The_export_shows_the_kept_window_size_and_place()
    {
        // Gate 3 log review (2026-12-07): the window checks could not be confirmed from the export.
        using var dir = new TempDir();
        var paths = new AppPaths(dir.Path);
        paths.EnsureCreated();
        var settings = new AppSettings { WindowWidth = 960, WindowHeight = 1040, WindowLeft = 960, WindowTop = 0, WindowMaximized = false };

        var s = LogExporter.Build(paths, settings, Array.Empty<KeyValuePair<string, string>>(), new SensitiveValues(), Utc.At(2026, 12, 7, 16)).Entries.Single(e => e.Name == "settings.json").Text;

        StringAssert.Contains(s, "\"window\": {");
        StringAssert.Contains(s, "\"width\": 960");
        StringAssert.Contains(s, "\"height\": 1040");
        StringAssert.Contains(s, "\"left\": 960");
        StringAssert.Contains(s, "\"top\": 0");
        StringAssert.Contains(s, "\"maximized\": false");

        var none = LogExporter.Build(paths, new AppSettings(), Array.Empty<KeyValuePair<string, string>>(), new SensitiveValues(), Utc.At(2026, 12, 7, 16)).Entries.Single(e => e.Name == "settings.json").Text;
        StringAssert.Contains(none, "\"width\": null");
    }

    [TestMethod]
    public void Identifiers_are_masked_to_their_last_four_characters()
    {
        Assert.AreEqual("****5555", LogExporter.MaskIdentifier(Fake.TenantId));
        Assert.AreEqual("(not set)", LogExporter.MaskIdentifier(null));
        Assert.AreEqual("(not set)", LogExporter.MaskIdentifier(""));
        Assert.AreEqual("****", LogExporter.MaskIdentifier("abc"));
    }
}
