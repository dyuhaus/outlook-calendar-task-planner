using TaskPlanner.Core.Graph;

namespace TaskPlanner.Core.Tests.Graph;

/// <summary>SPEC section 7, calls 3 to 6, and the C6 rule that attendees are asked for only on a single event's re-read.</summary>
[TestClass]
public class GraphWriteUrlTests
{
    [TestMethod]
    public void Write_paths_stay_in_the_primary_calendar_and_escape_the_event_id()
    {
        Assert.AreEqual("https://graph.microsoft.com/v1.0/me/calendar/events", GraphRequests.Events());
        Assert.AreEqual("https://graph.microsoft.com/v1.0/me/calendar/events/AAMk%2Fx%2By%3D", GraphRequests.Event("AAMk/x+y="));
        Assert.IsTrue(GraphRequests.IsAllowedRequestUrl(GraphRequests.Events(), out _));
        Assert.IsTrue(GraphRequests.IsAllowedRequestUrl(GraphRequests.Event("AAMk/x+y="), out var reason), reason);
        Assert.ThrowsExactly<ArgumentException>(() => GraphRequests.Event(" "));
    }

    [TestMethod]
    public void The_re_read_asks_only_times_attendees_and_the_tag()
    {
        var url = GraphRequests.EventReRead("AAMk=");
        Assert.IsTrue(url.StartsWith("https://graph.microsoft.com/v1.0/me/calendar/events/AAMk%3D?", StringComparison.Ordinal), url);
        var query = new Uri(url).Query.TrimStart('?').Split('&').Select(p => p.Split('=', 2)).ToDictionary(p => Uri.UnescapeDataString(p[0]), p => Uri.UnescapeDataString(p[1]));
        CollectionAssert.AreEqual(new[] { "id", "start", "end", "attendees" }, query["$select"].Split(','));
        Assert.IsTrue(query["$expand"].Contains(OwnershipTag.PropertyId), query["$expand"]);
        Assert.IsTrue(GraphRequests.IsAllowedRequestUrl(url, out var reason), reason);
    }

    [TestMethod]
    [DataRow("https://graph.microsoft.com/v1.0/me/calendar/calendarView?startDateTime=a&endDateTime=b&$select=id,attendees")]
    [DataRow("https://graph.microsoft.com/v1.0/me/calendar/events?$select=id,attendees")]
    [DataRow("https://graph.microsoft.com/v1.0/me/calendar/events/x?$select=id,attendees,location")]
    [DataRow("https://graph.microsoft.com/v1.0/me/calendar/events/x?$select=body")]
    [DataRow("https://graph.microsoft.com/v1.0/me/calendar/events/x?$select=organizer")]
    public void Attendees_are_never_asked_for_anywhere_else_and_other_content_never(string url)
    {
        Assert.IsFalse(GraphRequests.IsAllowedRequestUrl(url, out var reason));
        StringAssert.StartsWith(reason, "C6");
    }
}
