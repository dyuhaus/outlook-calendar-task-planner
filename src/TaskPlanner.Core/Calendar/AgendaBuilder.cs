using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace TaskPlanner.Core.Calendar
{
    /// <summary>One event as shown in the read-only view. Meetings show only their status, never a title.</summary>
    public sealed class AgendaItem
    {
        public string EventId { get; set; } = "";
        public DateTime StartLocal { get; set; }
        public DateTime EndLocal { get; set; }
        public FreeBusyStatus Status { get; set; }
        public bool IsAllDay { get; set; }
        public bool IsCancelled { get; set; }
        public bool BlocksTime { get; set; }
        public bool ContinuesFromPreviousDay { get; set; }
        public bool ContinuesToNextDay { get; set; }
        public string StatusText { get; set; } = "";
        public string TimeText { get; set; } = "";
    }

    public sealed class AgendaDay
    {
        public DateTime Date { get; set; }
        public bool IsToday { get; set; }
        public string Heading { get; set; } = "";
        public IReadOnlyList<AgendaItem> Items { get; set; } = Array.Empty<AgendaItem>();
    }

    /// <summary>Groups a complete calendar read into local days for the M0 "next 7 days" view.</summary>
    public static class AgendaBuilder
    {
        private const string Dash = " – ";

        public static IReadOnlyList<AgendaDay> Build(IEnumerable<CalendarEvent> events, DateTime nowUtc, TimeZoneInfo zone, int days, CultureInfo culture)
        {
            if (events == null)
            {
                throw new ArgumentNullException(nameof(events));
            }

            if (days < 1)
            {
                throw new ArgumentOutOfRangeException(nameof(days));
            }

            var today = CalendarWindow.LocalToday(nowUtc, zone);
            var buckets = new List<AgendaItem>[days];
            for (var i = 0; i < days; i++)
            {
                buckets[i] = new List<AgendaItem>();
            }

            foreach (var e in events)
            {
                if (e.Kind == EventKind.SeriesMaster)
                {
                    continue; // calendarView returns occurrences; a series master is not a time slot.
                }

                if (e.IsAllDay)
                {
                    AddAllDay(e, today, zone, buckets);
                }
                else
                {
                    AddTimed(e, today, zone, culture, buckets);
                }
            }

            var result = new List<AgendaDay>(days);
            for (var i = 0; i < days; i++)
            {
                var date = today.AddDays(i);
                result.Add(new AgendaDay
                {
                    Date = date,
                    IsToday = i == 0,
                    Heading = date.ToString("ddd d", culture) + (i == 0 ? " · today" : string.Empty),
                    Items = buckets[i]
                        .OrderByDescending(x => x.IsAllDay)
                        .ThenBy(x => x.StartLocal)
                        .ThenBy(x => x.EndLocal)
                        .ThenBy(x => x.EventId, StringComparer.Ordinal)
                        .ToList(),
                });
            }

            return result;
        }

        public static string FormatTimeRange(DateTime startLocal, DateTime endLocal, CultureInfo culture)
        {
            if (startLocal == endLocal)
            {
                return Time(startLocal, culture, true);
            }

            if (!Uses12Hour(culture))
            {
                return Time(startLocal, culture, false) + Dash + Time(endLocal, culture, false);
            }

            var samePeriod = startLocal.Date == endLocal.Date && (startLocal.Hour < 12) == (endLocal.Hour < 12);
            return Time(startLocal, culture, !samePeriod) + Dash + Time(endLocal, culture, true);
        }

        private static void AddAllDay(CalendarEvent e, DateTime today, TimeZoneInfo zone, List<AgendaItem>[] buckets)
        {
            var first = AllDayDates.ToLocalDate(e.StartUtc, zone);
            var endExclusive = AllDayDates.ToLocalDate(e.EndUtc, zone);
            if (endExclusive <= first)
            {
                endExclusive = first.AddDays(1);
            }

            for (var d = first; d < endExclusive; d = d.AddDays(1))
            {
                var index = (d - today).Days;
                if (index < 0 || index >= buckets.Length)
                {
                    continue;
                }

                buckets[index].Add(Item(e, d, d.AddDays(1), "All day", false, false, true));
            }
        }

        private static void AddTimed(CalendarEvent e, DateTime today, TimeZoneInfo zone, CultureInfo culture, List<AgendaItem>[] buckets)
        {
            var start = TimeZoneInfo.ConvertTimeFromUtc(e.StartUtc, zone);
            var end = TimeZoneInfo.ConvertTimeFromUtc(e.EndUtc, zone);
            var firstDay = start.Date;
            var lastDay = end > start && end.TimeOfDay == TimeSpan.Zero ? end.Date.AddDays(-1) : end.Date;
            if (lastDay < firstDay)
            {
                lastDay = firstDay;
            }

            for (var d = firstDay; d <= lastDay; d = d.AddDays(1))
            {
                var index = (d - today).Days;
                if (index < 0 || index >= buckets.Length)
                {
                    continue;
                }

                var fromPrevious = d > firstDay;
                var toNext = d < lastDay;
                string text;
                if (fromPrevious && toNext)
                {
                    text = "All day (continues)";
                }
                else if (fromPrevious)
                {
                    text = "Until " + Time(end, culture, true);
                }
                else if (toNext)
                {
                    text = "From " + Time(start, culture, true);
                }
                else
                {
                    text = FormatTimeRange(start, end, culture);
                }

                buckets[index].Add(Item(e, fromPrevious ? d : start, toNext ? d.AddDays(1) : end, text, fromPrevious, toNext, false));
            }
        }

        private static AgendaItem Item(CalendarEvent e, DateTime startLocal, DateTime endLocal, string timeText, bool fromPrevious, bool toNext, bool allDay)
        {
            return new AgendaItem
            {
                EventId = e.Id,
                StartLocal = startLocal,
                EndLocal = endLocal,
                Status = e.ShowAs,
                IsAllDay = allDay,
                IsCancelled = e.IsCancelled,
                BlocksTime = !e.IsCancelled && FreeBusy.BlocksTime(e.ShowAs),
                ContinuesFromPreviousDay = fromPrevious,
                ContinuesToNextDay = toNext,
                StatusText = e.IsCancelled ? "Canceled" : FreeBusy.Label(e.ShowAs),
                TimeText = timeText,
            };
        }

        private static bool Uses12Hour(CultureInfo culture) =>
            culture.DateTimeFormat.ShortTimePattern.IndexOf('t') >= 0 && !string.IsNullOrEmpty(culture.DateTimeFormat.AMDesignator);

        private static string Time(DateTime t, CultureInfo culture, bool withPeriod)
        {
            if (!Uses12Hour(culture))
            {
                return t.ToString("HH:mm", culture);
            }

            return t.ToString(withPeriod ? "h:mm tt" : "h:mm", culture);
        }
    }
}
