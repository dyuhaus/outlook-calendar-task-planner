using System.Net;
using TaskPlanner.Core.Tests.Support;
using TaskPlanner.Infrastructure.Diagnostics;
using TaskPlanner.Infrastructure.Graph;
using TaskPlanner.Infrastructure.Logging;
using TaskPlanner.Infrastructure.Storage;

namespace TaskPlanner.Core.Tests.Logging;

/// <summary>
/// The log redaction test required by SPEC sections 12 and 16 and CLAUDE.md: known titles, notes, meeting details and
/// tokens are fed through the app's real logging, Graph and export code. If any of them reaches a log or an export,
/// this test fails, and a failed test stops the build and the release.
/// </summary>
[TestClass]
public class LogHygieneTests
{
    private const string TaskTitle = "Quarterly exam prep TITLE-7f3a";
    private const string TaskNotes = "Call back about the renewal NOTES-91bd";
    private const string MeetingSubject = "Merger discussion SUBJECT-2c4e";
    private const string MeetingBody = "Agenda attached BODY-5d6e";
    private const string AttendeeEmail = "jane.doe@example.org";
    private const string OrganizerName = "Pat Organizer ORG-8a9b";
    private const string Location = "Room 4 LOCATION-3f2a";

    private static readonly string[] Forbidden =
    {
        TaskTitle, TaskNotes, MeetingSubject, MeetingBody, AttendeeEmail, OrganizerName, Location, Fake.AccessToken, Fake.RefreshToken,
        "TITLE-7f3a", "NOTES-91bd", "SUBJECT-2c4e", "BODY-5d6e", "ORG-8a9b", "LOCATION-3f2a", "eyJ0eXAi", "AXoAfakeRefreshToken",
    };

    private static void AssertClean(string what, string text)
    {
        foreach (var f in Forbidden)
        {
            Assert.IsFalse(text.Contains(f, StringComparison.OrdinalIgnoreCase), $"{what} contains forbidden value '{f}':\n{text}");
        }

        Assert.IsFalse(text.Contains("Bearer ", StringComparison.Ordinal) && !text.Contains("Bearer " + Core.Logging.LogRedactor.Mask), $"{what} contains a bearer value:\n{text}");
    }

    private static string AllLogText(string dir) => string.Join("\n", Directory.GetFiles(dir, "*", SearchOption.AllDirectories).Select(File.ReadAllText));

    private static (TempDir dir, AppPaths paths, FileLog log, SensitiveValues sensitive) NewLog()
    {
        var dir = new TempDir();
        var paths = new AppPaths(dir.Path);
        paths.EnsureCreated();
        var sensitive = new SensitiveValues();
        sensitive.Add(TaskTitle);
        sensitive.Add(TaskNotes);
        return (dir, paths, new FileLog(paths.LogsDirectory, "0.1.0", sensitive, () => Utc.At(2026, 11, 18, 15)), sensitive);
    }

    [TestMethod]
    public void Known_titles_notes_and_tokens_passed_to_the_logger_never_reach_the_file()
    {
        var (dir, paths, log, _) = NewLog();
        using (dir)
        {
            log.Info("Tasks", "task.added", LogField.Of("title", TaskTitle), LogField.Of("notes", TaskNotes));
            log.Info("Auth", "token.received", LogField.Of("token", Fake.AccessToken), LogField.Of("header", "Bearer " + Fake.AccessToken), LogField.Of("rt", Fake.RefreshToken));
            log.Info("Graph", "graph.error", LogField.Of("body", "{\"subject\":\"x\",\"attendees\":[\"" + AttendeeEmail + "\"]}"));
            log.Warn("Tasks", "multi\nline", LogField.Of("v", "a\r\nINFO  forged line " + TaskTitle));
            log.Exception(LogLevel.Error, "Sync", "sync.crash", new InvalidOperationException("Failed on '" + TaskTitle + "' with token " + Fake.AccessToken, new Exception("inner " + TaskNotes + " " + AttendeeEmail)));

            AssertClean("log file", AllLogText(paths.LogsDirectory));
        }
    }

    [TestMethod]
    public async Task Meeting_content_and_tokens_seen_by_the_graph_client_never_reach_the_file()
    {
        var (dir, paths, log, _) = NewLog();
        using (dir)
        {
            var leaky = "\"subject\":\"" + MeetingSubject + "\",\"body\":{\"content\":\"" + MeetingBody + "\"},\"attendees\":[{\"emailAddress\":{\"address\":\"" + AttendeeEmail + "\"}}],"
                + "\"organizer\":{\"emailAddress\":{\"name\":\"" + OrganizerName + "\"}},\"location\":{\"displayName\":\"" + Location + "\"}";
            var graph = FakeGraph.Sequence(
                () => GraphJson.Ok(GraphJson.Page(GraphJson.Next(2), GraphJson.Event("e1", Utc.At(2026, 11, 18, 14), Utc.At(2026, 11, 18, 15), extra: leaky))),
                () => GraphJson.Status(HttpStatusCode.InternalServerError, "{\"error\":{\"code\":\"" + MeetingBody + "\",\"message\":\"" + MeetingSubject + " " + Fake.AccessToken + "\"}}"),
                () => GraphJson.Status(HttpStatusCode.Unauthorized, "{\"error\":{\"code\":\"InvalidAuthenticationToken\",\"message\":\"" + Fake.AccessToken + "\"}}"));
            using var reader = new GraphReader(graph, _ => Task.FromResult(Fake.AccessToken), log, new RecordingDelay());

            var first = await reader.ReadCalendarViewAsync(Utc.At(2026, 11, 18, 5), Utc.At(2026, 11, 25, 5), CancellationToken.None);
            var second = await reader.ReadCalendarViewAsync(Utc.At(2026, 11, 18, 5), Utc.At(2026, 11, 25, 5), CancellationToken.None);

            Assert.AreEqual(ReadOutcome.Failed, first.Outcome);
            var titled = FakeGraph.Sequence(() => GraphJson.Ok(GraphJson.Page(null, GraphJson.Event("t1", Utc.At(2026, 11, 18, 14), Utc.At(2026, 11, 18, 15), extra: "\"subject\":\"" + MeetingSubject + "\""))));
            using (var titledReader = new GraphReader(titled, _ => Task.FromResult(Fake.AccessToken), log, new RecordingDelay()))
            {
                var read = await titledReader.ReadCalendarViewAsync(Utc.At(2026, 11, 18, 5), Utc.At(2026, 11, 25, 5), CancellationToken.None);
                Assert.AreEqual(MeetingSubject, read.Titles["t1"], "the subject is read for display (C6, SPEC 0.8)");
            }

            Assert.AreEqual(ReadOutcome.AuthRequired, second.Outcome);
            var text = AllLogText(paths.LogsDirectory);
            Assert.IsTrue(text.Contains("graph.call"), "Graph calls are logged:\n" + text);
            AssertClean("log file", text);
        }
    }

    [TestMethod]
    public void A_title_or_token_already_in_a_log_file_is_removed_from_the_export()
    {
        var (dir, paths, log, sensitive) = NewLog();
        using (dir)
        {
            log.Info("App", "app.start");
            // Simulate a past defect that wrote secrets straight into the file.
            File.AppendAllText(Path.Combine(paths.LogsDirectory, FileLog.FileNameFor(Utc.At(2026, 11, 18))),
                "2026-11-18T15:00:00.000Z INFO  Bug v0.1.0 leaked title=" + TaskTitle + " token=" + Fake.AccessToken + " who=" + AttendeeEmail + "\n");

            var export = LogExporter.Build(paths, new AppSettings { TenantId = Fake.TenantId, ClientId = Fake.ClientId }, new[] { new KeyValuePair<string, string>("Version", "0.1.0") }, sensitive, Utc.At(2026, 11, 18, 16));

            foreach (var e in export.Entries)
            {
                AssertClean("export entry " + e.Name, e.Text);
            }

            using var zip = new System.IO.Compression.ZipArchive(new MemoryStream(export.ToZip()));
            foreach (var entry in zip.Entries)
            {
                using var reader = new StreamReader(entry.Open());
                AssertClean("zip entry " + entry.FullName, reader.ReadToEnd());
            }
        }
    }
}
