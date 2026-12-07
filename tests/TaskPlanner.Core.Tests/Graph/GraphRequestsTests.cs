using TaskPlanner.Core.Graph;
using TaskPlanner.Core.Tests.Support;

namespace TaskPlanner.Core.Tests.Graph;

/// <summary>Controls C3 (primary calendar only) and C6 (never read other meetings' content).</summary>
[TestClass]
public class GraphRequestsTests
{
    private static Dictionary<string, string> Query(string url)
    {
        var q = new Uri(url).Query.TrimStart('?');
        return q.Split('&', StringSplitOptions.RemoveEmptyEntries)
            .Select(p => p.Split('=', 2))
            .ToDictionary(p => Uri.UnescapeDataString(p[0]), p => Uri.UnescapeDataString(p.Length > 1 ? p[1] : ""));
    }

    [TestMethod]
    public void Primary_calendar_request_selects_id_name_owner()
        => Assert.AreEqual("https://graph.microsoft.com/v1.0/me/calendar?$select=id,name,owner", GraphRequests.PrimaryCalendar());

    [TestMethod]
    public void Calendar_view_selects_exactly_the_eight_allowed_fields_plus_the_tag()
    {
        var url = GraphRequests.CalendarView(Utc.At(2026, 11, 18, 5), Utc.At(2026, 11, 25, 5), true, 100);
        var uri = new Uri(url);
        Assert.AreEqual("https", uri.Scheme);
        Assert.AreEqual("graph.microsoft.com", uri.Host);
        Assert.AreEqual("/v1.0/me/calendar/calendarView", uri.AbsolutePath);

        var q = Query(url);
        Assert.AreEqual("2026-11-18T05:00:00.0000000Z", q["startDateTime"]);
        Assert.AreEqual("2026-11-25T05:00:00.0000000Z", q["endDateTime"]);
        CollectionAssert.AreEqual(new[] { "id", "start", "end", "showAs", "isAllDay", "isCancelled", "type", "subject" }, q["$select"].Split(','));
        Assert.AreEqual("100", q["$top"]);
        Assert.AreEqual("singleValueExtendedProperties($filter=id eq '" + OwnershipTag.PropertyId + "')", q["$expand"]);
    }

    [TestMethod]
    public void Tag_lookup_reads_the_primary_calendar_for_one_tag_with_times_only()
    {
        var url = GraphRequests.TagLookup("abc'1");
        Assert.IsTrue(url.StartsWith("https://graph.microsoft.com/v1.0/me/calendar/events?", StringComparison.Ordinal));
        Assert.IsTrue(GraphRequests.IsAllowedRequestUrl(url, out var reason), reason);
        var q = Query(url);
        Assert.AreEqual("id,start,end,isCancelled", q["$select"]);
        StringAssert.Contains(q["$filter"], "ep/value eq 'v1|abc''1'");
        StringAssert.Contains(q["$filter"], OwnershipTag.PropertyId);
        Assert.AreEqual("/me/calendar/events", GraphRequests.EndpointPattern(url));
        Assert.ThrowsExactly<ArgumentException>(() => GraphRequests.TagLookup(" "));
        Assert.IsTrue(GraphRequests.IsTagLookup(GraphRequests.TagLookup("b1")));
        Assert.IsTrue(GraphRequests.IsTagLookup(url));
        Assert.IsFalse(GraphRequests.IsTagLookup(GraphRequests.Events()));
        Assert.IsFalse(GraphRequests.IsTagLookup(GraphRequests.Events() + "?$select=id,start,end"));
        Assert.IsFalse(GraphRequests.IsTagLookup(GraphRequests.TagLookup("b1").Replace("isCancelled", "subject")));
        Assert.IsFalse(GraphRequests.IsTagLookup(GraphRequests.TagLookup("b1").Replace("/me/calendar/events", "/me/events")));
    }

    [TestMethod]
    public void Calendar_view_without_the_tag_has_no_expand()
        => Assert.IsFalse(Query(GraphRequests.CalendarView(Utc.At(2026, 11, 18, 5), Utc.At(2026, 11, 25, 5), false, 50)).ContainsKey("$expand"));

    [TestMethod]
    public void Calendar_view_never_names_a_forbidden_field()
    {
        foreach (var withTag in new[] { true, false })
        {
            var decoded = Uri.UnescapeDataString(GraphRequests.CalendarView(Utc.At(2026, 11, 18, 5), Utc.At(2026, 11, 25, 5), withTag, 100));
            var tokens = decoded.Split(new[] { '?', '&', '=', ',', '(', ')', ' ', '\'', '$', '/' }, StringSplitOptions.RemoveEmptyEntries);
            foreach (var f in GraphRequests.ForbiddenFields)
            {
                Assert.IsFalse(tokens.Any(t => t.Equals(f, StringComparison.OrdinalIgnoreCase)), f);
            }

            Assert.IsTrue(GraphRequests.IsAllowedRequestUrl(GraphRequests.CalendarView(Utc.At(2026, 11, 18, 5), Utc.At(2026, 11, 25, 5), withTag, 100), out var reason), reason);
        }
    }

    [TestMethod]
    public void Calendar_view_requires_utc_and_a_bounded_range()
    {
        Assert.ThrowsExactly<ArgumentException>(() => GraphRequests.CalendarView(new DateTime(2026, 11, 18), Utc.At(2026, 11, 25), true, 100));
        Assert.ThrowsExactly<ArgumentException>(() => GraphRequests.CalendarView(Utc.At(2026, 11, 25), Utc.At(2026, 11, 18), true, 100));
    }

    [TestMethod]
    [DataRow("https://graph.microsoft.com/v1.0/me/calendar?$select=id,name,owner")]
    [DataRow("https://graph.microsoft.com/v1.0/me/calendar/calendarView?startDateTime=2026-11-18T05:00:00Z&endDateTime=2026-11-25T05:00:00Z&$skip=100")]
    [DataRow("https://graph.microsoft.com/v1.0/me/calendar/events/AAMkAGFakeId=")]
    public void Allowed_urls(string url) => Assert.IsTrue(GraphRequests.IsAllowedRequestUrl(url, out var reason), reason);

    [TestMethod]
    [DataRow(null)]
    [DataRow("")]
    [DataRow("/v1.0/me/calendar")]
    [DataRow("http://graph.microsoft.com/v1.0/me/calendar")]
    [DataRow("https://graph.microsoft.com.evil.example/v1.0/me/calendar")]
    [DataRow("https://evil.example/v1.0/me/calendar")]
    [DataRow("https://graph.microsoft.com:8443/v1.0/me/calendar")]
    [DataRow("https://user@graph.microsoft.com/v1.0/me/calendar")]
    [DataRow("https://graph.microsoft.com/beta/me/calendar")]
    [DataRow("https://graph.microsoft.com/v1.0/me/calendars/AAMkOther/events")]
    [DataRow("https://graph.microsoft.com/v1.0/me/calendarGroups")]
    [DataRow("https://graph.microsoft.com/v1.0/me/events")]
    [DataRow("https://graph.microsoft.com/v1.0/users/someone/calendar")]
    [DataRow("https://graph.microsoft.com/v1.0/me/messages")]
    [DataRow("https://graph.microsoft.com/v1.0/me/calendar/../messages")]
    [DataRow("https://graph.microsoft.com/v1.0/me/calendar/calendarView?$select=id,bodyPreview")]
    [DataRow("https://graph.microsoft.com/v1.0/me/calendar/calendarView?$select=id,subject,uniqueBody")]
    [DataRow("https://graph.microsoft.com/v1.0/me/calendar/calendarView?$select=id,body")]
    [DataRow("https://graph.microsoft.com/v1.0/me/calendar/calendarView?$select=id&$expand=attendees")]
    [DataRow("https://graph.microsoft.com/v1.0/me/calendar/calendarView?$select=id,%6Frganizer")]
    public void Refused_urls(string? url) => Assert.IsFalse(GraphRequests.IsAllowedRequestUrl(url, out _), url);

    [TestMethod]
    public void Subject_is_the_only_content_field_allowed_and_only_for_display()
    {
        // C6 as revised in SPEC 0.8: the subject may be read; body, attendees, location and organizer never.
        Assert.IsFalse(GraphRequests.ForbiddenFields.Contains("subject"));
        foreach (var f in new[] { "body", "bodyPreview", "uniqueBody", "attendees", "location", "locations", "organizer", "onlineMeeting", "onlineMeetingUrl" })
        {
            CollectionAssert.Contains(GraphRequests.ForbiddenFields.ToArray(), f);
        }
    }

    [TestMethod]
    public void Endpoint_patterns_for_logs_hide_ids_and_queries()
    {
        Assert.AreEqual("/me/calendar", GraphRequests.EndpointPattern(GraphRequests.PrimaryCalendar()));
        Assert.AreEqual("/me/calendar/calendarView", GraphRequests.EndpointPattern(GraphRequests.CalendarView(Utc.At(2026, 11, 18, 5), Utc.At(2026, 11, 25, 5), true, 100)));
        Assert.AreEqual("/me/calendar/events/{id}", GraphRequests.EndpointPattern("https://graph.microsoft.com/v1.0/me/calendar/events/AAMkAGFakeId="));
        Assert.AreEqual("(other)", GraphRequests.EndpointPattern("https://evil.example/x?y=z"));
    }
}
