using System;
using System.Collections.Generic;
using System.Linq;

namespace TaskPlanner.Core.Planning
{
    public enum Priority
    {
        High = 0,
        Normal = 1,
        Low = 2,
    }

    public enum DeadlineKind
    {
        /// <summary>No deadline.</summary>
        None,

        /// <summary>End of the workday on <see cref="TaskItem.DeadlineLocal"/>'s date.</summary>
        EndOfDay,

        /// <summary>An exact local date and time.</summary>
        At,
    }

    /// <summary>
    /// A task the owner typed in (SPEC section 9). Title and notes are for the screen only: never logged
    /// (they are registered with the redactor) and never needed by the scheduler.
    /// </summary>
    public sealed class TaskItem
    {
        public string Id { get; set; } = "";
        public string Title { get; set; } = "";
        public string Notes { get; set; } = "";

        /// <summary>15-minute steps, 15 to 525 (8 h 45 m), as in the mockup's editor.</summary>
        public int EstimateMinutes { get; set; }

        public Priority Priority { get; set; } = Priority.Normal;
        public DeadlineKind DeadlineKind { get; set; }

        /// <summary>Local date (EndOfDay) or local date and time (At), in the planning time zone.</summary>
        public DateTime? DeadlineLocal { get; set; }

        /// <summary>IDs of tasks this one waits for.</summary>
        public List<string> WaitsFor { get; set; } = new List<string>();

        public DateTime CreatedUtc { get; set; }
        public bool Done { get; set; }
        public DateTime? DoneUtc { get; set; }

        /// <summary>Set by "Not done": blocks that started before this no longer count as work done, so the full estimate returns to the queue.</summary>
        public DateTime? WorkResetUtc { get; set; }

        /// <summary>Set on a repeating task's series (M3). The series itself is never planned; its occurrences are.</summary>
        public RecurrenceRule? Recurrence { get; set; }

        /// <summary>Set on one occurrence of a series: the series' task ID.</summary>
        public string? SeriesId { get; set; }

        /// <summary>Set on one occurrence of a series: its local date. It is planned on that day only.</summary>
        public DateTime? OccurrenceDate { get; set; }

        /// <summary>Set on a lunch (M3, ID prefix <see cref="Lunch.TaskIdPrefix"/>): its fixed start. Lunch is booked as an Out of Office appointment.</summary>
        public DateTime? LunchStartUtc { get; set; }

        public DateTime? LunchEndUtc { get; set; }

        /// <summary>A full copy: every property, lists and the repeat rule included. Every copy of a task goes through here.</summary>
        public TaskItem Clone() => new TaskItem
        {
            Id = Id,
            Title = Title,
            Notes = Notes,
            EstimateMinutes = EstimateMinutes,
            Priority = Priority,
            DeadlineKind = DeadlineKind,
            DeadlineLocal = DeadlineLocal,
            WaitsFor = (WaitsFor ?? new List<string>()).ToList(),
            CreatedUtc = CreatedUtc,
            Done = Done,
            DoneUtc = DoneUtc,
            WorkResetUtc = WorkResetUtc,
            Recurrence = Recurrence?.Clone(),
            SeriesId = SeriesId,
            OccurrenceDate = OccurrenceDate,
            LunchStartUtc = LunchStartUtc,
            LunchEndUtc = LunchEndUtc,
        };
    }

    /// <summary>"Add lunch" (SPEC section 9, Lunch): a fixed-time appointment the scheduler plans around and never moves.</summary>
    public static class Lunch
    {
        public const string TaskIdPrefix = "lunch-";
        public const string Subject = "Lunch";
        public const int DefaultMinutes = 60;

        public static bool IsLunchTaskId(string? taskId) => taskId != null && taskId.StartsWith(TaskIdPrefix, StringComparison.Ordinal);

        public static bool Is(TaskItem? task) => task != null && IsLunchTaskId(task.Id) && task.LunchStartUtc != null && task.LunchEndUtc != null;

        public static TaskItem Create(string id, DateTime startUtc, DateTime endUtc, DateTime createdUtc) => new TaskItem
        {
            Id = TaskIdPrefix + id,
            Title = Subject,
            EstimateMinutes = (int)Math.Round((endUtc - startUtc).TotalMinutes),
            CreatedUtc = createdUtc,
            LunchStartUtc = startUtc,
            LunchEndUtc = endUtc,
        };

        /// <summary>Why a lunch cannot be added here, or null. <paramref name="busy"/>: meetings that block time, the app's own events excluded.</summary>
        public static string? Check(DateTime startUtc, DateTime endUtc, DateTime nowUtc, IEnumerable<(DateTime S, DateTime E)> busy, IEnumerable<TaskItem> tasks)
        {
            if (endUtc <= startUtc) return "Lunch needs a length.";
            if ((endUtc - startUtc).TotalMinutes > 180) return "Lunch is at most 3 hours.";
            if (startUtc <= nowUtc + Safety.GateContext.StartMargin) return "That time has started or starts within a minute.";
            if (busy.Any(m => m.S < endUtc && startUtc < m.E)) return "A meeting is at that time. Lunch is never booked over a meeting.";
            if (tasks.Any(t => Is(t) && !t.Done && t.LunchStartUtc < endUtc && startUtc < t.LunchEndUtc)) return "Lunch is already booked at that time.";
            return null;
        }
    }

    /// <summary>Planning rules (SPEC section 9), all configurable in Settings.</summary>
    public sealed class PlanningRules
    {
        public List<DayOfWeek> WorkDays { get; set; } = new List<DayOfWeek> { DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday };

        /// <summary>Minutes after local midnight: 480 = 8:00 a.m.</summary>
        public int DayStartMinutes { get; set; } = 8 * 60;

        /// <summary>Minutes after local midnight: 1020 = 5:00 p.m.</summary>
        public int DayEndMinutes { get; set; } = 17 * 60;

        public int MinBlockMinutes { get; set; } = 30;
        public int MaxBlockMinutes { get; set; } = 90;
        public int GapMinutes { get; set; } = 10;
        public int MeetingBufferMinutes { get; set; } = 5;
        public int KeepFreePercent { get; set; } = 20;
        public int ProtectMinutes { get; set; } = 15;
    }

    /// <summary>One block of task time. In M1 it is only planned; from M2 it is booked as an Outlook appointment.</summary>
    public sealed class PlannedBlock
    {
        public string BlockId { get; set; } = "";
        public string TaskId { get; set; } = "";
        public DateTime StartUtc { get; set; }
        public DateTime EndUtc { get; set; }

        /// <summary>Booked and moved, resized or released in Outlook: kept at its time while its task is open (M2).</summary>
        public bool Fixed { get; set; }
    }
}
