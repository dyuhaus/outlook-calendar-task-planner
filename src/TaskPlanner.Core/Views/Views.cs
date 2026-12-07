using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using TaskPlanner.Core.Calendar;
using TaskPlanner.Core.Planning;

namespace TaskPlanner.Core.Views
{
    /// <summary>"4 h 35 m", "45 m", "2 h".</summary>
    public static class DurationText
    {
        public static string Format(int minutes)
        {
            minutes = Math.Max(0, minutes);
            var h = minutes / 60;
            var m = minutes % 60;
            if (h > 0 && m > 0)
            {
                return h + " h " + m + " m";
            }

            return h > 0 ? h + " h" : m + " m";
        }
    }

    internal static class Fmt
    {
        public static bool TwelveHour(CultureInfo c) => c.DateTimeFormat.ShortTimePattern.IndexOf('t') >= 0 && !string.IsNullOrEmpty(c.DateTimeFormat.AMDesignator);

        public static string Time(DateTime local, CultureInfo c) => local.ToString(TwelveHour(c) ? "h:mm tt" : "HH:mm", c);

        public static string Date(DateTime local, CultureInfo c) => local.ToString("ddd, MMM d", c);
    }

    /// <summary>Deadline column text: "Today, end of day", "Fri, Nov 20", "Fri, Nov 20, 3:30 PM", "Overdue · Tue, Nov 17".</summary>
    public static class DeadlineText
    {
        public static string Describe(TaskItem task, DateTime nowUtc, TimeZoneInfo zone, PlanningRules rules, CultureInfo culture)
        {
            var utc = Scheduler.DeadlineUtc(task, zone, rules);
            if (utc == null || task.DeadlineLocal == null)
            {
                return "None";
            }

            var local = task.DeadlineLocal.Value;
            var isToday = local.Date == TimeZoneInfo.ConvertTimeFromUtc(nowUtc, zone).Date;
            var day = isToday ? "Today" : Fmt.Date(local, culture);
            var text = task.DeadlineKind == DeadlineKind.At
                ? day + ", " + Fmt.Time(local, culture)
                : (isToday ? "Today, end of day" : day);
            return utc.Value <= nowUtc && !task.Done ? "Overdue \u00b7 " + text : text;
        }
    }

    /// <summary>Side-by-side lanes for overlapping items in a day column.</summary>
    public sealed class LaneSlot
    {
        public int Lane { get; set; }
        public int Lanes { get; set; }
    }

    public static class TimelineLayout
    {
        /// <summary>One slot per input item, in input order. Overlapping items share a cluster and split its width.</summary>
        public static IReadOnlyList<LaneSlot> Assign(IReadOnlyList<(DateTime Start, DateTime End)> items)
        {
            var slots = items.Select(_ => new LaneSlot()).ToList();
            var order = Enumerable.Range(0, items.Count).OrderBy(i => items[i].Start).ThenBy(i => items[i].End).ToList();
            var cluster = new List<int>();
            var laneEnds = new List<DateTime>();
            var clusterEnd = DateTime.MinValue;

            void Close()
            {
                foreach (var i in cluster)
                {
                    slots[i].Lanes = Math.Max(1, laneEnds.Count);
                }

                cluster.Clear();
                laneEnds.Clear();
            }

            foreach (var i in order)
            {
                if (cluster.Count > 0 && items[i].Start >= clusterEnd)
                {
                    Close();
                }

                var lane = laneEnds.FindIndex(e => e <= items[i].Start);
                if (lane < 0)
                {
                    lane = laneEnds.Count;
                    laneEnds.Add(items[i].End);
                }
                else
                {
                    laneEnds[lane] = items[i].End;
                }

                slots[i].Lane = lane;
                cluster.Add(i);
                clusterEnd = cluster.Count == 1 ? items[i].End : (items[i].End > clusterEnd ? items[i].End : clusterEnd);
            }

            Close();
            return slots;
        }
    }

    public enum TodayRowKind
    {
        Meeting,
        Block,
        Free,
    }

    public sealed class TodayRow
    {
        public TodayRowKind Kind { get; set; }
        public DateTime StartLocal { get; set; }
        public DateTime EndLocal { get; set; }
        public bool IsAllDay { get; set; }
        public string? EventId { get; set; }
        public FreeBusyStatus Status { get; set; }
        public string? TaskId { get; set; }
        public string? BlockId { get; set; }
        public int BlockNumber { get; set; }
        public int BlockCount { get; set; }
        public bool IsPast { get; set; }

        /// <summary>Starts within the protection window: "won't be moved".</summary>
        public bool IsProtected { get; set; }

        public int Minutes { get; set; }
    }

    public sealed class TodaySummary
    {
        public bool IsWorkday { get; set; }
        public int BookedMinutes { get; set; }
        public int KeptFreeMinutes { get; set; }
        public DateTime WorkStartLocal { get; set; }
        public DateTime WorkEndLocal { get; set; }
    }

    /// <summary>The Today screen (mockup "Today"): meetings, task blocks and free time in order.</summary>
    public static class TodayView
    {
        /// <param name="day">The local date shown (M3: Today can step to other days); today when null.</param>
        public static IReadOnlyList<TodayRow> Rows(DateTime nowUtc, TimeZoneInfo zone, PlanningRules rules, IReadOnlyList<CalendarEvent> meetings, IReadOnlyList<PlannedBlock> blocks, DateTime? day = null)
        {
            var nowLocal = TimeZoneInfo.ConvertTimeFromUtc(nowUtc, zone);
            var today = day?.Date ?? nowLocal.Date;
            var tomorrow = today.AddDays(1);
            var rows = new List<TodayRow>();

            foreach (var e in meetings.Where(e => !e.IsCancelled && e.Kind != EventKind.SeriesMaster))
            {
                if (e.IsAllDay)
                {
                    var first = AllDayDates.ToLocalDate(e.StartUtc, zone);
                    var last = AllDayDates.ToLocalDate(e.EndUtc, zone);
                    if (first <= today && (last > today || last <= first && first == today))
                    {
                        rows.Add(new TodayRow { Kind = TodayRowKind.Meeting, IsAllDay = true, StartLocal = today, EndLocal = tomorrow, EventId = e.Id, Status = e.ShowAs, IsPast = false });
                    }

                    continue;
                }

                var s = TimeZoneInfo.ConvertTimeFromUtc(e.StartUtc, zone);
                var x = TimeZoneInfo.ConvertTimeFromUtc(e.EndUtc, zone);
                if (x <= today || s >= tomorrow)
                {
                    continue;
                }

                s = s < today ? today : s;
                x = x > tomorrow ? tomorrow : x;
                rows.Add(new TodayRow { Kind = TodayRowKind.Meeting, StartLocal = s, EndLocal = x, EventId = e.Id, Status = e.ShowAs, IsPast = x <= nowLocal, Minutes = (int)(x - s).TotalMinutes });
            }

            var byTask = blocks.GroupBy(b => b.TaskId).ToDictionary(g => g.Key, g => g.OrderBy(b => b.StartUtc).Select(b => b.BlockId).ToList());
            foreach (var b in blocks)
            {
                var s = TimeZoneInfo.ConvertTimeFromUtc(b.StartUtc, zone);
                if (s.Date != today)
                {
                    continue;
                }

                var x = TimeZoneInfo.ConvertTimeFromUtc(b.EndUtc, zone);
                var list = byTask[b.TaskId];
                rows.Add(new TodayRow
                {
                    Kind = TodayRowKind.Block,
                    StartLocal = s,
                    EndLocal = x,
                    TaskId = b.TaskId,
                    BlockId = b.BlockId,
                    BlockNumber = list.IndexOf(b.BlockId) + 1,
                    BlockCount = list.Count,
                    IsPast = x <= nowLocal,
                    IsProtected = b.StartUtc > nowUtc && b.StartUtc <= nowUtc.AddMinutes(rules.ProtectMinutes),
                    Minutes = (int)(x - s).TotalMinutes,
                });
            }

            if ((rules.WorkDays ?? new List<DayOfWeek>()).Contains(today.DayOfWeek))
            {
                var dayStart = today.AddMinutes(rules.DayStartMinutes);
                var dayEnd = today.AddMinutes(rules.DayEndMinutes);
                var cursor = dayStart;
                foreach (var r in rows.Where(r => !r.IsAllDay).OrderBy(r => r.StartLocal).ToList())
                {
                    if (r.StartLocal > cursor && cursor < dayEnd)
                    {
                        AddFree(rows, cursor, r.StartLocal < dayEnd ? r.StartLocal : dayEnd, nowLocal);
                    }

                    if (r.EndLocal > cursor)
                    {
                        cursor = r.EndLocal;
                    }
                }

                if (cursor < dayEnd)
                {
                    AddFree(rows, cursor, dayEnd, nowLocal);
                }
            }

            return rows
                .OrderByDescending(r => r.IsAllDay)
                .ThenBy(r => r.StartLocal)
                .ThenBy(r => r.Kind == TodayRowKind.Meeting ? 0 : r.Kind == TodayRowKind.Block ? 1 : 2)
                .ThenBy(r => r.EndLocal)
                .ToList();
        }

        public static TodaySummary Summary(DateTime nowUtc, TimeZoneInfo zone, PlanningRules rules, SchedulePlan? plan, DateTime? date = null)
        {
            var today = date?.Date ?? TimeZoneInfo.ConvertTimeFromUtc(nowUtc, zone).Date;
            var summary = new TodaySummary
            {
                IsWorkday = (rules.WorkDays ?? new List<DayOfWeek>()).Contains(today.DayOfWeek),
                WorkStartLocal = today.AddMinutes(rules.DayStartMinutes),
                WorkEndLocal = today.AddMinutes(rules.DayEndMinutes),
            };
            var day = plan?.Days.FirstOrDefault(d => d.Date == today);
            if (day != null)
            {
                summary.BookedMinutes = day.BookedMinutes;
                summary.KeptFreeMinutes = Math.Max(0, day.FreeWorkMinutes - day.BookedMinutes);
            }

            return summary;
        }

        private static void AddFree(List<TodayRow> rows, DateTime s, DateTime x, DateTime nowLocal)
        {
            var minutes = (int)(x - s).TotalMinutes;
            if (minutes >= 5)
            {
                rows.Add(new TodayRow { Kind = TodayRowKind.Free, StartLocal = s, EndLocal = x, Minutes = minutes, IsPast = x <= nowLocal });
            }
        }
    }

    /// <summary>The Tasks screen's Schedule column (mockup "Tasks").</summary>
    public static class TaskScheduleText
    {
        public static string Describe(TaskItem task, TaskPlanStatus? status, IReadOnlyList<PlannedBlock> blocks, DateTime nowUtc, TimeZoneInfo zone, CultureInfo culture, Func<string, string> taskName)
        {
            if (task.Done || status?.State == TaskState.Done)
            {
                return "Done";
            }

            if (status == null)
            {
                return "Not planned yet";
            }

            switch (status.State)
            {
                case TaskState.AwaitingReview:
                    return "Waiting for your review";
                case TaskState.Waiting:
                    return "Waits for " + taskName(status.WaitingForTaskId ?? string.Empty);
                case TaskState.Missed:
                    return "Missed: no free time on its day";
            }

            if (task.OccurrenceDate != null && status.State == TaskState.DoesNotFit)
            {
                return "Does not fit on its day";
            }

            var prefix = status.Overdue ? "Overdue \u00b7 " : string.Empty;
            if (status.AtRisk)
            {
                return "At risk \u00b7 " + DurationText.Format(status.MinutesBeforeDeadline) + " of " + DurationText.Format(task.EstimateMinutes) + " fits";
            }

            if (status.State == TaskState.DoesNotFit)
            {
                return prefix + DurationText.Format(status.UnplacedMinutes) + " does not fit in the planning window";
            }

            var today = TimeZoneInfo.ConvertTimeFromUtc(nowUtc, zone).Date;
            var future = blocks.Where(b => b.TaskId == task.Id && b.StartUtc > nowUtc).OrderBy(b => b.StartUtc)
                .Select(b => TimeZoneInfo.ConvertTimeFromUtc(b.StartUtc, zone)).ToList();
            if (future.Count == 0)
            {
                var underway = blocks.Where(b => b.TaskId == task.Id && b.StartUtc <= nowUtc && b.EndUtc > nowUtc).Select(b => (DateTime?)b.EndUtc).FirstOrDefault();
                return prefix + (underway != null ? "Underway until " + Fmt.Time(TimeZoneInfo.ConvertTimeFromUtc(underway.Value, zone), culture) : "Planned");
            }

            string Day(DateTime d) => d.Date == today ? "Today" : d.ToString("ddd", culture);
            var text = Day(future[0]) + " " + Fmt.Time(future[0], culture);
            if (future.Count >= 2)
            {
                text += " and " + (future[1].Date == future[0].Date ? string.Empty : Day(future[1]) + " ") + Fmt.Time(future[1], culture);
            }

            if (future.Count > 2)
            {
                text += ", +" + (future.Count - 2) + " more";
            }

            return prefix + text;
        }
    }
}

namespace TaskPlanner.Core.Views
{
    public enum WeekItemKind
    {
        Meeting,
        Block,
    }

    public sealed class WeekItem
    {
        public WeekItemKind Kind { get; set; }
        public DateTime StartLocal { get; set; }
        public DateTime EndLocal { get; set; }
        public string? EventId { get; set; }
        public FreeBusyStatus Status { get; set; }
        public bool IsCancelled { get; set; }
        public string? TaskId { get; set; }
        public string? BlockId { get; set; }
        public int BlockNumber { get; set; }
        public int BlockCount { get; set; }
        public bool IsPast { get; set; }
        public int Lane { get; set; }
        public int Lanes { get; set; } = 1;
    }

    public sealed class WeekAllDay
    {
        public string EventId { get; set; } = "";
        public FreeBusyStatus Status { get; set; }
        public bool IsCancelled { get; set; }
    }

    public sealed class WeekDay
    {
        public DateTime Date { get; set; }
        public bool IsToday { get; set; }
        public bool IsPast { get; set; }
        public bool IsWorkday { get; set; }

        /// <summary>The whole day lies inside the last complete read. Days outside it show nothing rather than a false "free".</summary>
        public bool IsRead { get; set; }

        public List<WeekAllDay> AllDay { get; set; } = new List<WeekAllDay>();
        public List<WeekItem> Items { get; set; } = new List<WeekItem>();
    }

    public sealed class WeekModel
    {
        public DateTime WeekStart { get; set; }
        public List<WeekDay> Days { get; set; } = new List<WeekDay>();
        public int FirstHour { get; set; }
        public int LastHour { get; set; }
        public DateTime NowLocal { get; set; }
    }

    /// <summary>The Week screen (mockup "Week").</summary>
    public static class WeekView
    {
        public static DateTime StartOfWeek(DateTime localDate)
        {
            var back = ((int)localDate.DayOfWeek + 6) % 7; // Monday = 0 ... Sunday = 6
            return localDate.Date.AddDays(-back);
        }

        /// <summary>
        /// The 7 days from <paramref name="weekStart"/>: every workday, plus any other day that has something on it.
        /// The hour range covers the working hours and every timed item shown.
        /// </summary>
        public static WeekModel Build(DateTime weekStart, DateTime nowUtc, TimeZoneInfo zone, PlanningRules rules, IReadOnlyList<CalendarEvent> meetings,
            IReadOnlyList<PlannedBlock> blocks, UtcRange? readWindow)
        {
            var nowLocal = TimeZoneInfo.ConvertTimeFromUtc(nowUtc, zone);
            var workDays = rules.WorkDays ?? new List<DayOfWeek>();
            var numbering = blocks.GroupBy(b => b.TaskId).ToDictionary(g => g.Key, g => g.OrderBy(b => b.StartUtc).Select(b => b.BlockId).ToList());
            var model = new WeekModel { WeekStart = weekStart.Date, NowLocal = nowLocal };
            var firstMinute = rules.DayStartMinutes;
            var lastMinute = rules.DayEndMinutes;

            for (var i = 0; i < 7; i++)
            {
                var date = weekStart.Date.AddDays(i);
                var next = date.AddDays(1);
                var dayStartUtc = CalendarWindow.LocalMidnightToUtc(date, zone);
                var dayEndUtc = CalendarWindow.LocalMidnightToUtc(next, zone);
                var day = new WeekDay
                {
                    Date = date,
                    IsToday = date == nowLocal.Date,
                    IsPast = date < nowLocal.Date,
                    IsWorkday = workDays.Contains(date.DayOfWeek),
                    IsRead = readWindow != null && dayStartUtc >= readWindow.Value.Start && dayEndUtc <= readWindow.Value.End,
                };

                foreach (var e in meetings.Where(e => e.Kind != EventKind.SeriesMaster))
                {
                    if (e.IsAllDay)
                    {
                        var first = AllDayDates.ToLocalDate(e.StartUtc, zone);
                        var last = AllDayDates.ToLocalDate(e.EndUtc, zone);
                        if (first <= date && (date < last || (last <= first && first == date)))
                        {
                            day.AllDay.Add(new WeekAllDay { EventId = e.Id, Status = e.ShowAs, IsCancelled = e.IsCancelled });
                        }

                        continue;
                    }

                    if (e.EndUtc <= dayStartUtc || e.StartUtc >= dayEndUtc)
                    {
                        continue;
                    }

                    var s = TimeZoneInfo.ConvertTimeFromUtc(e.StartUtc < dayStartUtc ? dayStartUtc : e.StartUtc, zone);
                    var x = TimeZoneInfo.ConvertTimeFromUtc(e.EndUtc > dayEndUtc ? dayEndUtc : e.EndUtc, zone);
                    day.Items.Add(new WeekItem { Kind = WeekItemKind.Meeting, StartLocal = s, EndLocal = x, EventId = e.Id, Status = e.ShowAs, IsCancelled = e.IsCancelled, IsPast = x <= nowLocal });
                }

                foreach (var b in blocks.Where(b => b.StartUtc >= dayStartUtc && b.StartUtc < dayEndUtc))
                {
                    var s = TimeZoneInfo.ConvertTimeFromUtc(b.StartUtc, zone);
                    var x = TimeZoneInfo.ConvertTimeFromUtc(b.EndUtc, zone);
                    var list = numbering[b.TaskId];
                    day.Items.Add(new WeekItem
                    {
                        Kind = WeekItemKind.Block,
                        StartLocal = s,
                        EndLocal = x,
                        TaskId = b.TaskId,
                        BlockId = b.BlockId,
                        BlockNumber = list.IndexOf(b.BlockId) + 1,
                        BlockCount = list.Count,
                        IsPast = x <= nowLocal,
                    });
                }

                if (!day.IsWorkday && day.Items.Count == 0 && day.AllDay.Count == 0)
                {
                    continue;
                }

                day.Items = day.Items.OrderBy(it => it.StartLocal).ThenBy(it => it.EndLocal).ToList();
                var slots = TimelineLayout.Assign(day.Items.Select(it => (it.StartLocal, it.EndLocal)).ToList());
                for (var k = 0; k < day.Items.Count; k++)
                {
                    day.Items[k].Lane = slots[k].Lane;
                    day.Items[k].Lanes = slots[k].Lanes;
                    var startMinute = (int)(day.Items[k].StartLocal - date).TotalMinutes;
                    var endMinute = (int)Math.Ceiling((day.Items[k].EndLocal - date).TotalMinutes);
                    firstMinute = Math.Min(firstMinute, startMinute);
                    lastMinute = Math.Max(lastMinute, endMinute);
                }

                model.Days.Add(day);
            }

            model.FirstHour = Math.Max(0, firstMinute / 60);
            model.LastHour = Math.Min(24, (lastMinute + 59) / 60);
            return model;
        }
    }
}
