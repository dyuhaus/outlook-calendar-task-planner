using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using TaskPlanner.Core.Calendar;
using TaskPlanner.Core.Planning;
using TaskPlanner.Core.Safety;

namespace TaskPlanner.Core.Views
{
    public sealed class WeekExportRow
    {
        public DateTime StartLocal { get; set; }
        public DateTime EndLocal { get; set; }
        public int Minutes { get; set; }
        public string Task { get; set; } = "";
        public string Type { get; set; } = "";
        public string TaskStatus { get; set; } = "";
        public string Event { get; set; } = "";

        /// <summary>False for an event deleted in Outlook, and for meetings: listed, but not counted in the task totals.</summary>
        public bool Counts { get; set; }

        /// <summary>Another meeting or appointment (not the app's).</summary>
        public bool IsMeeting { get; set; }

        /// <summary>A meeting whose time counts as busy (Busy, Tentative, Out of office; not all-day or cancelled).</summary>
        public bool CountsAsBusy { get; set; }
    }

    public sealed class WeekExportTotal
    {
        public string Task { get; set; } = "";
        public string Type { get; set; } = "";
        public int Minutes { get; set; }
    }

    public sealed class WeekExportModel
    {
        public DateTime WeekStart { get; set; }
        public List<WeekExportRow> Rows { get; set; } = new List<WeekExportRow>();
        public List<WeekExportTotal> Totals { get; set; } = new List<WeekExportTotal>();
        public int TotalMinutes => Totals.Sum(t => t.Minutes);

        /// <summary>Busy time in other meetings that week.</summary>
        public int MeetingMinutes { get; set; }

        public bool IncludesMeetings { get; set; }
    }

    /// <summary>
    /// The weekly export (v1.1, owner's request of 2026-12-07): every event in one Monday-to-Sunday week. The app's own
    /// events carry their task; other meetings and appointments carry their title, times and status only (owner decision of
    /// 2026-12-07, C6 as revised in SPEC 0.22: titles may go into this file, which the owner saves by hand; never into logs,
    /// tasks.json or backups). Nothing else of a meeting is read. The write test's event is left out.
    /// </summary>
    public static class WeekExport
    {
        public const string Deleted = "(deleted task)";
        public const string NoTitle = "(no title)";

        private static string ShowAs(FreeBusyStatus s) => s == FreeBusyStatus.OutOfOffice ? "Out of office" : s == FreeBusyStatus.WorkingElsewhere ? "Working elsewhere" : s.ToString();

        public static WeekExportModel Build(DateTime anyDayLocal, TimeZoneInfo zone, DateTime nowUtc, IEnumerable<TaskItem> tasks,
            IEnumerable<BookedBlock> booked, IEnumerable<PlannedBlock> planned)
            => Build(anyDayLocal, zone, nowUtc, tasks, booked, planned, null, null, null);

        /// <param name="calendar">A complete read of the week, or null for the app's own events only.</param>
        /// <param name="titles">Meeting titles by event ID from that read.</param>
        /// <param name="writeTestEventId">The write test's event, left out.</param>
        public static WeekExportModel Build(DateTime anyDayLocal, TimeZoneInfo zone, DateTime nowUtc, IEnumerable<TaskItem> tasks,
            IEnumerable<BookedBlock> booked, IEnumerable<PlannedBlock> planned, IEnumerable<CalendarEvent>? calendar, IReadOnlyDictionary<string, string>? titles, string? writeTestEventId)
        {
            booked = booked.ToList();
            var weekStart = WeekView.StartOfWeek(anyDayLocal.Date);
            var fromUtc = TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(weekStart, DateTimeKind.Unspecified), zone);
            var toUtc = TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(weekStart.AddDays(7), DateTimeKind.Unspecified), zone);
            var byId = tasks.GroupBy(t => t.Id, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
            var model = new WeekExportModel { WeekStart = weekStart, IncludesMeetings = calendar != null };
            var bookedIds = new HashSet<string>(StringComparer.Ordinal);

            foreach (var b in booked.Where(b => b.TaskId != WriteTest.TaskId && b.StartUtc >= fromUtc && b.StartUtc < toUtc))
            {
                bookedIds.Add(b.BlockId);
                var state = b.Removed ? "Deleted in Outlook" : b.Released ? "Attendees added: no longer managed" : b.Pinned ? "Moved in Outlook" : "In Outlook";
                model.Rows.Add(Row(b.TaskId, b.StartUtc, b.EndUtc, state, !b.Removed, byId, zone));
            }

            foreach (var p in planned.Where(p => p.TaskId != WriteTest.TaskId && !bookedIds.Contains(p.BlockId) && p.StartUtc > nowUtc && p.StartUtc >= fromUtc && p.StartUtc < toUtc))
            {
                model.Rows.Add(Row(p.TaskId, p.StartUtc, p.EndUtc, "Planned only: not in Outlook (Preview or not yet synced)", true, byId, zone));
            }

            var ownIds = new HashSet<string>(booked.Select(b => b.EventId).Where(id => !string.IsNullOrEmpty(id)), StringComparer.Ordinal);
            if (!string.IsNullOrEmpty(writeTestEventId))
            {
                ownIds.Add(writeTestEventId!);
            }

            foreach (var e in (calendar ?? Enumerable.Empty<CalendarEvent>()).Where(e => !ownIds.Contains(e.Id) && e.Kind != EventKind.SeriesMaster && e.EndUtc > fromUtc && e.StartUtc < toUtc))
            {
                var title = titles != null && titles.TryGetValue(e.Id, out var t) && !string.IsNullOrWhiteSpace(t) ? t : NoTitle;
                var start = TimeZoneInfo.ConvertTimeFromUtc(e.StartUtc, zone);
                model.Rows.Add(new WeekExportRow
                {
                    StartLocal = start,
                    EndLocal = TimeZoneInfo.ConvertTimeFromUtc(e.EndUtc, zone),
                    Minutes = e.IsAllDay ? 0 : (int)Math.Round((e.EndUtc - e.StartUtc).TotalMinutes),
                    Task = title,
                    Type = e.IsAllDay ? "All-day event" : "Meeting",
                    TaskStatus = "",
                    Event = (e.IsCancelled ? "Cancelled; " : "") + ShowAs(e.ShowAs),
                    Counts = false,
                    IsMeeting = true,
                    CountsAsBusy = !e.IsAllDay && !e.IsCancelled && FreeBusy.BlocksTime(e.ShowAs),
                });
            }

            model.MeetingMinutes = model.Rows.Where(r => r.CountsAsBusy).Sum(r => r.Minutes);
            model.Rows = model.Rows.OrderBy(r => r.StartLocal).ThenBy(r => r.Task, StringComparer.CurrentCulture).ToList();
            model.Totals = model.Rows.Where(r => r.Counts)
                .GroupBy(r => (r.Task, r.Type))
                .Select(g => new WeekExportTotal { Task = g.Key.Task, Type = g.Key.Type, Minutes = g.Sum(r => r.Minutes) })
                .OrderByDescending(t => t.Minutes).ThenBy(t => t.Task, StringComparer.CurrentCulture).ToList();
            return model;
        }

        /// <summary>CSV for Excel: UTF-8 with a byte order mark, CRLF, quoted fields, and cells that Excel would run as a formula made inert.</summary>
        public static string ToCsv(WeekExportModel m)
        {
            var c = CultureInfo.InvariantCulture;
            var sb = new StringBuilder();
            Line(sb, "Task Planner week of " + m.WeekStart.ToString("yyyy-MM-dd", c) + " to " + m.WeekStart.AddDays(6).ToString("yyyy-MM-dd", c));
            Line(sb, m.IncludesMeetings
                ? "Every event in the week: Task Planner's events with their task, and your other meetings with their title, times and status. Keep this file private."
                : "The app's own calendar events only. Other meetings are not included.");
            sb.Append("\r\n");
            Line(sb, "Date", "Day", "Start", "End", "Minutes", "Task", "Type", "Task status", "Event");
            foreach (var r in m.Rows)
            {
                Line(sb, r.StartLocal.ToString("yyyy-MM-dd", c), r.StartLocal.ToString("ddd", c), r.StartLocal.ToString("HH:mm", c), r.EndLocal.ToString("HH:mm", c),
                    r.Minutes.ToString(c), r.Task, r.Type, r.TaskStatus, r.Event);
            }

            sb.Append("\r\n");
            Line(sb, "Task", "Type", "Minutes", "Hours");
            foreach (var t in m.Totals)
            {
                Line(sb, t.Task, t.Type, t.Minutes.ToString(c), (t.Minutes / 60.0).ToString("0.00", c));
            }

            Line(sb, "Total", "", m.TotalMinutes.ToString(c), (m.TotalMinutes / 60.0).ToString("0.00", c));
            if (m.IncludesMeetings)
            {
                Line(sb, "Meetings (busy time)", "Meeting", m.MeetingMinutes.ToString(c), (m.MeetingMinutes / 60.0).ToString("0.00", c));
            }
            return "﻿" + sb;
        }

        public static string FileName(DateTime weekStart) => "TaskPlanner-week-" + weekStart.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + ".csv";

        private static WeekExportRow Row(string taskId, DateTime startUtc, DateTime endUtc, string state, bool counts, Dictionary<string, TaskItem> byId, TimeZoneInfo zone)
        {
            byId.TryGetValue(taskId, out var t);
            var isLunch = Lunch.IsLunchTaskId(taskId);
            return new WeekExportRow
            {
                StartLocal = TimeZoneInfo.ConvertTimeFromUtc(startUtc, zone),
                EndLocal = TimeZoneInfo.ConvertTimeFromUtc(endUtc, zone),
                Minutes = (int)Math.Round((endUtc - startUtc).TotalMinutes),
                Task = isLunch ? Lunch.Subject : t?.Title ?? Deleted,
                Type = isLunch ? "Lunch" : t?.SeriesId != null ? "Repeating" : "Task",
                TaskStatus = t == null ? "Deleted" : t.Done ? "Done" : "Open",
                Event = state,
                Counts = counts,
            };
        }

        private static void Line(StringBuilder sb, params string[] cells)
        {
            sb.Append(string.Join(",", cells.Select(Cell))).Append("\r\n");
        }

        private static string Cell(string value)
        {
            var v = (value ?? "").Replace("\r\n", " ").Replace('\r', ' ').Replace('\n', ' '); // one event per line
            if (v.Length > 0 && "=+-@\t\r".IndexOf(v[0]) >= 0)
            {
                v = "'" + v;
            }

            return "\"" + v.Replace("\"", "\"\"") + "\"";
        }
    }
}
