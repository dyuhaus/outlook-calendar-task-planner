using System;
using System.Collections.Generic;
using System.Linq;

namespace TaskPlanner.Core.Planning
{
    public enum RecurrenceKind
    {
        /// <summary>Every work day (Settings › Work days).</summary>
        Daily,

        /// <summary>Every week on the chosen days.</summary>
        Weekly,

        /// <summary>Every month on one date; in a shorter month, on its last day.</summary>
        MonthlyByDate,

        /// <summary>Every month on a pattern such as the first Monday or the last Friday.</summary>
        MonthlyByPattern,

        /// <summary>Every month on its last day.</summary>
        MonthlyLastDay,
    }

    /// <summary>
    /// A repeating task's rule (SPEC section 9, Recurrence). Dates are local dates in the planning time zone;
    /// no clock and no time zone conversion here, so daylight-saving changes cannot move an occurrence to another day.
    /// </summary>
    public sealed class RecurrenceRule
    {
        public RecurrenceKind Kind { get; set; }

        /// <summary>Weekly: the chosen days.</summary>
        public List<DayOfWeek> Days { get; set; } = new List<DayOfWeek>();

        /// <summary>MonthlyByDate: 1 to 31.</summary>
        public int DayOfMonth { get; set; } = 1;

        /// <summary>MonthlyByPattern: 1 to 4 for first to fourth, 5 for last.</summary>
        public int WeekOfMonth { get; set; } = 1;

        /// <summary>MonthlyByPattern: the weekday.</summary>
        public DayOfWeek PatternDay { get; set; } = DayOfWeek.Monday;

        /// <summary>First date the series may fall on.</summary>
        public DateTime StartDate { get; set; }

        /// <summary>Optional last date (inclusive).</summary>
        public DateTime? EndDate { get; set; }

        /// <summary>Optional preferred start, minutes after local midnight. If a meeting takes it, the next free slot that same day.</summary>
        public int? PreferredStartMinutes { get; set; }

        public RecurrenceRule Clone()
        {
            var r = (RecurrenceRule)MemberwiseClone();
            r.Days = new List<DayOfWeek>(Days);
            return r;
        }
    }

    public static class Recurrence
    {
        public const int LastWeek = 5;

        /// <summary>Why a rule cannot be saved, or null when it can.</summary>
        public static string? Validate(RecurrenceRule rule, IReadOnlyCollection<DayOfWeek> workDays)
        {
            if (rule == null) return "No repeat rule.";
            if (rule.EndDate.HasValue && rule.EndDate.Value.Date < rule.StartDate.Date) return "The series ends before it starts.";
            if (rule.PreferredStartMinutes.HasValue && (rule.PreferredStartMinutes < 0 || rule.PreferredStartMinutes >= 24 * 60)) return "Preferred time is not a time of day.";
            switch (rule.Kind)
            {
                case RecurrenceKind.Daily:
                    if (workDays == null || workDays.Count == 0) return "No work days are set.";
                    return null;
                case RecurrenceKind.Weekly:
                    if (rule.Days == null || rule.Days.Count == 0) return "Choose at least one day.";
                    return null;
                case RecurrenceKind.MonthlyByDate:
                    if (rule.DayOfMonth < 1 || rule.DayOfMonth > 31) return "Day of the month must be 1 to 31.";
                    return null;
                case RecurrenceKind.MonthlyByPattern:
                    if (rule.WeekOfMonth < 1 || rule.WeekOfMonth > LastWeek) return "Choose first, second, third, fourth or last.";
                    return null;
                case RecurrenceKind.MonthlyLastDay:
                    return null;
                default:
                    return "Unknown repeat rule.";
            }
        }

        /// <summary>Does the series fall on this local date?</summary>
        public static bool FallsOn(RecurrenceRule rule, DateTime date, IReadOnlyCollection<DayOfWeek> workDays)
        {
            date = date.Date;
            if (date < rule.StartDate.Date) return false;
            if (rule.EndDate.HasValue && date > rule.EndDate.Value.Date) return false;
            int last = DateTime.DaysInMonth(date.Year, date.Month);
            switch (rule.Kind)
            {
                case RecurrenceKind.Daily:
                    return workDays.Contains(date.DayOfWeek);
                case RecurrenceKind.Weekly:
                    return rule.Days.Contains(date.DayOfWeek);
                case RecurrenceKind.MonthlyByDate:
                    return date.Day == Math.Min(rule.DayOfMonth, last);
                case RecurrenceKind.MonthlyLastDay:
                    return date.Day == last;
                case RecurrenceKind.MonthlyByPattern:
                    if (date.DayOfWeek != rule.PatternDay) return false;
                    if (rule.WeekOfMonth == LastWeek) return date.Day + 7 > last;
                    return (date.Day - 1) / 7 + 1 == rule.WeekOfMonth;
                default:
                    return false;
            }
        }

        /// <summary>Occurrence dates from <paramref name="from"/> through <paramref name="to"/>, both inclusive.</summary>
        public static IReadOnlyList<DateTime> Between(RecurrenceRule rule, DateTime from, DateTime to, IReadOnlyCollection<DayOfWeek> workDays)
        {
            var list = new List<DateTime>();
            if (Validate(rule, workDays) != null) return list;
            for (var d = from.Date; d <= to.Date; d = d.AddDays(1))
                if (FallsOn(rule, d, workDays)) list.Add(d);
            return list;
        }

        /// <summary>The next <paramref name="count"/> dates on or after <paramref name="from"/> (the editor's preview). Looks at most 5 years ahead.</summary>
        public static IReadOnlyList<DateTime> Next(RecurrenceRule rule, DateTime from, int count, IReadOnlyCollection<DayOfWeek> workDays)
        {
            var list = new List<DateTime>();
            if (Validate(rule, workDays) != null) return list;
            var stop = from.Date.AddYears(5);
            for (var d = from.Date; d <= stop && list.Count < count; d = d.AddDays(1))
                if (FallsOn(rule, d, workDays)) list.Add(d);
            return list;
        }

        /// <summary>The rule as a plain sentence for the editor.</summary>
        public static string Describe(RecurrenceRule rule)
        {
            string s;
            switch (rule.Kind)
            {
                case RecurrenceKind.Daily: s = "Every work day"; break;
                case RecurrenceKind.Weekly: s = "Every week on " + JoinDays(rule.Days); break;
                case RecurrenceKind.MonthlyByDate:
                    s = "Every month on the " + Ordinal(rule.DayOfMonth) + (rule.DayOfMonth > 28 ? " (or the last day of a shorter month)" : "");
                    break;
                case RecurrenceKind.MonthlyByPattern:
                    s = "Every month on the " + WeekWord(rule.WeekOfMonth) + " " + rule.PatternDay;
                    break;
                case RecurrenceKind.MonthlyLastDay: s = "Every month on the last day"; break;
                default: s = "Repeats"; break;
            }
            if (rule.PreferredStartMinutes.HasValue) s += ", at " + Clock(rule.PreferredStartMinutes.Value) + " if free";
            if (rule.EndDate.HasValue) s += ", until " + rule.EndDate.Value.ToString("ddd d MMM yyyy", System.Globalization.CultureInfo.InvariantCulture);
            return s;
        }

        private static string JoinDays(IEnumerable<DayOfWeek> days)
        {
            var order = new[] { DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday, DayOfWeek.Saturday, DayOfWeek.Sunday };
            var names = order.Where(days.Contains).Select(d => d.ToString()).ToList();
            if (names.Count <= 1) return names.FirstOrDefault() ?? "";
            return string.Join(", ", names.Take(names.Count - 1)) + " and " + names[names.Count - 1];
        }

        private static string WeekWord(int w) => w switch { 1 => "first", 2 => "second", 3 => "third", 4 => "fourth", _ => "last" };

        private static string Ordinal(int n)
        {
            if (n % 100 >= 11 && n % 100 <= 13) return n + "th";
            return n + (n % 10 == 1 ? "st" : n % 10 == 2 ? "nd" : n % 10 == 3 ? "rd" : "th");
        }

        private static string Clock(int minutes)
        {
            int h = minutes / 60, m = minutes % 60;
            string ampm = h < 12 ? "a.m." : "p.m.";
            int h12 = h % 12 == 0 ? 12 : h % 12;
            return h12 + ":" + m.ToString("00") + " " + ampm;
        }
    }
}
