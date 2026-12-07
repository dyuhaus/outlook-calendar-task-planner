using System.Net;
using TaskPlanner.Core.Graph;
using TaskPlanner.Core.Tests.Support;
using TaskPlanner.Infrastructure.Graph;
using TaskPlanner.Infrastructure.SelfTest;

namespace TaskPlanner.Core.Tests.SelfTest;

/// <summary>The automated test run (v0.3.3): its results leave the work PC, so they must hold no title, address, token or ID.</summary>
[TestClass]
public class SelfTestTests
{
    private const string Title = "Made-up task title 4417";
    private const string Meeting = "Made-up board meeting 9911";
    private const string EventId = "AAMkAGI2THVSAAA=AAMkADMDAwMDAwMDAtMTExMS0yMjIyLTMzMzMtNDQ0NDQ0NDQ0NDQ0BGAAAAAAB";

    [TestMethod]
    public void The_scrubber_removes_titles_addresses_tokens_and_ids_but_keeps_counts_and_event_names()
    {
        var scrubber = new SelfTestScrubber(new[] { Title, Meeting });
        var text = "2026-12-07T16:11:00.123Z INFO Graph v0.3.3 graph.call method=POST endpoint=/me/calendar/events status=201 block=write-test-0f3c2a9e4b714d0e9a351c8e7b52d4a0 "
            + "requestId=6f3c2a9e-4b71-4d0e-9a35-1c8e7b52d4a0 event=" + EventId + " owner=someone@example.org " + Title + " " + Meeting
            + " token=eyJhbGciOiJIUzI1NiJ9.eyJzdWIiOiIxMjM0NTY3ODkwIn0.abc sync.view-without-tags then=tag-lookup-before-create created=3";

        var clean = scrubber.Scrub(text);

        foreach (var secret in new[] { Title, Meeting, "someone@example.org", "eyJ", EventId, "6f3c2a9e-4b71", "0f3c2a9e4b714d0e9a351c8e7b52d4a0" })
        {
            Assert.IsFalse(clean.Contains(secret, StringComparison.OrdinalIgnoreCase), secret + " in: " + clean);
        }

        StringAssert.Contains(clean, "graph.call method=POST endpoint=/me/calendar/events status=201");
        StringAssert.Contains(clean, "sync.view-without-tags then=tag-lookup-before-create created=3");
        Assert.AreEqual(scrubber.Scrub("x=" + EventId), scrubber.Scrub("x=" + EventId), "the same ID gets the same alias, so lines can be followed");
        Assert.AreNotEqual(new SelfTestScrubber(Array.Empty<string>()).Scrub(EventId), new SelfTestScrubber(Array.Empty<string>()).Scrub(EventId), "aliases differ between runs");
    }

    [TestMethod]
    public void The_report_counts_results_and_is_scrubbed()
    {
        var report = new SelfTestReport("0.3.3", Utc.At(2026, 12, 8, 14));
        report.Pass("9", "Booking", "Blocks booked", true, "created=4");
        report.Add("11", "Booking", "Moved in Outlook", CheckResult.Manual, "needs a change made in Outlook");
        report.Add("D1", "Read diagnostic", "Calendar view", CheckResult.Info, "tag found: no " + Title);
        report.FinishedUtc = Utc.At(2026, 12, 8, 14).AddMinutes(9);
        var scrubber = new SelfTestScrubber(new[] { Title });

        var text = report.ToText(scrubber);
        Assert.AreEqual("PASSED", report.Overall);
        StringAssert.Contains(text, "Overall: PASSED");
        StringAssert.Contains(text, "1 passed, 0 failed, 0 blocked, 1 manual, 1 info");
        Assert.IsFalse(text.Contains(Title));
        Assert.IsFalse(report.ToTsv(scrubber).Contains(Title));

        report.Pass("10", "Booking", "No duplicates", false, "created=1");
        Assert.AreEqual("FAILED", report.Overall);
    }

    [TestMethod]
    public void Every_diagnostic_read_is_an_allowed_read_only_calendar_request()
    {
        var variants = ReadDiagnostic.Variants(Utc.At(2026, 12, 8, 14), Utc.At(2026, 12, 8, 17), "write-test-abc", EventId);
        Assert.AreEqual(7, variants.Count);
        foreach (var v in variants)
        {
            Assert.IsTrue(GraphRequests.IsAllowedRequestUrl(v.Url, out var reason), v.Id + ": " + reason);
        }

        Assert.AreEqual(GraphRequests.TagLookup("write-test-abc"), variants.Single(v => v.Id == "D6").Url);
        Assert.IsFalse(variants.Single(v => v.Id == "D3").ImmutableIds);
    }

    [TestMethod]
    public void The_diagnostic_reduces_answers_to_counts()
    {
        var tag = "{\"id\":\"" + OwnershipTag.PropertyId + "\",\"value\":\"v1|b1\"}";
        var list = "{\"value\":[{\"id\":\"e1\",\"singleValueExtendedProperties\":[" + tag + "]},{\"id\":\"e2\"}],\"@odata.nextLink\":\"x\"}";
        var a = ReadDiagnostic.Analyse(list, "b1");
        Assert.IsTrue(a.Readable && a.TestTagFound && a.MorePages);
        Assert.AreEqual(2, a.Events);
        Assert.AreEqual(1, a.EventsWithAnyTag);

        var single = ReadDiagnostic.Analyse("{\"id\":\"e1\",\"singleValueExtendedProperties\":[" + tag + "]}", "b2");
        Assert.IsTrue(single.Readable);
        Assert.IsFalse(single.TestTagFound, "another block's tag");
        Assert.IsFalse(ReadDiagnostic.Analyse("not json", "b1").Readable);
    }

    [TestMethod]
    public async Task The_diagnostic_get_goes_through_the_read_guard_and_can_drop_immutable_ids()
    {
        var graph = FakeGraph.Sequence(() => GraphJson.Ok("{\"value\":[]}"), () => GraphJson.Ok("{\"value\":[]}"));
        using var reader = new GraphReader(graph, _ => Task.FromResult(Fake.AccessToken), new MemoryLog(), new RecordingDelay());
        var url = GraphRequests.CalendarView(Utc.At(2026, 12, 8, 14), Utc.At(2026, 12, 8, 17), true, 100);
        var with = await reader.DiagnosticGetAsync(url, true, CancellationToken.None);
        var without = await reader.DiagnosticGetAsync(url, false, CancellationToken.None);
        Assert.AreEqual(ReadOutcome.Complete, with.Outcome);
        Assert.IsTrue(graph.Requests[0].Prefer.Any(p => p.Contains("ImmutableId")));
        Assert.IsFalse(graph.Requests[1].Prefer.Any(p => p.Contains("ImmutableId")));

        var refused = await reader.DiagnosticGetAsync("https://graph.microsoft.com/v1.0/me/messages", true, CancellationToken.None);
        Assert.AreEqual(ReadOutcome.Failed, refused.Outcome, "C3: nothing outside /me/calendar");
        Assert.AreEqual(2, graph.Requests.Count);
    }

    [TestMethod]
    public void The_log_checks_count_write_test_calls_writes_and_secrets()
    {
        var log = string.Join("\n",
            "2026-12-07T15:00:00.000Z INFO Graph v0.3.2 graph.call method=POST endpoint=/me/calendar/events status=201 block=write-test-old",
            "2026-12-08T14:00:01.000Z INFO Graph v0.3.3 graph.call method=POST endpoint=/me/calendar/events status=201 block=write-test-new",
            "2026-12-08T14:00:02.000Z INFO Graph v0.3.3 graph.call method=GET endpoint=/me/calendar/events/{id} status=200",
            "2026-12-08T14:00:03.000Z INFO Graph v0.3.3 graph.call method=PATCH endpoint=/me/calendar/events/{id} status=200 block=write-test-new",
            "2026-12-08T14:00:04.000Z INFO Graph v0.3.3 graph.call method=DELETE endpoint=/me/calendar/events/{id} status=204 block=write-test-new",
            "2026-12-08T14:00:05.000Z INFO Sync v0.3.3 sync.match booked=2 both=0 idOnly=2 tagOnly=0 unmatched=0",
            "2026-12-08T14:00:06.000Z ERROR App v0.3.3 app.crash type=X",
            "    at Something " + Title);
        var scan = LogScan.FromText(log);

        CollectionAssert.AreEqual(new[] { "POST", "PATCH", "DELETE" }, scan.WriteTestCalls(Utc.At(2026, 12, 8, 14)).ToList());
        Assert.AreEqual((4, 4), scan.WriteCalls());
        Assert.AreEqual(1, scan.Occurrences(new[] { Title, "abc", "Sync", "Graph" }), "short single words are not searched: a meeting called Sync is not the log's sync.match");
        Assert.AreEqual(1, LogScan.Searchable(new[] { Title, "Sync", "made-up TASK title 4417" }).Count);
        Assert.AreEqual(0, scan.Count("eyJ"));
        Assert.AreEqual(1, scan.Events(Utc.At(2026, 12, 8, 14), "sync.match").Count);
        Assert.AreEqual(8, scan.Since(Utc.At(2026, 12, 7)).Count(), "continuation lines keep their entry's time");
    }

    [TestMethod]
    public void Check_21_counts_addresses_not_the_at_sign_in_repeating_task_ids()
    {
        // Gate 4 run of v1.0.1, 2026-12-07: '@' counted 10 because a repeating task's occurrence IDs are "series@yyyyMMdd".
        var scan = LogScan.FromText(string.Join("\n",
            "2026-12-07T18:30:37.624Z INFO  Tasks v1.0.1 task.deleted task=3f2a9c@20261207 tasks=34",
            "2026-12-07T18:30:37.628Z INFO  Tasks v1.0.1 task.deleted task=3f2a9c@20261208 tasks=33",
            "2026-12-07T18:30:38.000Z INFO  Auth v1.0.1 signin.ok who=someone@contoso.onmicrosoft.com",
            "2026-12-07T18:30:39.000Z INFO  Auth v1.0.1 signin.ok who=First.Last@example.org"));
        Assert.AreEqual(2, scan.Addresses());
    }
}
