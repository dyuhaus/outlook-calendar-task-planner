using System.Net;
using System.Text.Json;
using TaskPlanner.Core.Graph;
using TaskPlanner.Core.Safety;
using TaskPlanner.Core.Tests.Safety;
using TaskPlanner.Core.Tests.Support;
using TaskPlanner.Infrastructure.Graph;

namespace TaskPlanner.Core.Tests.Graph;

/// <summary>SPEC section 7, calls 3 to 6, and the writer's permit guard (SPEC 0.11).</summary>
[TestClass]
public class GraphWriterTests
{
    private const string Title = "Made-up task title 4417";

    private static GraphWriter Writer(FakeGraph graph, MemoryLog log) =>
        new(graph, _ => Task.FromResult(Fake.AccessToken), id => id == "t" ? Title : null, log, new RecordingDelay());

    private static JsonElement Body(RecordedRequest r) => JsonDocument.Parse(r.Body!).RootElement;

    [TestMethod]
    public async Task A_create_sends_the_fixed_template_and_nothing_else()
    {
        var graph = FakeGraph.Sequence(() => GraphJson.Status(HttpStatusCode.Created, "{\"id\":\"ev-new\"}"));
        var log = new MemoryLog();
        using var writer = Writer(graph, log);

        var result = await writer.CreateAsync(PermitTests.PermitFor(PermitTests.Create("b1", 21)), "v1|b1", CancellationToken.None);

        Assert.AreEqual(WriteStatus.Ok, result.Status);
        Assert.AreEqual("ev-new", result.EventId);
        var r = graph.Requests.Single();
        Assert.AreEqual(HttpMethod.Post, r.Method);
        Assert.AreEqual("/v1.0/me/calendar/events", r.Uri.AbsolutePath);
        Assert.AreEqual("", r.Uri.Query);
        CollectionAssert.Contains(r.Prefer.ToList(), "IdType=\"ImmutableId\"");
        var b = Body(r);
        CollectionAssert.AreEquivalent(
            new[] { "subject", "body", "start", "end", "showAs", "sensitivity", "categories", "isReminderOn", "transactionId", "singleValueExtendedProperties" },
            b.EnumerateObject().Select(p => p.Name).ToArray(), "no attendees, location or online meeting field (C2)");
        Assert.AreEqual(Title, b.GetProperty("subject").GetString());
        Assert.AreEqual("busy", b.GetProperty("showAs").GetString());
        Assert.AreEqual("private", b.GetProperty("sensitivity").GetString());
        Assert.AreEqual("Task Planner", b.GetProperty("categories")[0].GetString());
        Assert.IsFalse(b.GetProperty("isReminderOn").GetBoolean());
        Assert.AreEqual("b1", b.GetProperty("transactionId").GetString());
        Assert.AreEqual(GraphWriter.BodyText, b.GetProperty("body").GetProperty("content").GetString());
        Assert.AreEqual("2026-11-18T21:00:00.0000000", b.GetProperty("start").GetProperty("dateTime").GetString());
        Assert.AreEqual("UTC", b.GetProperty("start").GetProperty("timeZone").GetString());
        var tag = b.GetProperty("singleValueExtendedProperties")[0];
        Assert.AreEqual(OwnershipTag.PropertyId, tag.GetProperty("id").GetString());
        Assert.AreEqual("v1|b1", tag.GetProperty("value").GetString());
        Assert.IsFalse(string.Join("\n", log.Lines).Contains(Title), "the task title is never logged");
        Assert.IsTrue(log.Lines.Any(l => l.Contains("graph.call") && l.Contains("method=POST")), string.Join("\n", log.Lines));
    }

    [TestMethod]
    public async Task The_write_test_event_is_free_private_and_clearly_named()
    {
        var graph = FakeGraph.Sequence(() => GraphJson.Status(HttpStatusCode.Created, "{\"id\":\"ev-test\"}"));
        using var writer = Writer(graph, new MemoryLog());
        var block = WriteTest.BlockIdPrefix + "1";
        await writer.CreateAsync(PermitTests.PermitFor(PermitTests.Create(block, 21, WriteTest.TaskId)), "v1|" + block, CancellationToken.None);
        var b = Body(graph.Requests.Single());
        Assert.AreEqual(WriteTest.Subject, b.GetProperty("subject").GetString());
        Assert.AreEqual("free", b.GetProperty("showAs").GetString());
        Assert.AreEqual("private", b.GetProperty("sensitivity").GetString());
    }

    [TestMethod]
    public async Task A_lunch_is_out_of_office_private_and_named_lunch()
    {
        var graph = FakeGraph.Sequence(() => GraphJson.Status(HttpStatusCode.Created, "{\"id\":\"ev-lunch\"}"));
        using var writer = Writer(graph, new MemoryLog());
        await writer.CreateAsync(PermitTests.PermitFor(PermitTests.Create("bl", 21, TaskPlanner.Core.Planning.Lunch.TaskIdPrefix + "x")), "v1|bl", CancellationToken.None);
        var b = Body(graph.Requests.Single());
        Assert.AreEqual("Lunch", b.GetProperty("subject").GetString());
        Assert.AreEqual("oof", b.GetProperty("showAs").GetString());
        Assert.AreEqual("private", b.GetProperty("sensitivity").GetString());
        Assert.IsFalse(b.TryGetProperty("attendees", out _));
    }

    [TestMethod]
    public async Task A_move_patches_only_the_times_of_its_own_event()
    {
        var graph = FakeGraph.Sequence(() => GraphJson.Ok("{\"id\":\"ev1\"}"));
        using var writer = Writer(graph, new MemoryLog());
        var result = await writer.MoveAsync(PermitTests.PermitFor(PermitTests.Move("b1", "ev1", 22)), CancellationToken.None);
        Assert.AreEqual(WriteStatus.Ok, result.Status);
        var r = graph.Requests.Single();
        Assert.AreEqual(HttpMethod.Patch, r.Method);
        Assert.AreEqual("/v1.0/me/calendar/events/ev1", r.Uri.AbsolutePath);
        CollectionAssert.AreEquivalent(new[] { "start", "end" }, Body(r).EnumerateObject().Select(p => p.Name).ToArray());
    }

    [TestMethod]
    public async Task A_rename_patches_only_the_subject_and_never_logs_it()
    {
        var graph = FakeGraph.Sequence(() => GraphJson.Ok("{\"id\":\"ev1\"}"));
        var log = new MemoryLog();
        using var writer = Writer(graph, log);
        var intent = new WriteIntent { Kind = WriteKind.Rename, BlockId = "b1", TaskId = "t", EventId = "ev1", StartUtc = Utc.At(2026, 11, 18, 23), EndUtc = Utc.At(2026, 11, 19, 0) }; // the permit helper books the event at 23:00
        var result = await writer.RenameAsync(PermitTests.PermitFor(intent), CancellationToken.None);
        Assert.AreEqual(WriteStatus.Ok, result.Status);
        var r = graph.Requests.Single();
        Assert.AreEqual(HttpMethod.Patch, r.Method);
        Assert.AreEqual("/v1.0/me/calendar/events/ev1", r.Uri.AbsolutePath);
        CollectionAssert.AreEquivalent(new[] { "subject" }, Body(r).EnumerateObject().Select(p => p.Name).ToArray());
        Assert.AreEqual(Title, Body(r).GetProperty("subject").GetString());
        Assert.IsFalse(string.Join("\n", log.Lines).Contains(Title));
    }

    [TestMethod]
    public async Task A_delete_removes_its_own_event_and_an_event_already_gone_is_not_found()
    {
        var graph = FakeGraph.Sequence(() => GraphJson.Status(HttpStatusCode.NoContent, ""), () => GraphJson.Status(HttpStatusCode.NotFound, "{\"error\":{\"code\":\"ErrorItemNotFound\"}}"));
        using var writer = Writer(graph, new MemoryLog());
        Assert.AreEqual(WriteStatus.Ok, (await writer.DeleteAsync(PermitTests.PermitFor(PermitTests.Delete("b1", "ev1", 21)), CancellationToken.None)).Status);
        Assert.AreEqual(WriteStatus.NotFound, (await writer.DeleteAsync(PermitTests.PermitFor(PermitTests.Delete("b2", "ev2", 21)), CancellationToken.None)).Status);
        Assert.AreEqual(HttpMethod.Delete, graph.Requests[0].Method);
        Assert.AreEqual("/v1.0/me/calendar/events/ev1", graph.Requests[0].Uri.AbsolutePath);
    }

    [TestMethod]
    [DataRow(HttpStatusCode.Unauthorized)]
    [DataRow(HttpStatusCode.Forbidden)]
    public async Task C11_a_401_or_403_on_a_write_is_reported_as_an_auth_failure(HttpStatusCode code)
    {
        var graph = FakeGraph.Sequence(() => GraphJson.Status(code, "{\"error\":{\"code\":\"ErrorAccessDenied\"}}"));
        using var writer = Writer(graph, new MemoryLog());
        Assert.AreEqual(WriteStatus.AuthFailed, (await writer.CreateAsync(PermitTests.PermitFor(PermitTests.Create("b1", 21)), "v1|b1", CancellationToken.None)).Status);
        Assert.AreEqual(1, graph.Requests.Count, "never retried");
    }

    [TestMethod]
    public async Task C5_a_throttled_create_is_retried_with_the_same_transaction_id()
    {
        var graph = FakeGraph.Sequence(() => GraphJson.Status((HttpStatusCode)429, "{}"), () => GraphJson.Status(HttpStatusCode.Created, "{\"id\":\"ev-new\"}"));
        using var writer = Writer(graph, new MemoryLog());
        var result = await writer.CreateAsync(PermitTests.PermitFor(PermitTests.Create("b1", 21)), "v1|b1", CancellationToken.None);
        Assert.AreEqual(WriteStatus.Ok, result.Status);
        Assert.AreEqual(2, graph.Requests.Count);
        Assert.AreEqual("b1", Body(graph.Requests[0]).GetProperty("transactionId").GetString());
        Assert.AreEqual("b1", Body(graph.Requests[1]).GetProperty("transactionId").GetString());
    }

    [TestMethod]
    public async Task The_tag_lookup_is_a_get_and_reads_found_none_and_failure()
    {
        var one = "{\"value\":[{\"id\":\"ev1\",\"isCancelled\":false,\"start\":{\"dateTime\":\"2026-11-18T21:00:00.0000000\",\"timeZone\":\"UTC\"},\"end\":{\"dateTime\":\"2026-11-18T22:00:00.0000000\",\"timeZone\":\"UTC\"},"
            + "\"singleValueExtendedProperties\":[{\"id\":\"" + OwnershipTag.PropertyId + "\",\"value\":\"v1|b1\"}]}]}";
        var graph = FakeGraph.Sequence(() => GraphJson.Ok(one), () => GraphJson.Ok("{\"value\":[]}"), () => GraphJson.Status(HttpStatusCode.InternalServerError, "{}"),
            () => GraphJson.Status(HttpStatusCode.Forbidden, "{}"), () => GraphJson.Ok("{\"value\":[],\"@odata.nextLink\":\"https://graph.microsoft.com/v1.0/me/calendar/events?$skip=10\"}"));
        var log = new MemoryLog();
        using var writer = Writer(graph, log);

        var found = await writer.LookUpTagAsync("b1", CancellationToken.None);
        Assert.AreEqual(ReReadStatus.Found, found.Status, string.Join("\n", log.Lines));
        Assert.AreEqual("v1|b1", found.Events.Single().OwnershipTag);
        Assert.AreEqual(HttpMethod.Get, graph.Requests[0].Method);
        Assert.AreEqual(GraphRequests.TagLookup("b1"), graph.Requests[0].Uri.AbsoluteUri);
        Assert.AreEqual(ReReadStatus.NotFound, (await writer.LookUpTagAsync("b2", CancellationToken.None)).Status);
        Assert.AreEqual(ReReadStatus.Failed, (await writer.LookUpTagAsync("b3", CancellationToken.None)).Status);
        Assert.AreEqual(ReReadStatus.AuthFailed, (await writer.LookUpTagAsync("b4", CancellationToken.None)).Status);
        Assert.AreEqual(ReReadStatus.Failed, (await writer.LookUpTagAsync("b5", CancellationToken.None)).Status, "a paged answer concludes nothing");
        Assert.IsTrue(log.Lines.Any(l => l.Contains("graph.tag-lookup")));
    }

    [TestMethod]
    public async Task The_re_read_finds_attendees_and_the_tag_and_a_missing_event_is_null()
    {
        var found = "{\"id\":\"ev1\",\"start\":{\"dateTime\":\"2026-11-18T21:00:00.0000000\",\"timeZone\":\"UTC\"},\"end\":{\"dateTime\":\"2026-11-18T22:00:00.0000000\",\"timeZone\":\"UTC\"},"
            + "\"attendees\":[{\"type\":\"required\"}],\"singleValueExtendedProperties\":[{\"id\":\"" + OwnershipTag.PropertyId + "\",\"value\":\"v1|b1\"}]}";
        var graph = FakeGraph.Sequence(() => GraphJson.Ok(found), () => GraphJson.Status(HttpStatusCode.NotFound, "{}"), () => GraphJson.Status(HttpStatusCode.InternalServerError, "{}"));
        using var writer = Writer(graph, new MemoryLog());

        var live = (await writer.ReReadAsync("ev1", CancellationToken.None)).Event;
        Assert.IsNotNull(live);
        Assert.AreEqual("v1|b1", live!.OwnershipTag);
        Assert.IsTrue(live.HasAttendees);
        Assert.AreEqual(Utc.At(2026, 11, 18, 21), live.StartUtc);
        Assert.AreEqual(HttpMethod.Get, graph.Requests[0].Method);
        Assert.AreEqual(GraphRequests.EventReRead("ev1"), graph.Requests[0].Uri.AbsoluteUri);

        Assert.AreEqual(ReReadOutcome.NotFound, (await writer.ReReadDetailedAsync("ev2", CancellationToken.None)).Outcome);
        Assert.AreEqual(ReReadStatus.Failed, (await writer.ReReadAsync("ev3", CancellationToken.None)).Status, "a failed re-read never permits a write");
    }

    [TestMethod]
    [DataRow("POST", "https://graph.microsoft.com/v1.0/me/calendar/events")]
    [DataRow("PATCH", "https://graph.microsoft.com/v1.0/me/calendar/events/ev1")]
    [DataRow("DELETE", "https://graph.microsoft.com/v1.0/me/calendar/events/ev1")]
    [DataRow("PUT", "https://graph.microsoft.com/v1.0/me/calendar/events/ev1")]
    public async Task A_write_without_a_permit_never_reaches_the_network(string method, string url)
    {
        var graph = new FakeGraph((_, _) => GraphJson.Ok("{}"));
        var log = new MemoryLog();
        using var client = new HttpClient(new WritePermitGuardHandler(graph, log));
        var before = ReadOnlyGuardHandler.BlockedCount;
        await Assert.ThrowsExactlyAsync<WriteBlockedException>(() => client.SendAsync(new HttpRequestMessage(new HttpMethod(method), url)));
        Assert.AreEqual(0, graph.Requests.Count);
        Assert.IsTrue(ReadOnlyGuardHandler.BlockedCount > before, "counted on About");
        Assert.IsTrue(log.Lines.Any(l => l.Contains("safety.refused")), string.Join("\n", log.Lines));
    }

    [TestMethod]
    public async Task A_permit_works_only_for_its_own_write_and_only_until_it_is_finished()
    {
        var graph = new FakeGraph((_, _) => GraphJson.Status(HttpStatusCode.NoContent, ""));
        using var client = new HttpClient(new WritePermitGuardHandler(graph, new MemoryLog()));
        var permit = PermitTests.PermitFor(PermitTests.Delete("b1", "ev1", 21));

        HttpRequestMessage Req(string url)
        {
            var r = new HttpRequestMessage(HttpMethod.Delete, url);
#pragma warning disable CS0618 // HttpRequestMessage.Properties is what .NET Framework 4.8 offers
            r.Properties[WritePermitGuardHandler.PermitProperty] = permit;
#pragma warning restore CS0618
            return r;
        }

        await Assert.ThrowsExactlyAsync<WriteBlockedException>(() => client.SendAsync(Req("https://graph.microsoft.com/v1.0/me/calendar/events/ev2")));
        using (await client.SendAsync(Req("https://graph.microsoft.com/v1.0/me/calendar/events/ev1")))
        {
        }

        permit.Finish();
        await Assert.ThrowsExactlyAsync<WriteBlockedException>(() => client.SendAsync(Req("https://graph.microsoft.com/v1.0/me/calendar/events/ev1")));
        Assert.AreEqual(1, graph.Requests.Count);
    }

    [TestMethod]
    public async Task The_writer_may_read_only_single_events()
    {
        var graph = new FakeGraph((_, _) => GraphJson.Ok("{}"));
        using var client = new HttpClient(new WritePermitGuardHandler(graph, new MemoryLog()));
        await Assert.ThrowsExactlyAsync<WriteBlockedException>(() => client.GetAsync("https://graph.microsoft.com/v1.0/me/calendar/calendarView?startDateTime=a&endDateTime=b"));
        using (await client.GetAsync(GraphRequests.EventReRead("ev1")))
        {
        }

        Assert.AreEqual(1, graph.Requests.Count);
    }

    [TestMethod]
    public async Task The_writer_may_look_for_one_tag_but_never_list_events()
    {
        var graph = new FakeGraph((_, _) => GraphJson.Ok("{\"value\":[]}"));
        using var client = new HttpClient(new WritePermitGuardHandler(graph, new MemoryLog()));
        await Assert.ThrowsExactlyAsync<WriteBlockedException>(() => client.GetAsync(GraphRequests.Events() + "?$select=id,start,end"));
        using (await client.GetAsync(GraphRequests.TagLookup("b1")))
        {
        }

        Assert.AreEqual(1, graph.Requests.Count);
    }
}
