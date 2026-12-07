using System;
using System.Collections.Generic;
using System.Linq;
using TaskPlanner.Core.Planning;
using TaskPlanner.Infrastructure.Logging;

namespace TaskPlanner.Infrastructure.Storage
{
    /// <summary>tasks.json (SPEC section 4): the tasks and the kept plan.</summary>
    public sealed class TasksFile : IVersionedData
    {
        public int FormatVersion { get; set; } = JsonFileStore.CurrentFormatVersion;
        public List<TaskItem> Tasks { get; set; } = new List<TaskItem>();
        public List<PlannedBlock> Blocks { get; set; } = new List<PlannedBlock>();

        /// <summary>The event map (M2): blocks booked as Outlook events, by block ID.</summary>
        public List<Core.Safety.BookedBlock> Booked { get; set; } = new List<Core.Safety.BookedBlock>();

        /// <summary>
        /// Repairs what a hand-edited or damaged file could hold, so the screens and the scheduler never fail on it every
        /// minute: blocks without a known task, without an ID or ending before they start are dropped; times become UTC.
        /// Returns how many entries were dropped.
        /// </summary>
        public static int Sanitize(TasksFile data)
        {
            if (data == null)
            {
                throw new ArgumentNullException(nameof(data));
            }

            data.Tasks ??= new List<TaskItem>();
            data.Blocks ??= new List<PlannedBlock>();
            var dropped = data.Tasks.RemoveAll(t => t == null || string.IsNullOrEmpty(t.Id));
            foreach (var t in data.Tasks)
            {
                t.WaitsFor ??= new List<string>();
                t.Title ??= string.Empty;
                t.Notes ??= string.Empty;
            }

            foreach (var b in data.Blocks.Where(b => b != null))
            {
                b.StartUtc = Utc(b.StartUtc);
                b.EndUtc = Utc(b.EndUtc);
            }

            var ids = new HashSet<string>(data.Tasks.Select(t => t.Id), StringComparer.Ordinal);
            dropped += data.Blocks.RemoveAll(b => b == null || string.IsNullOrEmpty(b.BlockId) || b.TaskId == null || !ids.Contains(b.TaskId) || b.EndUtc <= b.StartUtc);

            // The event map (M2): an entry without a block and an event ID can prove nothing (C1). Its task may be gone: the
            // next sync then deletes its future event through the gate.
            data.Booked ??= new List<Core.Safety.BookedBlock>();
            dropped += data.Booked.RemoveAll(b => b == null || string.IsNullOrEmpty(b.BlockId) || string.IsNullOrEmpty(b.EventId) || b.EndUtc < b.StartUtc);
            foreach (var b in data.Booked)
            {
                b.StartUtc = Utc(b.StartUtc);
                b.EndUtc = Utc(b.EndUtc);
                b.TaskId ??= string.Empty;
            }

            var seen = new HashSet<string>(StringComparer.Ordinal);
            dropped += data.Booked.RemoveAll(b => !seen.Add(b.BlockId));
            return dropped;
        }

        private static DateTime Utc(DateTime value) =>
            value.Kind == DateTimeKind.Utc ? value : value.Kind == DateTimeKind.Local ? value.ToUniversalTime() : DateTime.SpecifyKind(value, DateTimeKind.Utc);

        /// <summary>Task titles and notes must never reach a log: they are registered with the redactor when loaded.</summary>
        public static void RegisterSensitive(TasksFile data, SensitiveValues sensitive)
        {
            if (data == null || sensitive == null)
            {
                return;
            }

            foreach (var task in data.Tasks)
            {
                sensitive.Add(task.Title);
                sensitive.Add(task.Notes);
            }
        }
    }
}
