using System.Globalization;
using TaskPlanner.Core.Calendar;
using TaskPlanner.Core.Tests.Support;

namespace TaskPlanner.Core.Tests.Calendar;

[TestClass]
public class AgendaBuilderTests
{
    private static readonly CultureInfo EnUs = CultureInfo.GetCultureInfo("en-US");

    // "Now" is Wednesday Nov 18, 2026, 10:00 AM in New York (EST, UTC-5).
    private static readonly DateTime Now = Utc.At(2026, 11, 18, 15);

    private static CalendarEvent Ev(string id, DateTime startUtc, DateTime endUtc, FreeBusyStatus s = FreeBusyStatus.Busy, bool allDay = false, bool cancelled = false, EventKind kind = EventKind.SingleInstance)
        => new(id, startUtc, endUtc, s, allDay, cancelled, kind, null);

    private static IReadOnlyList<AgendaDay> Build(params CalendarEvent[] events) => AgendaBuilder.Build(events, Now, Zones.NewYork, 7, EnUs);

    [TestMethod]
    public void Seven_days_starting_today_with_mockup_style_headings()
    {
        var days = Build();
        Assert.AreEqual(7, days.Count);
        Assert.AreEqual(new DateTime(2026, 11, 18), days[0].Date);
        Assert.IsTrue(days[0].IsToday);
        Assert.AreEqual("Wed 18 · today", days[0].Heading);
        Assert.AreEqual("Thu 19", days[1].Heading);
        Assert.AreEqual(new DateTime(2026, 11, 24), days[6].Date);
        Assert.IsFalse(days[6].IsToday);
    }

    [TestMethod]
    public void Events_land_on_their_local_day_sorted_by_start_with_status_only()
    {
        var days = Build(
            Ev("e1", Utc.At(2026, 11, 18, 19), Utc.At(2026, 11, 18, 20)),
            Ev("e2", Utc.At(2026, 11, 19, 16, 30), Utc.At(2026, 11, 19, 17, 30), FreeBusyStatus.Tentative),
            Ev("e5", Utc.At(2026, 11, 18, 14), Utc.At(2026, 11, 18, 14, 30), cancelled: true),
            Ev("e7", Utc.At(2026, 11, 19, 13), Utc.At(2026, 11, 19, 13, 30), FreeBusyStatus.Free));

        var wed = days[0].Items;
        Assert.AreEqual(2, wed.Count);
        Assert.AreEqual("e5", wed[0].EventId);
        Assert.AreEqual("Canceled", wed[0].StatusText);
        Assert.IsFalse(wed[0].BlocksTime);
        Assert.AreEqual("9:00 – 9:30 AM", wed[0].TimeText);
        Assert.AreEqual("e1", wed[1].EventId);
        Assert.AreEqual("Busy", wed[1].StatusText);
        Assert.IsTrue(wed[1].BlocksTime);
        Assert.AreEqual("2:00 – 3:00 PM", wed[1].TimeText);
        Assert.AreEqual(new DateTime(2026, 11, 18, 14, 0, 0), wed[1].StartLocal);

        var thu = days[1].Items;
        Assert.AreEqual("e7", thu[0].EventId);
        Assert.AreEqual("Free", thu[0].StatusText);
        Assert.IsFalse(thu[0].BlocksTime);
        Assert.AreEqual("e2", thu[1].EventId);
        Assert.AreEqual("Tentative", thu[1].StatusText);
        Assert.AreEqual("11:30 AM – 12:30 PM", thu[1].TimeText);
    }

    [TestMethod]
    public void All_day_events_come_first_and_span_each_of_their_days()
    {
        var days = Build(
            Ev("busy-fri", Utc.At(2026, 11, 20, 14), Utc.At(2026, 11, 20, 15)),
            Ev("oof-fri", Utc.At(2026, 11, 20), Utc.At(2026, 11, 21), FreeBusyStatus.OutOfOffice, allDay: true),
            Ev("weekend", Utc.At(2026, 11, 21, 5), Utc.At(2026, 11, 23, 5), FreeBusyStatus.OutOfOffice, allDay: true));

        var fri = days[2].Items;
        Assert.AreEqual("oof-fri", fri[0].EventId);
        Assert.AreEqual("All day", fri[0].TimeText);
        Assert.AreEqual("Out of office", fri[0].StatusText);
        Assert.IsTrue(fri[0].IsAllDay);
        Assert.AreEqual("busy-fri", fri[1].EventId);

        Assert.AreEqual("weekend", days[3].Items.Single().EventId);
        Assert.AreEqual("weekend", days[4].Items.Single().EventId);
        Assert.AreEqual(0, days[5].Items.Count);
    }

    [TestMethod]
    public void Timed_event_over_midnight_appears_on_both_days_with_continuation_text()
    {
        // Mon Nov 23 4:00 PM to Tue Nov 24 10:00 AM local.
        var days = Build(Ev("overnight", Utc.At(2026, 11, 23, 21), Utc.At(2026, 11, 24, 15)));
        var mon = days[5].Items.Single();
        var tue = days[6].Items.Single();
        Assert.IsTrue(mon.ContinuesToNextDay);
        Assert.AreEqual("From 4:00 PM", mon.TimeText);
        Assert.IsTrue(tue.ContinuesFromPreviousDay);
        Assert.AreEqual("Until 10:00 AM", tue.TimeText);
    }

    [TestMethod]
    public void Series_masters_and_events_outside_the_window_are_left_out()
    {
        var days = Build(
            Ev("master", Utc.At(2026, 11, 18, 19), Utc.At(2026, 11, 18, 20), kind: EventKind.SeriesMaster),
            Ev("later", Utc.At(2026, 11, 26, 15), Utc.At(2026, 11, 26, 16)),
            Ev("earlier", Utc.At(2026, 11, 17, 15), Utc.At(2026, 11, 17, 16)));
        Assert.AreEqual(0, days.Sum(d => d.Items.Count));
    }

    [TestMethod]
    public void Time_ranges_follow_the_culture()
    {
        Assert.AreEqual("9:00 – 10:00 AM", AgendaBuilder.FormatTimeRange(new DateTime(2026, 1, 1, 9, 0, 0), new DateTime(2026, 1, 1, 10, 0, 0), EnUs));
        Assert.AreEqual("11:30 AM – 12:30 PM", AgendaBuilder.FormatTimeRange(new DateTime(2026, 1, 1, 11, 30, 0), new DateTime(2026, 1, 1, 12, 30, 0), EnUs));
        Assert.AreEqual("9:00 AM", AgendaBuilder.FormatTimeRange(new DateTime(2026, 1, 1, 9, 0, 0), new DateTime(2026, 1, 1, 9, 0, 0), EnUs));
        Assert.AreEqual("09:00 – 10:00", AgendaBuilder.FormatTimeRange(new DateTime(2026, 1, 1, 9, 0, 0), new DateTime(2026, 1, 1, 10, 0, 0), CultureInfo.GetCultureInfo("de-DE")));
    }
}
