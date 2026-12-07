using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using TaskPlanner.Core.Calendar;
using TaskPlanner.Core.Planning;
using TaskPlanner.Core.Safety;
using TaskPlanner.Core.Views;
using TaskPlanner.Infrastructure.Sync;

namespace TaskPlanner.App.Ui
{
    /// <summary>Everything the screens show, taken at one moment. Titles stay in memory only (C6).</summary>
    internal sealed class PlannerSnapshot
    {
        public IReadOnlyList<TaskItem> Tasks { get; set; } = Array.Empty<TaskItem>();
        public IReadOnlyList<PlannedBlock> Blocks { get; set; } = Array.Empty<PlannedBlock>();

        /// <summary>The last complete sync, or null before the first one.</summary>
        public SyncOutcome? Outcome { get; set; }

        /// <summary>The event map (M2) and whether booking is on.</summary>
        public IReadOnlyList<BookedBlock> Booked { get; set; } = Array.Empty<BookedBlock>();

        public bool Booking { get; set; }

        public BookedBlock? BookedOf(string blockId) => Booked.FirstOrDefault(b => b.BlockId == blockId && !b.Removed);

        /// <summary>When the plan in <see cref="Outcome"/> was made. A "Not done" after it is not in the plan yet.</summary>
        public DateTime? PlannedAtUtc { get; set; }

        public IReadOnlyDictionary<string, string> MeetingTitles { get; set; } = new Dictionary<string, string>();
        public DateTime NowUtc { get; set; }
        public TimeZoneInfo Zone { get; set; } = TimeZoneInfo.Local;
        public PlanningRules Rules { get; set; } = new PlanningRules();
        public CultureInfo Culture { get; set; } = CultureInfo.CurrentCulture;

        /// <summary>The day Today shows (M3 day-by-day navigation); null for today.</summary>
        public DateTime? ViewDay { get; set; }

        public IReadOnlyList<CalendarEvent> Meetings =>
            Outcome?.Read?.Events.Where(e => OwnershipTagValue.BlockIdOf(e.OwnershipTag) == null).ToList() ?? (IReadOnlyList<CalendarEvent>)Array.Empty<CalendarEvent>();

        public TaskPlanStatus? StatusOf(string taskId) => Outcome?.Plan != null && Outcome.Plan.Status.TryGetValue(taskId, out var s) ? s : null;

        public TaskItem? Task(string id) => Tasks.FirstOrDefault(t => t.Id == id);

        public string TaskTitle(string id) => Task(id)?.Title ?? "(deleted task)";

        public DateTime Local(DateTime utc) => TimeZoneInfo.ConvertTimeFromUtc(utc, Zone);

        /// <summary>The user chose "Not done" after the last plan was made: the review is answered, the replan is pending.</summary>
        public bool ReviewAnswered(TaskItem t) => t.WorkResetUtc != null && (PlannedAtUtc == null || t.WorkResetUtc > PlannedAtUtc);
    }

    /// <summary>Turns a <see cref="PlannerSnapshot"/> into the rows of Today, Tasks and Week. The logic itself is in Core (tested).</summary>
    internal static class PlannerPresenter
    {
        public static void FillToday(MainViewModel vm, PlannerSnapshot s)
        {
            var nowLocal = s.Local(s.NowUtc);
            var day = s.ViewDay?.Date ?? nowLocal.Date;
            var isToday = day == nowLocal.Date;
            vm.TodayHeading = (isToday ? string.Empty : day == nowLocal.Date.AddDays(1) ? "Tomorrow · " : day == nowLocal.Date.AddDays(-1) ? "Yesterday · " : string.Empty)
                + day.ToString("dddd, MMMM d", s.Culture);
            vm.TodayIsToday = isToday;
            if (s.Outcome?.Read == null)
            {
                vm.TodayRows.Clear();
                vm.SideCards.Clear();
                vm.TodaySummary = WorkHoursText(s, day);
                vm.TodayEmptyText = "Waiting for the first complete calendar read. Nothing is planned from a partial read.";
                return;
            }

            var summary = TodayView.Summary(s.NowUtc, s.Zone, s.Rules, s.Outcome.Plan, day);
            vm.TodaySummary = summary.IsWorkday
                ? DurationText.Format(summary.BookedMinutes) + " of task time planned · " + DurationText.Format(summary.KeptFreeMinutes) + " kept free ("
                    + s.Rules.KeepFreePercent + "% rule) · " + WorkHoursText(s, day)
                : "Not a workday: no task time is planned " + (isToday ? "today." : "that day.");

            var rows = TodayView.Rows(s.NowUtc, s.Zone, s.Rules, s.Meetings, s.Blocks, day);
            var views = new List<TodayRowView>();
            var nowShown = false;
            foreach (var r in rows)
            {
                if (isToday && !nowShown && !r.IsAllDay && r.StartLocal > nowLocal)
                {
                    views.Add(NowRow(nowLocal, s.Culture));
                    nowShown = true;
                }

                views.Add(Row(r, s, nowLocal));
            }

            if (isToday && !nowShown && rows.Count > 0)
            {
                views.Add(NowRow(nowLocal, s.Culture));
            }

            var outside = s.Outcome.Read != null && (CalendarWindow.LocalMidnightToUtc(day, s.Zone) >= s.Outcome.Window.End || CalendarWindow.LocalMidnightToUtc(day.AddDays(1), s.Zone) <= s.Outcome.Window.Start);
            vm.TodayEmptyText = rows.Count > 0 ? string.Empty
                : outside ? "This day is outside the calendar read (" + s.Outcome.WindowDays + " days from today)."
                : "Nothing in your calendar " + (isToday ? "today" : "that day") + " and no task time planned.";
            Update(vm.TodayRows, views, r => r.Kind + "|" + r.TimeText + "|" + r.Title + "|" + r.Detail + "|" + r.IsPast + "|" + r.TaskId + "|" + string.Join(",", r.Chips.Select(c => c.Kind + ":" + c.Text)));
            Update(vm.SideCards, SideCards(s).ToList(), c => c.Kind + "|" + c.TaskId + "|" + c.Heading + "|" + c.Title + "|" + c.Text + "|" + c.Hint);
        }

        /// <summary>
        /// Replaces only the items that changed, so the 1-minute redraw keeps keyboard focus and does not swallow a click
        /// (only the "now" line changes from minute to minute). Rebuilds the list when its shape changed.
        /// </summary>
        public static void Update<T>(ObservableCollection<T> target, IList<T> items, Func<T, string> signature)
        {
            if (target.Count != items.Count)
            {
                target.Clear();
                foreach (var item in items)
                {
                    target.Add(item);
                }

                return;
            }

            for (var i = 0; i < items.Count; i++)
            {
                if (signature(target[i]) != signature(items[i]))
                {
                    target[i] = items[i];
                }
            }
        }

        public static void FillTasks(MainViewModel vm, PlannerSnapshot s, bool showDone, string search)
        {
            var rows = new List<TaskRowView>();
            var query = (search ?? string.Empty).Trim();
            var tasks = s.Tasks.Where(t => t.Done == showDone && t.SeriesId == null && !Lunch.Is(t)) // a repeating task is listed once, as its series; lunch only on Today and Week
                .Where(t => query.Length == 0 || t.Title.IndexOf(query, StringComparison.CurrentCultureIgnoreCase) >= 0 || (t.Notes ?? string.Empty).IndexOf(query, StringComparison.CurrentCultureIgnoreCase) >= 0);
            tasks = showDone
                ? tasks.OrderByDescending(t => t.DoneUtc ?? DateTime.MinValue)
                : tasks.OrderByDescending(t => s.StatusOf(t.Id)?.AtRisk == true).ThenBy(t => t.Priority).ThenBy(t => Scheduler.DeadlineUtc(t, s.Zone, s.Rules) ?? DateTime.MaxValue).ThenBy(t => t.CreatedUtc);
            foreach (var t in tasks)
            {
                if (t.Recurrence != null)
                {
                    var next = s.Tasks.Where(o => o.SeriesId == t.Id && !o.Done && o.OccurrenceDate != null && o.OccurrenceDate.Value.Date >= s.Local(s.NowUtc).Date)
                        .OrderBy(o => o.OccurrenceDate).FirstOrDefault();
                    rows.Add(new TaskRowView
                    {
                        Id = t.Id,
                        Done = t.Done,
                        Title = t.Title,
                        Estimate = DurationText.Format(t.EstimateMinutes),
                        Priority = t.Priority.ToString(),
                        Deadline = Recurrence.Describe(t.Recurrence),
                        Schedule = next == null ? "No occurrence in the next 2 weeks"
                            : "Next: " + next.OccurrenceDate!.Value.ToString("ddd, MMM d", s.Culture) + " \u00b7 " + TaskScheduleText.Describe(next, s.StatusOf(next.Id), s.Blocks, s.NowUtc, s.Zone, s.Culture, s.TaskTitle),
                        ScheduleKind = "plain",
                    });
                    continue;
                }

                var status = s.StatusOf(t.Id);
                var answered = status?.State == TaskState.AwaitingReview && s.ReviewAnswered(t);
                var deadline = DeadlineText.Describe(t, s.NowUtc, s.Zone, s.Rules, s.Culture);
                rows.Add(new TaskRowView
                {
                    Id = t.Id,
                    Done = t.Done,
                    Title = t.Title,
                    Estimate = DurationText.Format(t.EstimateMinutes),
                    Priority = t.Priority.ToString(),
                    Deadline = deadline,
                    DeadlineOverdue = deadline.StartsWith("Overdue", StringComparison.Ordinal),
                    Schedule = answered ? "Back in the queue: planned at the next sync" : TaskScheduleText.Describe(t, status, s.Blocks, s.NowUtc, s.Zone, s.Culture, s.TaskTitle),
                    ScheduleKind = t.Done || status == null || answered ? "plain"
                        : status.State == TaskState.AwaitingReview ? "review"
                        : status.State == TaskState.Waiting ? "wait"
                        : status.AtRisk || status.Overdue || status.State == TaskState.DoesNotFit ? "risk"
                        : "plain",
                });
            }

            Update(vm.TaskRows, rows, r => r.Id + "|" + r.Done + "|" + r.Title + "|" + r.Estimate + "|" + r.Priority + "|" + r.Deadline + "|" + r.DeadlineOverdue + "|" + r.Schedule + "|" + r.ScheduleKind);
            vm.TasksEmptyText = vm.TaskRows.Count > 0 ? string.Empty
                : query.Length > 0 ? "No task matches \"" + query + "\"."
                : showDone ? "No finished tasks yet." : "No open tasks. Select Add task to plan one.";
        }

        public static WeekModel BuildWeek(PlannerSnapshot s, DateTime weekStart) =>
            WeekView.Build(weekStart, s.NowUtc, s.Zone, s.Rules, s.Meetings, s.Blocks, s.Outcome?.Read != null ? s.Outcome.Window : (UtcRange?)null);

        public static string WorkHoursText(PlannerSnapshot s, DateTime date) =>
            "Work hours " + AgendaBuilder.FormatTimeRange(date.AddMinutes(s.Rules.DayStartMinutes), date.AddMinutes(s.Rules.DayEndMinutes), s.Culture);

        /// <summary>"due today, end of day", "due Fri, Nov 20", "overdue".</summary>
        public static string DueText(TaskItem task, PlannerSnapshot s)
        {
            if (task.DeadlineKind == DeadlineKind.None)
            {
                return string.Empty;
            }

            var text = DeadlineText.Describe(task, s.NowUtc, s.Zone, s.Rules, s.Culture);
            if (text.StartsWith("Overdue", StringComparison.Ordinal))
            {
                return "overdue";
            }

            return "due " + (text.StartsWith("Today", StringComparison.Ordinal) ? "today" + text.Substring(5) : text);
        }

        private static TodayRowView NowRow(DateTime nowLocal, CultureInfo culture) => new TodayRowView
        {
            Kind = "now",
            Title = "Now · " + AgendaBuilder.FormatTimeRange(nowLocal, nowLocal, culture),
        };

        private static TodayRowView Row(TodayRow r, PlannerSnapshot s, DateTime nowLocal)
        {
            var time = r.IsAllDay ? "All day" : AgendaBuilder.FormatTimeRange(r.StartLocal, r.EndLocal, s.Culture);
            switch (r.Kind)
            {
                case TodayRowKind.Meeting:
                {
                    var label = FreeBusy.Label(r.Status);
                    var hasTitle = r.EventId != null && s.MeetingTitles.TryGetValue(r.EventId, out var title) && !string.IsNullOrWhiteSpace(title);
                    return new TodayRowView
                    {
                        TimeText = time,
                        Title = hasTitle ? s.MeetingTitles[r.EventId!] : label,
                        Detail = (hasTitle ? label + " · " : string.Empty) + "From your calendar · the app never changes it",
                        Kind = r.Status == FreeBusyStatus.OutOfOffice ? "oof" : FreeBusy.BlocksTime(r.Status) ? "meeting" : "freemeeting",
                        IsPast = r.IsPast,
                    };
                }

                case TodayRowKind.Block:
                {
                    var task = s.Task(r.TaskId ?? string.Empty);
                    var status = r.TaskId == null ? null : s.StatusOf(r.TaskId);
                    var detail = new List<string> { "Block " + r.BlockNumber + " of " + r.BlockCount };
                    if (task != null && task.Priority != Priority.Normal)
                    {
                        detail.Add(task.Priority + " priority");
                    }

                    var due = task == null ? string.Empty : DueText(task, s);
                    if (due.Length > 0)
                    {
                        detail.Add(due);
                    }

                    var chips = new List<ChipView>();
                    if (r.IsProtected)
                    {
                        chips.Add(new ChipView { Text = "Starts in " + Math.Max(1, (int)Math.Ceiling((r.StartLocal - nowLocal).TotalMinutes)) + " min · won't be moved", Kind = "info" });
                    }
                    else if (r.StartLocal <= nowLocal && nowLocal < r.EndLocal)
                    {
                        chips.Add(new ChipView { Text = "Under way · won't be moved", Kind = "info" });
                    }

                    if (r.IsPast)
                    {
                        chips.Add(new ChipView { Text = task?.Done == true ? "Past · done" : "Past · not marked Done" });
                    }

                    if (status?.AtRisk == true)
                    {
                        chips.Add(new ChipView { Text = "At risk", Kind = "risk" });
                    }

                    var booked = r.BlockId == null ? null : s.BookedOf(r.BlockId);
                    if (booked != null && booked.Released)
                    {
                        chips.Add(new ChipView { Text = "Has attendees: no longer changed by the app" });
                    }
                    else if (booked != null && booked.Pinned)
                    {
                        chips.Add(new ChipView { Text = "Moved in Outlook: your time is kept", Kind = "info" });
                    }
                    else if (booked != null)
                    {
                        chips.Add(new ChipView { Text = "In Outlook" });
                    }
                    else if (s.Booking && !r.IsPast)
                    {
                        chips.Add(new ChipView { Text = "Not booked yet" });
                    }

                    return new TodayRowView
                    {
                        TimeText = time,
                        Title = s.TaskTitle(r.TaskId ?? string.Empty),
                        Detail = string.Join(" · ", detail),
                        Kind = "block",
                        IsPast = r.IsPast,
                        TaskId = r.TaskId,
                        Chips = chips,
                    };
                }

                default:
                    return new TodayRowView { TimeText = time, Title = "Free · " + DurationText.Format(r.Minutes), Kind = "free", IsPast = r.IsPast };
            }
        }

        private static IEnumerable<SideCardView> SideCards(PlannerSnapshot s)
        {
            var open = s.Tasks.Where(t => !t.Done && !Lunch.Is(t)).ToList();
            if (s.Outcome?.Read != null)
            {
                // A meeting booked over lunch later is flagged; neither is moved (SPEC section 9, Lunch).
                var meetings = EventMap.Meetings(s.Outcome.Read.Events, s.Booked).Where(e => !e.IsCancelled && FreeBusy.BlocksTime(e.ShowAs) && !e.IsAllDay).ToList();
                foreach (var l in s.Tasks.Where(t => Lunch.Is(t) && !t.Done))
                {
                    var b = s.Blocks.FirstOrDefault(x => x.TaskId == l.Id);
                    var start = b?.StartUtc ?? l.LunchStartUtc!.Value;
                    var end = b?.EndUtc ?? l.LunchEndUtc!.Value;
                    if (end > s.NowUtc && meetings.Any(m => m.StartUtc < end && start < m.EndUtc))
                    {
                        yield return new SideCardView
                        {
                            Kind = "risk",
                            TaskId = l.Id,
                            Heading = "A meeting overlaps lunch",
                            Title = Lunch.Subject,
                            Text = AgendaBuilder.FormatTimeRange(s.Local(start), s.Local(end), s.Culture) + ". Task Planner moves neither.",
                            Hint = "Move or remove lunch in Outlook if you need to.",
                        };
                    }
                }
            }

            foreach (var t in open)
            {
                var st = s.StatusOf(t.Id);
                if (st?.State != TaskState.AwaitingReview || s.ReviewAnswered(t))
                {
                    continue;
                }

                var last = s.Blocks.Where(b => b.TaskId == t.Id && b.EndUtc <= s.NowUtc).OrderByDescending(b => b.EndUtc).FirstOrDefault();
                yield return new SideCardView
                {
                    Kind = "review",
                    TaskId = t.Id,
                    Heading = "Did you finish this task?",
                    Title = t.Title,
                    Text = last == null ? "(its planned time has passed)" : "(last block " + When(last, s) + ")",
                    Hint = "Not done puts the full " + DurationText.Format(t.EstimateMinutes) + " estimate back in the queue.",
                };
            }

            foreach (var t in open)
            {
                var st = s.StatusOf(t.Id);
                if (st == null)
                {
                    continue;
                }

                if (t.OccurrenceDate != null && (st.State == TaskState.Missed || st.State == TaskState.DoesNotFit))
                {
                    // A repeating task's occurrence is not carried over: flagged for a week, then left in the history.
                    if (t.OccurrenceDate.Value.Date >= s.Local(s.NowUtc).Date.AddDays(-7))
                    {
                        yield return new SideCardView
                        {
                            Kind = "nofit",
                            TaskId = t.Id,
                            Heading = st.State == TaskState.Missed ? "Missed" : "Does not fit on its day",
                            Title = t.Title,
                            Text = (st.State == TaskState.Missed ? "had no free time on " : "has no free time on ") + t.OccurrenceDate.Value.ToString("ddd, MMM d", s.Culture) + ". Repeating tasks are not carried over to another day.",
                            Hint = st.State == TaskState.Missed ? "Mark it Done if you did it anyway." : "Free up time that day, or change the series' preferred time.",
                        };
                    }

                    continue;
                }

                if (st.AtRisk)
                {
                    yield return new SideCardView
                    {
                        Kind = "risk",
                        TaskId = t.Id,
                        Heading = "Deadline at risk",
                        Title = t.Title,
                        Text = "needs " + DurationText.Format(t.EstimateMinutes) + ". Only " + DurationText.Format(st.MinutesBeforeDeadline) + " fits before its deadline ("
                            + DeadlineText.Describe(t, s.NowUtc, s.Zone, s.Rules, s.Culture) + ") without using the time kept free.",
                        Hint = "Change its deadline or lower another task's priority.",
                    };
                }
                else if (st.Overdue && t.OccurrenceDate == null)
                {
                    yield return new SideCardView
                    {
                        Kind = "overdue",
                        TaskId = t.Id,
                        Heading = "Past its deadline",
                        Title = t.Title,
                        Text = "was due " + DeadlineText.Describe(t, s.NowUtc, s.Zone, s.Rules, s.Culture).Replace("Overdue · ", string.Empty) + ".",
                        Hint = "Mark it Done, or give it a new deadline.",
                    };
                }
                else if (st.State == TaskState.DoesNotFit)
                {
                    yield return new SideCardView
                    {
                        Kind = "nofit",
                        TaskId = t.Id,
                        Heading = "Does not fit",
                        Title = t.Title,
                        Text = "needs " + DurationText.Format(t.EstimateMinutes) + "; " + DurationText.Format(st.UnplacedMinutes) + " of it does not fit in the next "
                            + ((s.Outcome?.WindowDays ?? 0) / 7) + " weeks.",
                        Hint = "Lower another task's priority, or split the work.",
                    };
                }
            }

            foreach (var t in open)
            {
                var st = s.StatusOf(t.Id);
                if (st?.State == TaskState.Waiting && st.WaitingForTaskId != null)
                {
                    yield return new SideCardView
                    {
                        Kind = "wait",
                        TaskId = t.Id,
                        Heading = "Waiting on another task",
                        Title = t.Title,
                        Text = "starts after " + s.TaskTitle(st.WaitingForTaskId) + " is marked Done.",
                    };
                }
            }
        }

        private static string When(PlannedBlock b, PlannerSnapshot s)
        {
            var start = s.Local(b.StartUtc);
            var end = s.Local(b.EndUtc);
            var today = s.Local(s.NowUtc).Date;
            var day = start.Date == today ? "today" : start.Date == today.AddDays(-1) ? "yesterday" : start.ToString("ddd, MMM d", s.Culture);
            return day + ", " + AgendaBuilder.FormatTimeRange(start, end, s.Culture);
        }
    }
}
