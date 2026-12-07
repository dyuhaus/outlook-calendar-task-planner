using TaskPlanner.Core.Calendar;

namespace TaskPlanner.Core.Tests.Calendar;

/// <summary>SPEC section 9, "What blocks time".</summary>
[TestClass]
public class FreeBusyTests
{
    [TestMethod]
    [DataRow("free", FreeBusyStatus.Free)]
    [DataRow("tentative", FreeBusyStatus.Tentative)]
    [DataRow("busy", FreeBusyStatus.Busy)]
    [DataRow("oof", FreeBusyStatus.OutOfOffice)]
    [DataRow("workingElsewhere", FreeBusyStatus.WorkingElsewhere)]
    [DataRow("unknown", FreeBusyStatus.Unknown)]
    [DataRow("BUSY", FreeBusyStatus.Busy)]
    [DataRow("somethingNew", FreeBusyStatus.Unknown)]
    [DataRow("", FreeBusyStatus.Unknown)]
    [DataRow(null, FreeBusyStatus.Unknown)]
    public void Parse_maps_graph_showAs_values(string? showAs, FreeBusyStatus expected)
        => Assert.AreEqual(expected, FreeBusy.Parse(showAs));

    [TestMethod]
    [DataRow(FreeBusyStatus.Busy, true)]
    [DataRow(FreeBusyStatus.Tentative, true)]
    [DataRow(FreeBusyStatus.OutOfOffice, true)]
    [DataRow(FreeBusyStatus.Unknown, true)]
    [DataRow(FreeBusyStatus.Free, false)]
    [DataRow(FreeBusyStatus.WorkingElsewhere, false)]
    public void Busy_tentative_oof_and_unknown_block_time_free_and_working_elsewhere_do_not(FreeBusyStatus status, bool blocks)
        => Assert.AreEqual(blocks, FreeBusy.BlocksTime(status));

    [TestMethod]
    public void Labels_are_status_words_only()
    {
        Assert.AreEqual("Busy", FreeBusy.Label(FreeBusyStatus.Busy));
        Assert.AreEqual("Tentative", FreeBusy.Label(FreeBusyStatus.Tentative));
        Assert.AreEqual("Out of office", FreeBusy.Label(FreeBusyStatus.OutOfOffice));
        Assert.AreEqual("Free", FreeBusy.Label(FreeBusyStatus.Free));
        Assert.AreEqual("Working elsewhere", FreeBusy.Label(FreeBusyStatus.WorkingElsewhere));
        Assert.AreEqual("Busy", FreeBusy.Label(FreeBusyStatus.Unknown));
    }

    [TestMethod]
    [DataRow("singleInstance", EventKind.SingleInstance)]
    [DataRow("occurrence", EventKind.Occurrence)]
    [DataRow("exception", EventKind.Exception)]
    [DataRow("seriesMaster", EventKind.SeriesMaster)]
    [DataRow("other", EventKind.Unknown)]
    [DataRow(null, EventKind.Unknown)]
    public void Event_type_is_parsed(string? type, EventKind expected) => Assert.AreEqual(expected, CalendarEvent.ParseKind(type));

    [TestMethod]
    public void Event_rejects_non_utc_times_and_end_before_start()
    {
        var start = Support.Utc.At(2026, 11, 18, 14);
        Assert.ThrowsExactly<ArgumentException>(() => new CalendarEvent("id", DateTime.SpecifyKind(start, DateTimeKind.Local), start.AddHours(1), FreeBusyStatus.Busy, false, false, EventKind.SingleInstance, null));
        Assert.ThrowsExactly<ArgumentException>(() => new CalendarEvent("id", start, start.AddHours(-1), FreeBusyStatus.Busy, false, false, EventKind.SingleInstance, null));
        Assert.ThrowsExactly<ArgumentException>(() => new CalendarEvent("", start, start.AddHours(1), FreeBusyStatus.Busy, false, false, EventKind.SingleInstance, null));
    }

    [TestMethod]
    public void Event_type_has_no_field_for_meeting_content()
    {
        // Control C6: the type that holds other people's meetings cannot carry their content.
        var names = typeof(CalendarEvent).GetProperties().Select(p => p.Name.ToLowerInvariant()).ToList();
        foreach (var forbidden in new[] { "subject", "body", "bodypreview", "attendees", "location", "organizer" })
        {
            Assert.IsFalse(names.Contains(forbidden), forbidden);
        }
    }
}
