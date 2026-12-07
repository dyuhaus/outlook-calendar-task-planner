using System;
using System.Collections.Generic;
using System.Linq;
using TaskPlanner.Core.Calendar;

namespace TaskPlanner.Core.Planning
{
    public enum TaskState
    {
        /// <summary>All remaining work is placed.</summary>
        Scheduled,

        /// <summary>Some remaining work does not fit in the planning window.</summary>
        DoesNotFit,

        /// <summary>Held: a task it waits for is not done and not planned.</summary>
        Waiting,

        /// <summary>All its blocks have passed and it is not marked Done: waiting for Done or Not done.</summary>
        AwaitingReview,

        Done,

        /// <summary>An occurrence of a repeating task whose day passed with none of its time placed: flagged, not carried over (M3).</summary>
        Missed,
    }

    public sealed class TaskPlanStatus
    {
        public string TaskId { get; set; } = "";
        public TaskState State { get; set; }
        public bool AtRisk { get; set; }
        public bool Overdue { get; set; }

        /// <summary>Minutes of blocks that started already (counted as worked).</summary>
        public int WorkedMinutes { get; set; }

        /// <summary>Minutes of blocks planned from now on.</summary>
        public int PlannedMinutes { get; set; }

        /// <summary>Estimate not yet covered by worked or planned blocks.</summary>
        public int UnplacedMinutes { get; set; }

        /// <summary>Worked plus planned minutes that end before the deadline (for "3 h 35 m of 4 h fits").</summary>
        public int MinutesBeforeDeadline { get; set; }

        public DateTime? DeadlineUtc { get; set; }
        public DateTime? FinishUtc { get; set; }
        public string? WaitingForTaskId { get; set; }
    }

    /// <summary>One workday's budget: the 80 % rule (SPEC section 9, "Reserve").</summary>
    public sealed class DayBudget
    {
        public DateTime Date { get; set; }
        public int FreeWorkMinutes { get; set; }
        public int CapMinutes { get; set; }
        public int BookedMinutes { get; set; }
    }

    public sealed class ScheduleRequest
    {
        public DateTime NowUtc { get; set; }
        public TimeZoneInfo Zone { get; set; } = TimeZoneInfo.Utc;
        public PlanningRules Rules { get; set; } = new PlanningRules();
        public IReadOnlyList<TaskItem> Tasks { get; set; } = Array.Empty<TaskItem>();

        /// <summary>Other people's and the owner's meetings from a complete read (never the app's own blocks).</summary>
        public IReadOnlyList<CalendarEvent> Calendar { get; set; } = Array.Empty<CalendarEvent>();

        /// <summary>The plan kept from the previous sync.</summary>
        public IReadOnlyList<PlannedBlock> ExistingBlocks { get; set; } = Array.Empty<PlannedBlock>();

        /// <summary>The window the calendar was read for. Blocks are placed only inside it.</summary>
        public UtcRange Window { get; set; }

        public Func<string> NewBlockId { get; set; } = () => Guid.NewGuid().ToString("N");
    }

    public sealed class SchedulePlan
    {
        public IReadOnlyList<PlannedBlock> Blocks { get; set; } = Array.Empty<PlannedBlock>();
        public IReadOnlyDictionary<string, TaskPlanStatus> Status { get; set; } = new Dictionary<string, TaskPlanStatus>();
        public IReadOnlyList<DayBudget> Days { get; set; } = Array.Empty<DayBudget>();
    }

    /// <summary>
    /// The scheduler (SPEC section 9). Pure and deterministic: the same request always gives the same plan. No I/O, no
    /// clock, no AI. It never sees meeting titles or task titles.
    /// </summary>
    public static class Scheduler
    {
        public static SchedulePlan Plan(ScheduleRequest request)
        {
            if (request == null)
            {
                throw new ArgumentNullException(nameof(request));
            }

            if (request.NowUtc.Kind != DateTimeKind.Utc)
            {
                throw new ArgumentException("Now must be UTC.", nameof(request));
            }

            return new Run(request).Execute();
        }

        /// <summary>The task's deadline as a UTC instant, or null.</summary>
        public static DateTime? DeadlineUtc(TaskItem task, TimeZoneInfo zone, PlanningRules rules)
        {
            if (task == null || task.DeadlineKind == DeadlineKind.None || task.DeadlineLocal == null)
            {
                return null;
            }

            var local = task.DeadlineKind == DeadlineKind.EndOfDay
                ? task.DeadlineLocal.Value.Date.AddMinutes(rules.DayEndMinutes)
                : task.DeadlineLocal.Value;
            return LocalToUtc(local, zone);
        }

        internal static DateTime LocalToUtc(DateTime local, TimeZoneInfo zone)
        {
            var value = DateTime.SpecifyKind(local, DateTimeKind.Unspecified);
            for (var i = 0; i < 24 * 60 && zone.IsInvalidTime(value); i++)
            {
                value = value.AddMinutes(1);
            }

            return TimeZoneInfo.ConvertTimeToUtc(value, zone);
        }

        private static DateTime RoundUp5(DateTime utc)
        {
            var ticks = TimeSpan.FromMinutes(5).Ticks;
            var r = utc.Ticks % ticks;
            return r == 0 ? utc : new DateTime(utc.Ticks - r + ticks, DateTimeKind.Utc);
        }

        private static int Minutes(DateTime s, DateTime e) => (int)Math.Round((e - s).TotalMinutes);

        private static int Floor5(double minutes) => minutes <= 0 ? 0 : ((int)Math.Floor(minutes)) / 5 * 5;

        private sealed class Day
        {
            public DateTime Date;
            public DateTime WorkStart;
            public DateTime WorkEnd;
            public int Free;
            public int Cap;
            public int BaseBooked;
        }

        private sealed class TaskFacts
        {
            public TaskItem Task = null!;
            public int Worked;
            public int KeptFuture;
            public DateTime? KeptLastEnd;
            public bool HasUnderwayOrFuture;
            public bool HasCountedHistory;
            public DateTime? Deadline;
        }

        private sealed class Run
        {
            private readonly ScheduleRequest _r;
            private readonly PlanningRules _rules;
            private readonly DateTime _now;
            private readonly Dictionary<string, TaskItem> _tasks = new Dictionary<string, TaskItem>(StringComparer.Ordinal);
            private readonly List<PlannedBlock> _kept = new List<PlannedBlock>();
            private readonly Dictionary<string, Queue<string>> _reusable = new Dictionary<string, Queue<string>>(StringComparer.Ordinal);
            private readonly Dictionary<string, TaskFacts> _facts = new Dictionary<string, TaskFacts>(StringComparer.Ordinal);
            private readonly List<(DateTime S, DateTime E)> _meetingsRaw = new List<(DateTime, DateTime)>();
            private readonly List<(DateTime S, DateTime E)> _meetingsPadded = new List<(DateTime, DateTime)>();
            private readonly List<Day> _days = new List<Day>();
            private readonly Dictionary<string, TaskItem> _series = new Dictionary<string, TaskItem>(StringComparer.Ordinal);

            // Per pass
            private List<(DateTime S, DateTime E)> _occupied = new List<(DateTime, DateTime)>();
            private Dictionary<DateTime, int> _booked = new Dictionary<DateTime, int>();
            private Dictionary<string, List<(DateTime S, DateTime E)>> _placed = new Dictionary<string, List<(DateTime, DateTime)>>(StringComparer.Ordinal);
            private Dictionary<string, TaskPlanStatus> _status = new Dictionary<string, TaskPlanStatus>(StringComparer.Ordinal);
            private HashSet<string> _inProgress = new HashSet<string>(StringComparer.Ordinal);

            public Run(ScheduleRequest r)
            {
                _r = r;
                _rules = r.Rules ?? new PlanningRules();
                _now = r.NowUtc;
                foreach (var t in r.Tasks ?? Array.Empty<TaskItem>())
                {
                    if (t.Recurrence != null)
                    {
                        _series[t.Id] = t; // a series is never planned; its occurrences are
                        continue;
                    }

                    if (!_tasks.ContainsKey(t.Id))
                    {
                        _tasks.Add(t.Id, t);
                    }
                }
            }

            public SchedulePlan Execute()
            {
                BuildMeetings();
                ClassifyExistingBlocks();
                BuildDays();
                ComputeFacts();

                var urgent = new HashSet<string>(_facts.Values.Where(f => IsOverdue(f)).Select(f => f.Task.Id), StringComparer.Ordinal);
                Pass(urgent);
                var late = _status.Values.Where(s => s.AtRisk).Select(s => s.TaskId).ToList();
                if (late.Count > 0)
                {
                    foreach (var id in late)
                    {
                        urgent.Add(id);
                    }

                    Pass(urgent);
                }

                return Result();
            }

            private bool IsOverdue(TaskFacts f) => !f.Task.Done && f.Deadline != null && f.Deadline.Value <= _now;

            private void BuildMeetings()
            {
                var buffer = TimeSpan.FromMinutes(_rules.MeetingBufferMinutes);
                var fixedTasks = new HashSet<string>((_r.ExistingBlocks ?? Array.Empty<PlannedBlock>()).Where(b => b.Fixed).Select(b => b.TaskId), StringComparer.Ordinal);
                foreach (var l in _tasks.Values.Where(t => Lunch.Is(t) && !t.Done && !fixedTasks.Contains(t.Id)))
                {
                    // Lunch is time off: like a meeting, it is not work time and other blocks keep the meeting buffer around it.
                    _meetingsRaw.Add((l.LunchStartUtc!.Value, l.LunchEndUtc!.Value));
                    _meetingsPadded.Add((l.LunchStartUtc.Value - buffer, l.LunchEndUtc.Value + buffer));
                }

                foreach (var e in _r.Calendar ?? Array.Empty<CalendarEvent>())
                {
                    if (e.IsCancelled || e.Kind == EventKind.SeriesMaster || !FreeBusy.BlocksTime(e.ShowAs))
                    {
                        continue;
                    }

                    if (e.IsAllDay)
                    {
                        var first = AllDayDates.ToLocalDate(e.StartUtc, _r.Zone);
                        var end = AllDayDates.ToLocalDate(e.EndUtc, _r.Zone);
                        if (end <= first)
                        {
                            end = first.AddDays(1);
                        }

                        var s = CalendarWindow.LocalMidnightToUtc(first, _r.Zone);
                        var x = CalendarWindow.LocalMidnightToUtc(end, _r.Zone);
                        _meetingsRaw.Add((s, x));
                        _meetingsPadded.Add((s, x));
                    }
                    else if (e.EndUtc > e.StartUtc)
                    {
                        _meetingsRaw.Add((e.StartUtc, e.EndUtc));
                        _meetingsPadded.Add((e.StartUtc - buffer, e.EndUtc + buffer));
                    }
                }
            }

            private void ClassifyExistingBlocks()
            {
                var protectUntil = _now.AddMinutes(_rules.ProtectMinutes);
                foreach (var b in (_r.ExistingBlocks ?? Array.Empty<PlannedBlock>()).OrderBy(b => b.StartUtc).ThenBy(b => b.BlockId, StringComparer.Ordinal))
                {
                    if (b.StartUtc <= _now)
                    {
                        _kept.Add(b); // started or past: history, never moved (C7)
                        continue;
                    }

                    if (!_tasks.TryGetValue(b.TaskId, out var task) || task.Done)
                    {
                        continue; // future block of a deleted or done task: dropped
                    }

                    if (b.Fixed)
                    {
                        _kept.Add(b); // moved, resized or released in Outlook: the owner's time stands (M2)
                        continue;
                    }

                    var overlapsMeeting = _meetingsPadded.Any(m => m.S < b.EndUtc && b.StartUtc < m.E);
                    if (b.StartUtc <= protectUntil && !overlapsMeeting)
                    {
                        _kept.Add(b); // protection window
                        continue;
                    }

                    if (!_reusable.TryGetValue(b.TaskId, out var q))
                    {
                        q = new Queue<string>();
                        _reusable[b.TaskId] = q;
                    }

                    q.Enqueue(b.BlockId);
                }
            }

            private void BuildDays()
            {
                var window = _r.Window;
                if (window.End <= window.Start)
                {
                    return;
                }

                var firstDate = TimeZoneInfo.ConvertTimeFromUtc(window.Start, _r.Zone).Date;
                var lastDate = TimeZoneInfo.ConvertTimeFromUtc(window.End, _r.Zone).Date;
                var workDays = new HashSet<DayOfWeek>(_rules.WorkDays ?? new List<DayOfWeek>());
                var keep = (100 - Math.Max(0, Math.Min(100, _rules.KeepFreePercent))) / 100.0;
                for (var date = firstDate; date <= lastDate; date = date.AddDays(1))
                {
                    if (!workDays.Contains(date.DayOfWeek))
                    {
                        continue;
                    }

                    var start = LocalToUtc(date.AddMinutes(_rules.DayStartMinutes), _r.Zone);
                    var end = LocalToUtc(date.AddMinutes(_rules.DayEndMinutes), _r.Zone);
                    if (end <= start || end <= window.Start || start >= window.End)
                    {
                        continue;
                    }

                    var busyMinutes = Merge(_meetingsRaw.Select(m => (S: Max(m.S, start), E: Min(m.E, end))).Where(m => m.E > m.S)).Sum(m => Minutes(m.S, m.E));
                    var free = Math.Max(0, Minutes(start, end) - busyMinutes);
                    var booked = _kept.Where(b => b.StartUtc >= start && b.StartUtc < end).Sum(b => Minutes(b.StartUtc, b.EndUtc));
                    _days.Add(new Day { Date = date, WorkStart = start, WorkEnd = end, Free = free, Cap = (int)Math.Floor(free * keep), BaseBooked = booked });
                }
            }

            private void ComputeFacts()
            {
                foreach (var t in _tasks.Values)
                {
                    var f = new TaskFacts { Task = t, Deadline = DeadlineUtc(t, _r.Zone, _rules) };
                    foreach (var b in _kept.Where(b => b.TaskId == t.Id))
                    {
                        var minutes = Minutes(b.StartUtc, b.EndUtc);
                        if (b.StartUtc <= _now)
                        {
                            if (t.WorkResetUtc == null || b.StartUtc >= t.WorkResetUtc.Value)
                            {
                                f.Worked += minutes;
                                f.HasCountedHistory = true;
                                f.KeptLastEnd = Max(f.KeptLastEnd, b.EndUtc);
                            }
                        }
                        else
                        {
                            f.KeptFuture += minutes;
                            f.KeptLastEnd = Max(f.KeptLastEnd, b.EndUtc);
                        }

                        if (b.EndUtc > _now)
                        {
                            f.HasUnderwayOrFuture = true;
                        }
                    }

                    _facts[t.Id] = f;
                }
            }

            private void Pass(HashSet<string> urgent)
            {
                _occupied = new List<(DateTime, DateTime)>(_meetingsPadded);
                var gap = TimeSpan.FromMinutes(_rules.GapMinutes);
                foreach (var b in _kept)
                {
                    _occupied.Add((b.StartUtc - gap, b.EndUtc + gap));
                }

                _booked = _days.ToDictionary(d => d.Date, d => d.BaseBooked);
                _placed = new Dictionary<string, List<(DateTime, DateTime)>>(StringComparer.Ordinal);
                _status = new Dictionary<string, TaskPlanStatus>(StringComparer.Ordinal);
                _inProgress = new HashSet<string>(StringComparer.Ordinal);

                var order = _facts.Values
                    .OrderBy(f => Lunch.Is(f.Task) ? 0 : f.Task.OccurrenceDate != null ? 1 : 2) // lunch has a fixed time; recurring tasks go first on their own day
                    .ThenBy(f => f.Task.OccurrenceDate ?? DateTime.MaxValue)
                    .ThenBy(f => urgent.Contains(f.Task.Id) ? 0 : 1)
                    .ThenBy(f => (int)f.Task.Priority)
                    .ThenBy(f => f.Deadline ?? DateTime.MaxValue)
                    .ThenBy(f => f.Task.CreatedUtc)
                    .ThenBy(f => f.Task.Id, StringComparer.Ordinal)
                    .ToList();
                foreach (var f in order)
                {
                    Place(f);
                }
            }

            private void Place(TaskFacts f)
            {
                var id = f.Task.Id;
                if (_status.ContainsKey(id) || !_inProgress.Add(id))
                {
                    return;
                }

                var s = new TaskPlanStatus { TaskId = id, WorkedMinutes = f.Worked, PlannedMinutes = f.KeptFuture, DeadlineUtc = f.Deadline };
                _placed[id] = new List<(DateTime, DateTime)>();
                try
                {
                    if (f.Task.Done)
                    {
                        s.State = TaskState.Done;
                        return;
                    }

                    if (Lunch.Is(f.Task))
                    {
                        // Fixed time, never moved by the app. Kept (started, protected, moved in Outlook) or placed once.
                        s.State = TaskState.Scheduled;
                        if (f.KeptFuture == 0 && !f.HasUnderwayOrFuture && f.Task.LunchStartUtc!.Value > _now + Safety.GateContext.StartMargin)
                        {
                            _placed[id].Add((f.Task.LunchStartUtc.Value, f.Task.LunchEndUtc!.Value));
                            s.PlannedMinutes += Minutes(f.Task.LunchStartUtc.Value, f.Task.LunchEndUtc.Value);
                        }

                        return;
                    }

                    var estimate = Math.Max(0, f.Task.EstimateMinutes);
                    var remaining = Math.Max(0, estimate - f.Worked - f.KeptFuture);
                    if (remaining == 0 && f.HasCountedHistory && !f.HasUnderwayOrFuture)
                    {
                        s.State = TaskState.AwaitingReview;
                        return;
                    }

                    // Strictly after now plus the gate's margin: the gate counts a start within GateContext.StartMargin as started (C7),
                    // so a block planned closer than that would be refused (Gate 4 run, 2026-12-07).
                    var earliest = RoundUp5(_now.Add(Safety.GateContext.StartMargin).AddTicks(1));
                    if (f.Task.OccurrenceDate != null)
                    {
                        PlaceOccurrence(f, s, remaining, earliest);
                        return;
                    }

                    foreach (var depId in (f.Task.WaitsFor ?? new List<string>()).Distinct(StringComparer.Ordinal))
                    {
                        if (depId == id || !_facts.TryGetValue(depId, out var dep) || dep.Task.Done)
                        {
                            continue;
                        }

                        Place(dep);
                        if (!_status.TryGetValue(depId, out var depStatus) || depStatus.State != TaskState.Scheduled)
                        {
                            s.State = TaskState.Waiting;
                            s.WaitingForTaskId = depId;
                            return;
                        }

                        if (depStatus.FinishUtc != null && depStatus.FinishUtc.Value > earliest)
                        {
                            earliest = RoundUp5(depStatus.FinishUtc.Value);
                        }
                    }

                    var placed = remaining > 0 ? Fill(id, remaining, earliest) : 0;
                    s.PlannedMinutes += placed;
                    s.UnplacedMinutes = Math.Max(0, remaining - placed);
                    s.State = s.UnplacedMinutes > 0 ? TaskState.DoesNotFit : TaskState.Scheduled;
                }
                finally
                {
                    var ends = _placed[id].Select(b => b.E).ToList();
                    if (_facts[id].KeptLastEnd != null)
                    {
                        ends.Add(_facts[id].KeptLastEnd!.Value);
                    }

                    s.FinishUtc = ends.Count > 0 ? ends.Max() : (DateTime?)null;
                    if (f.Deadline != null)
                    {
                        var deadline = f.Deadline.Value;
                        s.Overdue = IsOverdue(f);
                        var counted = _kept.Where(b => b.TaskId == id && (b.StartUtc > _now || f.Task.WorkResetUtc == null || b.StartUtc >= f.Task.WorkResetUtc.Value))
                            .Select(b => (S: b.StartUtc, E: b.EndUtc)).Concat(_placed[id]);
                        s.MinutesBeforeDeadline = counted.Where(b => b.E <= deadline).Sum(b => Minutes(b.S, b.E));
                        s.AtRisk = !f.Task.Done && !s.Overdue && s.State != TaskState.AwaitingReview
                            && ((s.UnplacedMinutes > 0 && deadline <= _r.Window.End) || (s.FinishUtc != null && s.FinishUtc.Value > deadline));
                    }

                    _status[id] = s;
                    _inProgress.Remove(id);
                }
            }

            /// <summary>
            /// One occurrence of a repeating task: on its own day only, from the series' preferred time if it has one,
            /// else the next free slot that day. A day that has passed with nothing placed is Missed, not carried over.
            /// </summary>
            private void PlaceOccurrence(TaskFacts f, TaskPlanStatus s, int remaining, DateTime earliest)
            {
                var date = f.Task.OccurrenceDate!.Value.Date;
                var dayEnd = LocalToUtc(date.AddMinutes(_rules.DayEndMinutes), _r.Zone);
                if (dayEnd <= _now && !f.HasCountedHistory && f.KeptFuture == 0)
                {
                    s.State = TaskState.Missed;
                    s.UnplacedMinutes = remaining;
                    return;
                }

                var placed = 0;
                if (remaining > 0 && f.Task.SeriesId != null && _series.TryGetValue(f.Task.SeriesId, out var series) && series.Recurrence?.PreferredStartMinutes != null)
                {
                    var preferred = LocalToUtc(date.AddMinutes(series.Recurrence.PreferredStartMinutes.Value), _r.Zone);
                    placed = Fill(f.Task.Id, remaining, Max(earliest, preferred), date);
                }

                if (remaining - placed > 0)
                {
                    placed += Fill(f.Task.Id, remaining - placed, earliest, date);
                }

                s.PlannedMinutes += placed;
                s.UnplacedMinutes = Math.Max(0, remaining - placed);
                s.State = s.UnplacedMinutes > 0 ? TaskState.DoesNotFit : TaskState.Scheduled;
            }

            /// <summary>Places up to <paramref name="remaining"/> minutes from <paramref name="earliest"/> on, on <paramref name="onlyDate"/> if given. Returns minutes placed.</summary>
            private int Fill(string taskId, int remaining, DateTime earliest, DateTime? onlyDate = null)
            {
                var placedTotal = 0;
                var gap = TimeSpan.FromMinutes(_rules.GapMinutes);
                foreach (var day in _days)
                {
                    if (remaining <= 0)
                    {
                        break;
                    }

                    if (onlyDate != null && day.Date != onlyDate.Value)
                    {
                        continue;
                    }

                    if (day.WorkEnd <= earliest)
                    {
                        continue;
                    }

                    var from = Max(day.WorkStart, earliest);
                    foreach (var slot in Subtract((from, day.WorkEnd), _occupied))
                    {
                        var a = RoundUp5(slot.S);
                        while (remaining > 0 && a < slot.E)
                        {
                            var capLeft = day.Cap - _booked[day.Date];
                            var usable = Math.Min(Floor5((slot.E - a).TotalMinutes), Floor5(capLeft));
                            if (usable < _rules.MinBlockMinutes)
                            {
                                break;
                            }

                            var size = ChooseSize(remaining, usable);
                            if (size < _rules.MinBlockMinutes)
                            {
                                break;
                            }

                            var e = a.AddMinutes(size);
                            _placed[taskId].Add((a, e));
                            _occupied.Add((a - gap, e + gap));
                            _booked[day.Date] += size;
                            remaining -= size;
                            placedTotal += size;
                            a = RoundUp5(e + gap);
                        }

                        if (remaining <= 0)
                        {
                            break;
                        }
                    }
                }

                return placedTotal;
            }

            /// <summary>Block sizes of 30 to 90 minutes; avoids leaving a remainder under 30 when it can (95 -> 65 + 30).</summary>
            private int ChooseSize(int remaining, int usable)
            {
                var min = _rules.MinBlockMinutes;
                if (remaining <= min)
                {
                    return usable >= min ? min : 0;
                }

                var target = Floor5(Math.Min(remaining, Math.Min(_rules.MaxBlockMinutes, usable)));
                var leftover = remaining - target;
                if (leftover > 0 && leftover < min)
                {
                    var shrink = remaining - min;
                    if (shrink >= min && shrink <= usable)
                    {
                        target = shrink;
                    }
                }

                return target;
            }

            private SchedulePlan Result()
            {
                var blocks = new List<PlannedBlock>(_kept);
                var fresh = 0;
                foreach (var kv in _placed.OrderBy(k => k.Key, StringComparer.Ordinal))
                {
                    _reusable.TryGetValue(kv.Key, out var ids);
                    foreach (var b in kv.Value.OrderBy(b => b.S))
                    {
                        var id = ids != null && ids.Count > 0 ? ids.Dequeue() : _r.NewBlockId();
                        blocks.Add(new PlannedBlock { BlockId = id, TaskId = kv.Key, StartUtc = b.S, EndUtc = b.E });
                        fresh++;
                    }
                }

                var days = _days.Select(d => new DayBudget { Date = d.Date, FreeWorkMinutes = d.Free, CapMinutes = d.Cap, BookedMinutes = _booked[d.Date] }).ToList();
                return new SchedulePlan
                {
                    Blocks = blocks.OrderBy(b => b.StartUtc).ThenBy(b => b.BlockId, StringComparer.Ordinal).ToList(),
                    Status = _status,
                    Days = days,
                };
            }

            private static IEnumerable<(DateTime S, DateTime E)> Subtract((DateTime S, DateTime E) range, IEnumerable<(DateTime S, DateTime E)> taken)
            {
                var cursor = range.S;
                foreach (var t in Merge(taken.Where(t => t.E > range.S && t.S < range.E)))
                {
                    if (t.S > cursor)
                    {
                        yield return (cursor, Min(t.S, range.E));
                    }

                    cursor = Max(cursor, t.E);
                    if (cursor >= range.E)
                    {
                        yield break;
                    }
                }

                if (cursor < range.E)
                {
                    yield return (cursor, range.E);
                }
            }

            private static List<(DateTime S, DateTime E)> Merge(IEnumerable<(DateTime S, DateTime E)> items)
            {
                var result = new List<(DateTime S, DateTime E)>();
                foreach (var i in items.OrderBy(i => i.S))
                {
                    if (result.Count > 0 && i.S <= result[result.Count - 1].E)
                    {
                        var last = result[result.Count - 1];
                        result[result.Count - 1] = (last.S, Max(last.E, i.E));
                    }
                    else
                    {
                        result.Add(i);
                    }
                }

                return result;
            }

            private static DateTime Max(DateTime a, DateTime b) => a > b ? a : b;

            private static DateTime? Max(DateTime? a, DateTime b) => a == null || b > a.Value ? b : a;

            private static DateTime Min(DateTime a, DateTime b) => a < b ? a : b;
        }
    }
}
