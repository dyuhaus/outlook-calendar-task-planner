using System.Net;
using TaskPlanner.Core.Graph;
using TaskPlanner.Core.Tests.Support;
using TaskPlanner.Infrastructure.Graph;

namespace TaskPlanner.Core.Tests.Graph;

/// <summary>SPEC section 7 calls 1 and 2, paging and errors; controls C3, C4, C6, C11 on the read path.</summary>
[TestClass]
public class GraphReaderTests
{
    private static readonly DateTime From = Utc.At(2026, 11, 18, 5);
    private static readonly DateTime To = Utc.At(2026, 11, 25, 5);

    private static GraphReader Reader(FakeGraph graph, RecordingDelay? delay = null, GraphReaderOptions? options = null, AccessTokenProvider? tokens = null)
        => new(graph, tokens ?? (_ => Task.FromResult(Fake.AccessToken)), new MemoryLog(), delay ?? new RecordingDelay(), options);

    private static string Ev(string id, int hour, string? tag = null) => GraphJson.Event(id, Utc.At(2026, 11, 18, hour), Utc.At(2026, 11, 18, hour + 1), tag: tag);

    [TestMethod]
    public async Task Every_request_is_a_get_with_token_immutable_ids_utc_and_a_client_request_id()
    {
        var graph = FakeGraph.Sequence(() => GraphJson.Ok(GraphJson.Page(null, Ev("e1", 15))));
        await Reader(graph).ReadCalendarViewAsync(From, To, CancellationToken.None);

        var r = graph.Requests.Single();
        Assert.AreEqual(HttpMethod.Get, r.Method);
        Assert.AreEqual("Bearer " + Fake.AccessToken, r.Authorization);
        CollectionAssert.Contains(r.Prefer.ToArray(), "IdType=\"ImmutableId\"");
        CollectionAssert.Contains(r.Prefer.ToArray(), "outlook.timezone=\"UTC\"");
        Assert.IsTrue(Guid.TryParse(r.ClientRequestId, out _));
    }

    [TestMethod]
    public async Task Follows_every_page()
    {
        var graph = FakeGraph.Sequence(
            () => GraphJson.Ok(GraphJson.Page(GraphJson.Next(2), Ev("e1", 14), Ev("e2", 15))),
            () => GraphJson.Ok(GraphJson.Page(GraphJson.Next(4), Ev("e3", 16), Ev("e4", 17))),
            () => GraphJson.Ok(GraphJson.Page(null, Ev("e5", 18))));

        var result = await Reader(graph).ReadCalendarViewAsync(From, To, CancellationToken.None);

        Assert.AreEqual(ReadOutcome.Complete, result.Outcome);
        Assert.AreEqual(3, result.Pages);
        CollectionAssert.AreEqual(new[] { "e1", "e2", "e3", "e4", "e5" }, result.Events.Select(e => e.Id).ToArray());
        Assert.AreEqual(GraphJson.Next(2), graph.Requests[1].Uri.AbsoluteUri);
        Assert.IsTrue(result.OwnershipTagsRead);
        Assert.IsTrue(result.AllowsWrites);
    }

    [TestMethod]
    public async Task C4_a_failure_on_page_2_of_3_returns_no_events_at_all()
    {
        var graph = FakeGraph.Sequence(
            () => GraphJson.Ok(GraphJson.Page(GraphJson.Next(2), Ev("e1", 14))),
            () => GraphJson.Status(HttpStatusCode.InternalServerError),
            () => GraphJson.Ok(GraphJson.Page(null, Ev("e3", 16))));

        var result = await Reader(graph).ReadCalendarViewAsync(From, To, CancellationToken.None);

        Assert.AreEqual(ReadOutcome.Failed, result.Outcome);
        Assert.AreEqual(0, result.Events.Count);
        Assert.AreEqual(500, result.StatusCode);
        Assert.IsFalse(result.AllowsWrites);
        Assert.AreEqual(2, graph.Requests.Count);
    }

    [TestMethod]
    public async Task C4_a_malformed_page_fails_the_whole_read()
    {
        var graph = FakeGraph.Sequence(
            () => GraphJson.Ok(GraphJson.Page(GraphJson.Next(2), Ev("e1", 14))),
            () => GraphJson.Ok("{\"value\":[{\"id\":"));
        var result = await Reader(graph).ReadCalendarViewAsync(From, To, CancellationToken.None);
        Assert.AreEqual(ReadOutcome.Failed, result.Outcome);
        Assert.AreEqual(0, result.Events.Count);
    }

    [TestMethod]
    public async Task C4_an_event_without_an_id_or_with_a_non_utc_time_fails_the_read()
    {
        var noId = FakeGraph.Sequence(() => GraphJson.Ok(GraphJson.Page(null, Ev("e1", 14).Replace("\"id\":\"e1\",", ""))));
        Assert.AreEqual(ReadOutcome.Failed, (await Reader(noId).ReadCalendarViewAsync(From, To, CancellationToken.None)).Outcome);

        var pacific = FakeGraph.Sequence(() => GraphJson.Ok(GraphJson.Page(null, GraphJson.Event("e1", Utc.At(2026, 11, 18, 14), Utc.At(2026, 11, 18, 15), timeZone: "Pacific Standard Time"))));
        Assert.AreEqual(ReadOutcome.Failed, (await Reader(pacific).ReadCalendarViewAsync(From, To, CancellationToken.None)).Outcome);
    }

    [TestMethod]
    public async Task Network_errors_are_retried_then_fail_the_read()
    {
        var graph = new FakeGraph((_, _) => throw new HttpRequestException("connection reset"));
        var delay = new RecordingDelay();
        var result = await Reader(graph, delay).ReadCalendarViewAsync(From, To, CancellationToken.None);
        Assert.AreEqual(ReadOutcome.Failed, result.Outcome);
        Assert.AreEqual(3, graph.Requests.Count);
        Assert.AreEqual(2, delay.Delays.Count);
    }

    [TestMethod]
    public async Task A_next_link_to_another_host_is_refused_and_the_token_never_leaves_graph()
    {
        var graph = FakeGraph.Sequence(
            () => GraphJson.Ok(GraphJson.Page("https://evil.example/v1.0/me/calendar/calendarView?$skip=2", Ev("e1", 14))),
            () => GraphJson.Ok(GraphJson.Page(null)));

        var result = await Reader(graph).ReadCalendarViewAsync(From, To, CancellationToken.None);

        Assert.AreEqual(ReadOutcome.Failed, result.Outcome);
        Assert.AreEqual(0, result.Events.Count);
        Assert.AreEqual(1, graph.Requests.Count);
        Assert.IsTrue(graph.Requests.All(r => r.Uri.Host == "graph.microsoft.com"));
    }

    [TestMethod]
    public async Task C3_a_next_link_into_another_calendar_is_refused()
    {
        var graph = FakeGraph.Sequence(
            () => GraphJson.Ok(GraphJson.Page("https://graph.microsoft.com/v1.0/me/calendars/AAMkOther/calendarView?$skip=2", Ev("e1", 14))),
            () => GraphJson.Ok(GraphJson.Page(null)));
        var result = await Reader(graph).ReadCalendarViewAsync(From, To, CancellationToken.None);
        Assert.AreEqual(ReadOutcome.Failed, result.Outcome);
        Assert.AreEqual(1, graph.Requests.Count);
    }

    [TestMethod]
    public async Task Too_many_pages_fail_the_read()
    {
        var graph = new FakeGraph((_, i) => GraphJson.Ok(GraphJson.Page(GraphJson.Next((i + 1) * 2), Ev("e" + i, 14))));
        var result = await Reader(graph, options: new GraphReaderOptions { MaxPages = 2 }).ReadCalendarViewAsync(From, To, CancellationToken.None);
        Assert.AreEqual(ReadOutcome.Failed, result.Outcome);
        Assert.AreEqual(2, graph.Requests.Count);
    }

    [TestMethod]
    public async Task Throttling_waits_for_retry_after_capped_at_one_minute()
    {
        HttpResponseMessage Throttled(string retryAfter)
        {
            var r = GraphJson.Status((HttpStatusCode)429);
            r.Headers.TryAddWithoutValidation("Retry-After", retryAfter);
            return r;
        }

        var graph = FakeGraph.Sequence(() => Throttled("2"), () => Throttled("3600"), () => GraphJson.Ok(GraphJson.Page(null, Ev("e1", 14))));
        var delay = new RecordingDelay();
        var result = await Reader(graph, delay).ReadCalendarViewAsync(From, To, CancellationToken.None);

        Assert.AreEqual(ReadOutcome.Complete, result.Outcome);
        CollectionAssert.AreEqual(new[] { TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(60) }, delay.Delays.ToArray());
    }

    [TestMethod]
    public async Task Service_unavailable_is_retried_up_to_three_attempts()
    {
        var graph = new FakeGraph((_, _) => GraphJson.Status(HttpStatusCode.ServiceUnavailable));
        var result = await Reader(graph).ReadCalendarViewAsync(From, To, CancellationToken.None);
        Assert.AreEqual(ReadOutcome.Failed, result.Outcome);
        Assert.AreEqual(3, graph.Requests.Count);
        Assert.AreEqual(503, result.StatusCode);
    }

    [TestMethod]
    [DataRow(HttpStatusCode.Unauthorized)]
    [DataRow(HttpStatusCode.Forbidden)]
    public async Task C11_401_and_403_stop_at_once_and_ask_for_sign_in(HttpStatusCode code)
    {
        var graph = new FakeGraph((_, _) => GraphJson.Status(code));
        var result = await Reader(graph).ReadCalendarViewAsync(From, To, CancellationToken.None);
        Assert.AreEqual(ReadOutcome.AuthRequired, result.Outcome);
        Assert.AreEqual(1, graph.Requests.Count);
        Assert.AreEqual(0, result.Events.Count);
    }

    [TestMethod]
    public async Task When_sign_in_is_needed_no_request_is_sent()
    {
        var graph = new FakeGraph((_, _) => GraphJson.Ok(GraphJson.Page(null)));
        var result = await Reader(graph, tokens: _ => throw new AuthenticationRequiredException("interaction required")).ReadCalendarViewAsync(From, To, CancellationToken.None);
        Assert.AreEqual(ReadOutcome.AuthRequired, result.Outcome);
        Assert.AreEqual(0, graph.Requests.Count);
    }

    [TestMethod]
    public async Task If_graph_refuses_the_tag_expand_the_read_is_repeated_without_it_and_flagged()
    {
        var graph = FakeGraph.Sequence(
            () => GraphJson.Status(HttpStatusCode.BadRequest, "{\"error\":{\"code\":\"BadRequest\"}}"),
            () => GraphJson.Ok(GraphJson.Page(null, Ev("e1", 14))));

        var result = await Reader(graph).ReadCalendarViewAsync(From, To, CancellationToken.None);

        Assert.AreEqual(ReadOutcome.Complete, result.Outcome);
        Assert.IsFalse(result.OwnershipTagsRead);
        Assert.IsFalse(result.AllowsWrites);
        Assert.IsTrue(graph.Requests[0].Uri.Query.Contains("expand", StringComparison.OrdinalIgnoreCase));
        Assert.IsFalse(graph.Requests[1].Uri.Query.Contains("expand", StringComparison.OrdinalIgnoreCase));
    }

    [TestMethod]
    public async Task Ownership_tag_and_event_fields_are_parsed()
    {
        var graph = FakeGraph.Sequence(() => GraphJson.Ok(GraphJson.Page(null,
            GraphJson.Event("mine", Utc.At(2026, 11, 18, 14), Utc.At(2026, 11, 18, 15), showAs: "oof", tag: "v1|blk_0001"),
            GraphJson.Event("allday", Utc.At(2026, 11, 19), Utc.At(2026, 11, 20), showAs: "free", allDay: true, cancelled: true, type: "occurrence"))));

        var result = await Reader(graph).ReadCalendarViewAsync(From, To, CancellationToken.None);

        var mine = result.Events[0];
        Assert.AreEqual("v1|blk_0001", mine.OwnershipTag);
        Assert.AreEqual(Utc.At(2026, 11, 18, 14), mine.StartUtc);
        Assert.AreEqual(DateTimeKind.Utc, mine.StartUtc.Kind);
        Assert.AreEqual(Core.Calendar.FreeBusyStatus.OutOfOffice, mine.ShowAs);
        var allDay = result.Events[1];
        Assert.IsNull(allDay.OwnershipTag);
        Assert.IsTrue(allDay.IsAllDay);
        Assert.IsTrue(allDay.IsCancelled);
        Assert.AreEqual(Core.Calendar.EventKind.Occurrence, allDay.Kind);
    }

    [TestMethod]
    public async Task Meeting_titles_come_back_apart_from_the_events_the_scheduler_sees()
    {
        var graph = FakeGraph.Sequence(() => GraphJson.Ok(GraphJson.Page(null,
            GraphJson.Event("m1", Utc.At(2026, 11, 18, 14), Utc.At(2026, 11, 18, 15), extra: "\"subject\":\"Weekly sync\""),
            GraphJson.Event("m2", Utc.At(2026, 11, 18, 16), Utc.At(2026, 11, 18, 17)))));

        var result = await Reader(graph).ReadCalendarViewAsync(From, To, CancellationToken.None);

        Assert.AreEqual(ReadOutcome.Complete, result.Outcome);
        Assert.AreEqual("Weekly sync", result.Titles["m1"]);
        Assert.IsFalse(result.Titles.ContainsKey("m2"), "an event without a subject has no title entry");
        Assert.AreEqual(2, result.Events.Count);
    }

    [TestMethod]
    public async Task A_failed_read_returns_no_titles_either()
    {
        var graph = FakeGraph.Sequence(
            () => GraphJson.Ok(GraphJson.Page(GraphJson.Next(2), GraphJson.Event("m1", Utc.At(2026, 11, 18, 14), Utc.At(2026, 11, 18, 15), extra: "\"subject\":\"Weekly sync\""))),
            () => GraphJson.Status(HttpStatusCode.InternalServerError));
        var result = await Reader(graph).ReadCalendarViewAsync(From, To, CancellationToken.None);
        Assert.AreEqual(ReadOutcome.Failed, result.Outcome);
        Assert.AreEqual(0, result.Titles.Count);
    }

    [TestMethod]
    public async Task C6_every_captured_request_is_an_allowed_get_that_names_no_meeting_content()
    {
        var graph = FakeGraph.Sequence(
            () => GraphJson.Ok("{\"id\":\"" + Fake.CalendarId + "\",\"name\":\"Calendar\",\"owner\":{\"name\":\"Test User\",\"address\":\"test.user@example.org\"}}"),
            () => GraphJson.Status(HttpStatusCode.BadRequest),
            () => GraphJson.Ok(GraphJson.Page(GraphJson.Next(2), Ev("e1", 14))),
            () => GraphJson.Ok(GraphJson.Page(null, Ev("e2", 15))));
        using var reader = Reader(graph);
        await reader.GetPrimaryCalendarAsync(CancellationToken.None);
        await reader.ReadCalendarViewAsync(From, To, CancellationToken.None);

        Assert.AreEqual(4, graph.Requests.Count);
        foreach (var r in graph.Requests)
        {
            Assert.AreEqual(HttpMethod.Get, r.Method);
            Assert.IsTrue(GraphRequests.IsAllowedRequestUrl(r.Uri.AbsoluteUri, out var reason), reason);
            var decoded = Uri.UnescapeDataString(r.Uri.Query);
            foreach (var f in GraphRequests.ForbiddenFields)
            {
                Assert.IsFalse(System.Text.RegularExpressions.Regex.IsMatch(decoded, "\\b" + f + "\\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase), f + " in " + decoded);
            }
        }
    }

    [TestMethod]
    public async Task Primary_calendar_returns_id_name_and_owner()
    {
        var graph = FakeGraph.Sequence(() => GraphJson.Ok("{\"id\":\"" + Fake.CalendarId + "\",\"name\":\"Calendar\",\"owner\":{\"name\":\"Test User\",\"address\":\"test.user@example.org\"}}", "req-cal"));
        using var reader = Reader(graph);
        var cal = await reader.GetPrimaryCalendarAsync(CancellationToken.None);

        Assert.AreEqual(ReadOutcome.Complete, cal.Outcome);
        Assert.AreEqual(Fake.CalendarId, cal.CalendarId);
        Assert.AreEqual("Calendar", cal.Name);
        Assert.AreEqual("test.user@example.org", cal.OwnerAddress);
        Assert.AreEqual("req-cal", cal.RequestId);
        Assert.AreEqual(GraphRequests.PrimaryCalendar(), graph.Requests.Single().Uri.OriginalString);
    }

    [TestMethod]
    public async Task Primary_calendar_401_asks_for_sign_in()
    {
        var graph = new FakeGraph((_, _) => GraphJson.Status(HttpStatusCode.Unauthorized));
        using var reader = Reader(graph);
        Assert.AreEqual(ReadOutcome.AuthRequired, (await reader.GetPrimaryCalendarAsync(CancellationToken.None)).Outcome);
    }

    [TestMethod]
    public async Task One_event_can_be_read_by_its_id_to_confirm_a_move_or_a_deletion()
    {
        var graph = FakeGraph.Sequence(
            () => GraphJson.Ok(GraphJson.Event("ev1", Utc.At(2026, 12, 28, 14), Utc.At(2026, 12, 28, 15), tag: "v1|b1")),
            () => GraphJson.Status(System.Net.HttpStatusCode.NotFound, "{\"error\":{\"code\":\"ErrorItemNotFound\"}}"),
            () => GraphJson.Status(System.Net.HttpStatusCode.Unauthorized),
            () => GraphJson.Status(System.Net.HttpStatusCode.InternalServerError));
        using var reader = new GraphReader(graph, _ => Task.FromResult(Fake.AccessToken), new MemoryLog(), new RecordingDelay());

        var found = await reader.ReadEventAsync("ev1", CancellationToken.None);
        Assert.AreEqual(TaskPlanner.Core.Safety.ReReadStatus.Found, found.Status);
        Assert.AreEqual("v1|b1", found.Event!.OwnershipTag);
        Assert.AreEqual(Utc.At(2026, 12, 28, 14), found.Event.StartUtc);
        Assert.AreEqual(TaskPlanner.Core.Graph.GraphRequests.EventReRead("ev1"), graph.Requests[0].Uri.AbsoluteUri);
        Assert.AreEqual(HttpMethod.Get, graph.Requests[0].Method);
        Assert.AreEqual(TaskPlanner.Core.Safety.ReReadStatus.NotFound, (await reader.ReadEventAsync("ev2", CancellationToken.None)).Status);
        Assert.AreEqual(TaskPlanner.Core.Safety.ReReadStatus.AuthFailed, (await reader.ReadEventAsync("ev3", CancellationToken.None)).Status);
        Assert.AreEqual(TaskPlanner.Core.Safety.ReReadStatus.Failed, (await reader.ReadEventAsync("ev4", CancellationToken.None)).Status);
    }
}
