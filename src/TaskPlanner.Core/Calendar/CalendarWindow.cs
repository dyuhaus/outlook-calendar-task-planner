using System;

namespace TaskPlanner.Core.Calendar
{
    /// <summary>A half-open UTC interval [Start, End).</summary>
    public readonly struct UtcRange
    {
        public UtcRange(DateTime start, DateTime end)
        {
            Start = start;
            End = end;
        }

        public DateTime Start { get; }
        public DateTime End { get; }
    }

    /// <summary>Bounded read windows (SPEC section 7: the app never asks for an open-ended range).</summary>
    public static class CalendarWindow
    {
        /// <summary>From local midnight of today (in <paramref name="zone"/>) to local midnight <paramref name="days"/> days later, as UTC.</summary>
        public static UtcRange NextDays(DateTime nowUtc, TimeZoneInfo zone, int days)
        {
            if (days < 1)
            {
                throw new ArgumentOutOfRangeException(nameof(days), "At least one day.");
            }

            var today = LocalToday(nowUtc, zone);
            return new UtcRange(LocalMidnightToUtc(today, zone), LocalMidnightToUtc(today.AddDays(days), zone));
        }

        /// <summary>The calendar date of <paramref name="nowUtc"/> in <paramref name="zone"/>.</summary>
        public static DateTime LocalToday(DateTime nowUtc, TimeZoneInfo zone)
        {
            if (nowUtc.Kind != DateTimeKind.Utc)
            {
                throw new ArgumentException("Time must be UTC.", nameof(nowUtc));
            }

            if (zone == null)
            {
                throw new ArgumentNullException(nameof(zone));
            }

            return TimeZoneInfo.ConvertTimeFromUtc(nowUtc, zone).Date;
        }

        /// <summary>Local midnight of <paramref name="localDate"/> as UTC. If midnight does not exist (DST jump), the first valid instant after it.</summary>
        public static DateTime LocalMidnightToUtc(DateTime localDate, TimeZoneInfo zone)
        {
            if (zone == null)
            {
                throw new ArgumentNullException(nameof(zone));
            }

            var local = DateTime.SpecifyKind(localDate.Date, DateTimeKind.Unspecified);
            if (zone.IsInvalidTime(local))
            {
                // Walk forward minute by minute (at most a few hours) to the first instant that exists.
                var probe = local;
                for (var i = 0; i < 24 * 60 && zone.IsInvalidTime(probe); i++)
                {
                    probe = probe.AddMinutes(1);
                }

                local = probe;
            }

            return TimeZoneInfo.ConvertTimeToUtc(local, zone);
        }
    }
}
