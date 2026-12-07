using System;

namespace TaskPlanner.Core.Calendar
{
    /// <summary>Graph "showAs" values. Only times and status of other meetings are ever read (control C6).</summary>
    public enum FreeBusyStatus
    {
        Free,
        Tentative,
        Busy,
        OutOfOffice,
        WorkingElsewhere,
        Unknown,
    }

    /// <summary>SPEC section 9, "What blocks time".</summary>
    public static class FreeBusy
    {
        public static FreeBusyStatus Parse(string? showAs)
        {
            switch ((showAs ?? string.Empty).Trim().ToLowerInvariant())
            {
                case "free":
                    return FreeBusyStatus.Free;
                case "tentative":
                    return FreeBusyStatus.Tentative;
                case "busy":
                    return FreeBusyStatus.Busy;
                case "oof":
                    return FreeBusyStatus.OutOfOffice;
                case "workingelsewhere":
                    return FreeBusyStatus.WorkingElsewhere;
                default:
                    return FreeBusyStatus.Unknown;
            }
        }

        /// <summary>Busy, Tentative and Out of Office block time; Free and Working Elsewhere do not; unknown statuses count as busy.</summary>
        public static bool BlocksTime(FreeBusyStatus status) => status != FreeBusyStatus.Free && status != FreeBusyStatus.WorkingElsewhere;

        public static string Label(FreeBusyStatus status)
        {
            switch (status)
            {
                case FreeBusyStatus.Free:
                    return "Free";
                case FreeBusyStatus.Tentative:
                    return "Tentative";
                case FreeBusyStatus.OutOfOffice:
                    return "Out of office";
                case FreeBusyStatus.WorkingElsewhere:
                    return "Working elsewhere";
                default:
                    return "Busy";
            }
        }
    }
}
