using System;

namespace TaskPlanner.Core.Calendar
{
    /// <summary>
    /// Calendar date of an all-day event boundary. Graph labels all-day events in the Prefer time zone (UTC here) and has
    /// been seen to return either the floating date at 00:00 UTC or local midnight expressed in UTC. Rounding the local
    /// time to the nearest midnight gives the right date in both cases (for any zone within 12 hours of UTC).
    /// </summary>
    public static class AllDayDates
    {
        public static DateTime ToLocalDate(DateTime boundaryUtc, TimeZoneInfo zone)
        {
            if (boundaryUtc.Kind != DateTimeKind.Utc)
            {
                throw new ArgumentException("Time must be UTC.", nameof(boundaryUtc));
            }

            var local = TimeZoneInfo.ConvertTimeFromUtc(boundaryUtc, zone);
            return local.TimeOfDay >= TimeSpan.FromHours(12) ? local.Date.AddDays(1) : local.Date;
        }
    }
}
