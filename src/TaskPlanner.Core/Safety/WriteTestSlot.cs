using System;
using System.Collections.Generic;
using System.Linq;
using TaskPlanner.Core.Calendar;
using TaskPlanner.Core.Planning;

namespace TaskPlanner.Core.Safety
{
    /// <summary>Where the write test's event goes (SPEC section 8): the next free 15 minutes inside work hours, at least 30 minutes ahead.</summary>
    public static class WriteTestSlot
    {
        public const int MinutesAhead = 30;

        /// <summary>Start of the first free slot within the next 7 days, or null. Any event in the calendar, free or busy, is avoided.</summary>
        public static DateTime? Find(DateTime nowUtc, TimeZoneInfo zone, PlanningRules rules, IReadOnlyList<CalendarEvent> events)
        {
            if (zone == null || rules == null)
            {
                throw new ArgumentNullException(zone == null ? nameof(zone) : nameof(rules));
            }

            var nowLocal = TimeZoneInfo.ConvertTimeFromUtc(nowUtc, zone);
            var earliest = RoundUp5(nowLocal.AddMinutes(MinutesAhead));
            var length = TimeSpan.FromMinutes(WriteTest.Minutes);
            var list = (events ?? Array.Empty<CalendarEvent>()).Where(e => !e.IsCancelled && e.Kind != EventKind.SeriesMaster).ToList();
            var workDays = rules.WorkDays ?? new List<DayOfWeek>();

            for (var i = 0; i <= 7; i++)
            {
                var date = nowLocal.Date.AddDays(i);
                if (!workDays.Contains(date.DayOfWeek) || list.Any(e => e.IsAllDay && Covers(e, date, zone)))
                {
                    continue;
                }

                var dayStart = date.AddMinutes(rules.DayStartMinutes);
                var dayEnd = date.AddMinutes(rules.DayEndMinutes);
                var candidate = earliest > dayStart ? earliest : dayStart;
                while (candidate + length <= dayEnd)
                {
                    var startUtc = ToUtc(candidate, zone);
                    var endUtc = startUtc + length;
                    var clash = list.Where(e => !e.IsAllDay && e.StartUtc < endUtc && startUtc < e.EndUtc).ToList();
                    if (clash.Count == 0)
                    {
                        return startUtc;
                    }

                    var next = TimeZoneInfo.ConvertTimeFromUtc(clash.Max(e => e.EndUtc), zone);
                    candidate = next > candidate ? next : candidate.AddMinutes(5);
                }
            }

            return null;
        }

        private static bool Covers(CalendarEvent e, DateTime date, TimeZoneInfo zone)
        {
            var first = AllDayDates.ToLocalDate(e.StartUtc, zone);
            var last = AllDayDates.ToLocalDate(e.EndUtc, zone);
            return first <= date && (date < last || (last <= first && first == date));
        }

        private static DateTime RoundUp5(DateTime local)
        {
            var minutes = local.Minute % 5 == 0 && local.Second == 0 && local.Millisecond == 0 ? local.Minute : (local.Minute / 5 + 1) * 5;
            return new DateTime(local.Year, local.Month, local.Day, local.Hour, 0, 0).AddMinutes(minutes);
        }

        private static DateTime ToUtc(DateTime local, TimeZoneInfo zone)
        {
            var unspecified = DateTime.SpecifyKind(local, DateTimeKind.Unspecified);
            while (zone.IsInvalidTime(unspecified))
            {
                unspecified = unspecified.AddMinutes(5);
            }

            return TimeZoneInfo.ConvertTimeToUtc(unspecified, zone);
        }
    }
}
