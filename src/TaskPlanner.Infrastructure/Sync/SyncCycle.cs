using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using TaskPlanner.Core.Calendar;
using TaskPlanner.Core.Planning;
using TaskPlanner.Core.Safety;
using TaskPlanner.Infrastructure.Graph;
using TaskPlanner.Infrastructure.Logging;
using TaskPlanner.Infrastructure.Storage;

namespace TaskPlanner.Infrastructure.Sync
{
    public sealed class SyncOptions
    {
        public PlanningRules Rules { get; set; } = new PlanningRules();
        public TimeZoneInfo Zone { get; set; } = TimeZoneInfo.Utc;
        public Core.Identity.BindingStatus Binding { get; set; }
        public int StartDays { get; set; } = 14;
        public int MaxDays { get; set; } = 84;

        /// <summary>Settings › Changes to Outlook: "Book task time in Outlook". False = Preview only (C10).</summary>
        public bool Booking { get; set; }

        /// <summary>Pause in the header (C10).</summary>
        public bool Paused { get; set; }

        /// <summary>C11: an earlier 401 or 403; cleared only when the user signs in again.</summary>
        public bool AuthStopped { get; set; }

        /// <summary>Checked before every write: Pause pressed, or booking switched off, while this sync runs (C10).</summary>
        public Func<bool>? StopRequested { get; set; }

        /// <summary>The clock the gate reads at each write (C7). Without it, the sync's start time.</summary>
        public Func<DateTime>? Clock { get; set; }
    }

    /// <summary>
    /// One sync (SPEC section 9, "Sync"): read the planning window (every page), follow changes made in Outlook, plan, keep
    /// the plan, reconcile with the event map, and pass every intended write through the safety gate. In Preview the gate
    /// refuses them all (C10); with booking on they go to the writer with the gate's permits. A failed read changes nothing (C4).
    /// </summary>
    public static class SyncCycle
    {
        /// <param name="beforeWrites">Called with the new plan in <paramref name="tasks"/> before any write: it saves it, and returns false if it could not (then nothing is written, C5).</param>
        public static async Task<SyncOutcome> RunAsync(GraphReader reader, IWriteTarget? writer, TasksFile tasks, SyncOptions options, DateTime nowUtc, ILog log, CancellationToken cancellationToken,
            Func<TasksFile, bool>? beforeWrites = null)
        {
            if (reader == null || tasks == null || options == null || log == null)
            {
                throw new ArgumentNullException(reader == null ? nameof(reader) : tasks == null ? nameof(tasks) : options == null ? nameof(options) : nameof(log));
            }

            if (options.Booking && writer == null)
            {
                throw new ArgumentException("Booking needs a writer.", nameof(writer));
            }

            var days = Math.Max(1, Math.Min(options.StartDays, options.MaxDays));
            var confirmations = new Dictionary<string, LiveRead>(StringComparer.Ordinal);
            var plannedTaskOf = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var b in tasks.Blocks)
            {
                plannedTaskOf[b.BlockId] = b.TaskId;
            }

            // An occurrence of a repeating task fits on its own day or not at all: looking further ahead cannot help it.
            var occurrences = new HashSet<string>(tasks.Tasks.Where(t => t.OccurrenceDate != null).Select(t => t.Id), StringComparer.Ordinal);
            while (true)
            {
                var window = CalendarWindow.NextDays(nowUtc, options.Zone, days);
                var read = await reader.ReadCalendarViewAsync(window.Start, window.End, cancellationToken).ConfigureAwait(false);
                if (read.Outcome != ReadOutcome.Complete)
                {
                    // C4: a failed or partial read is not an empty calendar. Plan and event map stay as they are.
                    log.Warn("Sync", "sync.skipped", LogField.Of("rule", "C4"), LogField.Of("read", read.Outcome), LogField.Of("reason", read.FailureReason));
                    return new SyncOutcome { ReadOutcome = read.Outcome, Read = read, Window = window, WindowDays = days };
                }

                // Work on a copy of the map: it is committed only when this sync completes.
                var booked = tasks.Booked.Select(Copy).ToList();

                // How the read showed the app's own appointments (Gate 3 log, 2026-12-07). On the owner's tenant the view drops
                // their tags; the events are still known by ID, and every create first looks for its tag (C5, call 7).
                var match = EventMap.Match(booked, read.Events);
                if (booked.Any(b => !b.Removed))
                {
                    log.Info("Sync", "sync.match", LogField.Of("booked", booked.Count(b => !b.Removed)), LogField.Of("both", match.Both),
                        LogField.Of("idOnly", match.IdOnly), LogField.Of("tagOnly", match.TagOnly), LogField.Of("unmatched", match.Unmatched));
                }

                var tagsRead = read.OwnershipTagsRead;
                if (read.OwnershipTagsRead && match.TagsMissing)
                {
                    log.Info("Sync", "sync.view-without-tags", LogField.Of("events", match.IdOnly), LogField.Of("then", "tag-lookup-before-create"));
                }
                if (read.OwnershipTagsRead)
                {
                    // A booked event the read did not show is re-read by its ID: moved beyond the window, or deleted?
                    foreach (var missing in EventMap.MissingFromRead(booked, read.Events, window).Where(m => !confirmations.ContainsKey(m.EventId)))
                    {
                        var confirmed = await reader.ReadEventAsync(missing.EventId, cancellationToken).ConfigureAwait(false);
                        if (confirmed.Status == ReReadStatus.AuthFailed || confirmed.Status == ReReadStatus.Failed)
                        {
                            var stopped = confirmed.Status == ReReadStatus.AuthFailed ? ReadOutcome.AuthRequired : ReadOutcome.Failed;
                            log.Warn("Sync", "sync.skipped", LogField.Of("rule", "C4"), LogField.Of("read", stopped), LogField.Of("reason", "confirmation read"), LogField.Of("block", missing.BlockId));
                            return new SyncOutcome { ReadOutcome = stopped, Read = read, Window = window, WindowDays = days };
                        }

                        confirmations[missing.EventId] = confirmed;
                    }
                }

                var changes = read.OwnershipTagsRead
                    ? EventMap.FollowOutlook(booked, read.Events, window, plannedTaskOf, confirmations)
                    : new EventMapChanges(); // without tags nothing can be told about the app's events
                var existing = EventMap.PlanningBlocks(tasks.Blocks, booked, nowUtc, options.Booking);
                var meetings = EventMap.Meetings(read.Events, booked);
                // A lunch deleted in Outlook is not booked again: the owner removed it (SPEC section 9, "Changes made in Outlook").
                var lunchRemoved = new HashSet<string>(booked.Where(b => b.Removed && Lunch.IsLunchTaskId(b.TaskId)).Select(b => b.TaskId), StringComparer.Ordinal);
                var plan = Scheduler.Plan(new ScheduleRequest
                {
                    NowUtc = nowUtc,
                    Zone = options.Zone,
                    Rules = options.Rules,
                    Tasks = lunchRemoved.Count == 0 ? tasks.Tasks : tasks.Tasks.Where(t => !lunchRemoved.Contains(t.Id)).ToList(),
                    Calendar = meetings,
                    ExistingBlocks = existing,
                    Window = window,
                });

                if (days < options.MaxDays && plan.Status.Values.Any(s => s.State == TaskState.DoesNotFit && !occurrences.Contains(s.TaskId)))
                {
                    days = Math.Min(options.MaxDays, days + 7); // look one more week ahead (SPEC section 9, "Planning horizon")
                    continue;
                }

                var titles = tasks.Tasks.GroupBy(t => t.Id, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First().Title, StringComparer.Ordinal);
                var intents = Reconciler.Diff(plan.Blocks, booked, nowUtc,
                    id => Lunch.IsLunchTaskId(id) || id == WriteTest.TaskId || !titles.TryGetValue(id, out var title) ? null : SubjectHash.Of(title)); // M3: renamed tasks
                var context = new GateContext
                {
                    DryRun = !options.Booking,
                    Paused = options.Paused,
                    StopRequested = options.StopRequested,
                    Clock = options.Clock,
                    AuthStopped = options.AuthStopped,
                    ReadComplete = true,
                    TagsRead = tagsRead,
                    Binding = options.Binding,
                    NowUtc = nowUtc,
                    Booked = booked.Where(b => !b.Removed).GroupBy(b => b.BlockId).ToDictionary(g => g.Key, g => g.First()),
                    TagsInCalendar = read.Events.Where(e => e.OwnershipTag != null).Select(e => e.OwnershipTag!).ToList(),
                };
                if (options.Booking && beforeWrites != null && intents.Any(i => i.Kind == WriteKind.Create))
                {
                    // C5: save the plan, with every block ID about to be created, before the first write.
                    tasks.Blocks = plan.Blocks.ToList();
                    tasks.Booked = booked.Select(Copy).ToList();
                    context.PlanSaved = beforeWrites(tasks);
                }

                var report = await WriteRunner.RunAsync(intents, context, writer ?? NoWrites.Instance, cancellationToken).ConfigureAwait(false);
                EventMap.Apply(booked, report);

                // C5: a create whose block already had an event (found by the look for its tag): adopt that event, never a second.
                foreach (var found in report.FoundByTag)
                {
                    if (!booked.Any(b => b.BlockId == found.Key.BlockId) && !booked.Any(b => b.EventId == found.Value.EventId))
                    {
                        booked.Add(new BookedBlock { BlockId = found.Key.BlockId, TaskId = found.Key.TaskId, EventId = found.Value.EventId, StartUtc = found.Value.StartUtc, EndUtc = found.Value.EndUtc });
                        changes.Adopted.Add(found.Key.BlockId);
                        log.Info("Sync", "sync.adopted", LogField.Of("rule", "C5"), LogField.Of("block", found.Key.BlockId));
                    }
                }

                tasks.Blocks = plan.Blocks.ToList();
                tasks.Booked = booked;
                var outcome = new SyncOutcome
                {
                    ReadOutcome = ReadOutcome.Complete,
                    Read = read,
                    Plan = plan,
                    Window = window,
                    WindowDays = days,
                    WouldCreate = intents.Count(i => i.Kind == WriteKind.Create),
                    WouldMove = intents.Count(i => i.Kind == WriteKind.Move),
                    WouldDelete = intents.Count(i => i.Kind == WriteKind.Delete),
                    WouldRename = intents.Count(i => i.Kind == WriteKind.Rename),
                    Gate = report,
                    Created = report.NewlyBooked.Count,
                    Moved = report.Moved.Count,
                    Deleted = report.Deleted.Count,
                    Renamed = report.Renamed.Count,
                    OutlookChanges = changes,
                    PausedByCap = report.PausedByCap,
                    StoppedByAuth = report.StoppedByAuth,
                };
                log.Info("Sync", options.Booking ? "sync.done" : "sync.dry-run",
                    LogField.Of("events", read.Events.Count),
                    LogField.Of("pages", read.Pages),
                    LogField.Of("days", days),
                    LogField.Of("tasks", tasks.Tasks.Count),
                    LogField.Of("blocks", plan.Blocks.Count),
                    LogField.Of("wouldCreate", outcome.WouldCreate),
                    LogField.Of("wouldMove", outcome.WouldMove),
                    LogField.Of("wouldDelete", outcome.WouldDelete),
                    LogField.Of("created", outcome.Created),
                    LogField.Of("moved", outcome.Moved),
                    LogField.Of("deleted", outcome.Deleted),
                    LogField.Of("renamed", outcome.Renamed),
                    LogField.Of("refused", report.Refused.Count),
                    LogField.Of("tagLookups", report.TagLookups),
                    LogField.Of("outlookMoved", changes.MovedInOutlook.Count),
                    LogField.Of("outlookDeleted", changes.DeletedInOutlook.Count),
                    LogField.Of("adopted", changes.Adopted.Count),
                    LogField.Of("released", report.Released.Count),
                    LogField.Of("rule", options.Booking ? null : "C10"));
                foreach (var refused in report.Refused.Where(r => r.Value.Rule != "C10"))
                {
                    log.Warn("Safety", "safety.refused", LogField.Of("rule", refused.Value.Rule), LogField.Of("kind", refused.Key.Kind), LogField.Of("block", refused.Key.BlockId));
                }

                if (report.PausedByCap)
                {
                    log.Warn("Safety", "safety.paused", LogField.Of("rule", "C9"), LogField.Of("writes", context.WritesThisCycle));
                }

                return outcome;
            }
        }

        private static BookedBlock Copy(BookedBlock b) => b.Clone();

        /// <summary>Preview has no write path. The gate refuses every scheduler intent under C10 before this could be reached.</summary>
        private sealed class NoWrites : IWriteTarget
        {
            public static readonly NoWrites Instance = new NoWrites();

            public Task<LiveRead> ReReadAsync(string eventId, CancellationToken cancellationToken) => throw Never();

            public Task<TagLookup> LookUpTagAsync(string blockId, CancellationToken cancellationToken) => throw Never();

            public Task<WriteResult> CreateAsync(WritePermit permit, string ownershipTag, CancellationToken cancellationToken) => throw Never();

            public Task<WriteResult> MoveAsync(WritePermit permit, CancellationToken cancellationToken) => throw Never();

            public Task<WriteResult> DeleteAsync(WritePermit permit, CancellationToken cancellationToken) => throw Never();

            public Task<WriteResult> RenameAsync(WritePermit permit, CancellationToken cancellationToken) => throw Never();

            private static InvalidOperationException Never() => new InvalidOperationException("Preview only: Task Planner writes nothing to the calendar.");
        }
    }
}
