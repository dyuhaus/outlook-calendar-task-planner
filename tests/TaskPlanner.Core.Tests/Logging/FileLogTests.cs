using System.Text.RegularExpressions;
using TaskPlanner.Core.Tests.Support;
using TaskPlanner.Infrastructure.Logging;

namespace TaskPlanner.Core.Tests.Logging;

[TestClass]
public class FileLogTests
{
    [TestMethod]
    public void Writes_one_utc_line_per_entry_with_level_component_version_and_fields()
    {
        using var dir = new TempDir();
        var log = new FileLog(dir.Path, "0.1.0", new SensitiveValues(), () => new DateTime(2026, 11, 18, 23, 59, 30, 123, DateTimeKind.Utc));
        log.Info("Graph", "graph.call", LogField.Of("method", "GET"), LogField.Of("status", 200), LogField.Of("ms", TimeSpan.FromMilliseconds(42)), LogField.Of("reason", "two words"), LogField.Of("ok", true), LogField.Of("none", null));

        var file = Path.Combine(dir.Path, "taskplanner-20261118.log");
        Assert.AreEqual(file, Path.Combine(dir.Path, FileLog.FileNameFor(new DateTime(2026, 11, 18, 23, 59, 30, DateTimeKind.Utc))));
        var lines = File.ReadAllLines(file);
        Assert.AreEqual(1, lines.Length);
        Assert.AreEqual("2026-11-18T23:59:30.123Z INFO  Graph v0.1.0 graph.call method=GET status=200 ms=42 reason=\"two words\" ok=true none=-", lines[0]);
    }

    [TestMethod]
    public void Line_breaks_in_values_cannot_forge_entries()
    {
        using var dir = new TempDir();
        var log = new FileLog(dir.Path, "0.1.0", new SensitiveValues(), () => Utc.At(2026, 11, 18));
        log.Warn("X", "evt", LogField.Of("v", "a\r\n2026-11-18T00:00:00.000Z INFO  Fake v0.1.0 forged"));
        Assert.AreEqual(1, File.ReadAllLines(Path.Combine(dir.Path, "taskplanner-20261118.log")).Length);
    }

    [TestMethod]
    public void Exceptions_are_logged_with_type_and_stack_trace()
    {
        using var dir = new TempDir();
        var log = new FileLog(dir.Path, "0.1.0", new SensitiveValues(), () => Utc.At(2026, 11, 18));
        try
        {
            throw new InvalidOperationException("boom");
        }
        catch (InvalidOperationException ex)
        {
            log.Exception(LogLevel.Error, "App", "app.crash", ex);
        }

        var text = File.ReadAllText(Path.Combine(dir.Path, "taskplanner-20261118.log"));
        Assert.IsTrue(text.Contains("ERROR App v0.1.0 app.crash"), text);
        Assert.IsTrue(text.Contains("System.InvalidOperationException"), text);
        Assert.IsTrue(text.Contains("boom"), text);
        Assert.IsTrue(Regex.IsMatch(text, @"\n\s+at "), text);
    }

    [TestMethod]
    public void Purge_deletes_only_this_apps_logs_older_than_14_days()
    {
        using var dir = new TempDir();
        foreach (var name in new[] { "taskplanner-20261103.log", "taskplanner-20261104.log", "taskplanner-20261118.log", "other.txt", "taskplanner-notadate.log" })
        {
            File.WriteAllText(Path.Combine(dir.Path, name), "x");
        }

        var log = new FileLog(dir.Path, "0.1.0", new SensitiveValues(), () => Utc.At(2026, 11, 18, 12));
        Assert.AreEqual(1, log.PurgeOld());
        CollectionAssert.AreEquivalent(
            new[] { "taskplanner-20261104.log", "taskplanner-20261118.log", "other.txt", "taskplanner-notadate.log" },
            Directory.GetFiles(dir.Path).Select(Path.GetFileName).ToArray());
    }

    [TestMethod]
    public void Concurrent_writes_all_land()
    {
        using var dir = new TempDir();
        var log = new FileLog(dir.Path, "0.1.0", new SensitiveValues(), () => Utc.At(2026, 11, 18));
        Parallel.For(0, 200, i => log.Info("X", "evt", LogField.Of("i", i)));
        Assert.AreEqual(200, File.ReadAllLines(Path.Combine(dir.Path, "taskplanner-20261118.log")).Length);
    }
}
