using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using TaskPlanner.Core.Identity;
using TaskPlanner.Core.Planning;
using TaskPlanner.Core.Safety;
using TaskPlanner.Infrastructure.Graph;
using TaskPlanner.Infrastructure.Logging;

namespace TaskPlanner.Infrastructure.Sync
{
    /// <summary>A writer that can also re-read one event with the full outcome (found, not found, failed).</summary>
    public interface IEventWriter : IWriteTarget
    {
        Task<ReReadResult> ReReadDetailedAsync(string eventId, CancellationToken cancellationToken);
    }

    public enum WriteTestStep
    {
        NotStarted,
        Created,
        Moved,
        Passed,
    }

    /// <summary>The write test's progress, kept in settings so a restart can finish or clean up the test event.</summary>
    public sealed class WriteTestState
    {
        public WriteTestStep Step { get; set; }
        public string? BlockId { get; set; }
        public string? EventId { get; set; }

        /// <summary>The block ID of a Create sent but not confirmed: a retry reuses it, so a lost answer cannot make a second event (C5).</summary>
        public string? PendingBlockId { get; set; }
        public DateTime StartUtc { get; set; }
        public DateTime EndUtc { get; set; }
        public DateTime? PassedUtc { get; set; }
    }

    public sealed class WriteTestResult
    {
        public bool Ok { get; set; }

        /// <summary>Plain words for the Settings panel. Names no meeting or task.</summary>
        public string Message { get; set; } = "";

        /// <summary>The gate rule that refused the step, if any.</summary>
        public string? Rule { get; set; }
    }

    public sealed class WriteTestOptions
    {
        public PlanningRules Rules { get; set; } = new PlanningRules();
        public TimeZoneInfo Zone { get; set; } = TimeZoneInfo.Utc;
        public BindingStatus Binding { get; set; }
        public bool Paused { get; set; }
        public bool AuthStopped { get; set; }

        /// <summary>Checked before every write: Pause pressed while the step runs (C10).</summary>
        public Func<bool>? StopRequested { get; set; }

        /// <summary>The clock the gate reads at each write (C7).</summary>
        public Func<DateTime>? Clock { get; set; }
    }

    /// <summary>
    /// The write test (SPEC section 8, "Before any live write"; owner decision 2026-11-19): Create, Move and Delete one
    /// throwaway event, one step per button, each through the safety gate (C10 lets the write test touch only its own event)
    /// and each confirmed by re-reading the event by its ID.
    /// </summary>
    public static class WriteTestRunner
    {
        /// <param name="saveBeforeWrite">Saves the state, holding the block ID about to be created, before the POST; false = nothing is written.</param>
        public static async Task<WriteTestResult> CreateAsync(GraphReader reader, IEventWriter writer, WriteTestState state, WriteTestOptions options, DateTime nowUtc, ILog log, CancellationToken cancellationToken,
            Func<WriteTestState, bool>? saveBeforeWrite = null)
        {
            if (state.Step == WriteTestStep.Created || state.Step == WriteTestStep.Moved)
            {
                return Fail("A test event already exists. Move or delete it first, or select Start over.");
            }

            var read = await ReadAsync(reader, options, nowUtc, 8, cancellationToken).ConfigureAwait(false);
            if (read == null)
            {
                return Fail(Describe("C4"), "C4");
            }

            var slot = WriteTestSlot.Find(nowUtc, options.Zone, options.Rules, read.Events);
            if (slot == null)
            {
                return Fail("There are no free 15 minutes inside work hours in the next 7 days. Nothing was written.");
            }

            var block = state.PendingBlockId ?? WriteTest.BlockIdPrefix + Guid.NewGuid().ToString("N");

            // C5: a Create sent earlier whose answer was lost made an event with this tag: adopt it, do not create a second.
            var earlier = read.Events.FirstOrDefault(e => !e.IsCancelled && OwnershipTagValue.BlockIdOf(e.OwnershipTag) == block);
            if (earlier != null)
            {
                state.Step = WriteTestStep.Created;
                state.BlockId = block;
                state.EventId = earlier.Id;
                state.StartUtc = earlier.StartUtc;
                state.EndUtc = earlier.EndUtc;
                state.PendingBlockId = null;
                log.Info("WriteTest", "write-test.adopted", LogField.Of("block", block));
                return Ok("Found the test event from the earlier try, " + When(state, options.Zone) + " (event ID ending " + Tail(earlier.Id) + "). Check Outlook, then select Move.");
            }

            state.PendingBlockId = block;
            if (saveBeforeWrite != null && !saveBeforeWrite(state))
            {
                return Fail("The test's progress could not be saved, so nothing was written. Try again.", "C5");
            }

            var intent = new WriteIntent { Kind = WriteKind.Create, BlockId = block, TaskId = WriteTest.TaskId, StartUtc = slot.Value, EndUtc = slot.Value.AddMinutes(WriteTest.Minutes) };
            var report = await WriteRunner.RunAsync(new[] { intent }, Context(options, read, nowUtc, block, null), writer, cancellationToken).ConfigureAwait(false);
            log.Info("WriteTest", "write-test.create", LogField.Of("block", block), LogField.Of("ok", report.NewlyBooked.Count == 1), LogField.Of("refused", Rule(report)));
            if (report.FoundByTag.Count == 1 && report.FoundByTag[0].Key.BlockId == block)
            {
                // C5: the look for the tag found the event an earlier try made (its answer was lost): adopt it.
                var found = report.FoundByTag[0].Value;
                state.Step = WriteTestStep.Created;
                state.BlockId = block;
                state.EventId = found.EventId;
                state.StartUtc = found.StartUtc;
                state.EndUtc = found.EndUtc;
                state.PendingBlockId = null;
                log.Info("WriteTest", "write-test.adopted", LogField.Of("block", block), LogField.Of("by", "tag-lookup"));
                return Ok("Found the test event from the earlier try, " + When(state, options.Zone) + " (event ID ending " + Tail(found.EventId) + "). Check Outlook, then select Move.");
            }

            if (report.Refused.Count > 0 || report.StoppedByAuth)
            {
                return Fail(Describe(Rule(report) ?? "C11"), Rule(report) ?? "C11");
            }

            if (report.NewlyBooked.Count != 1)
            {
                return Fail("Outlook did not confirm the test event. Select Create again: if Outlook made it, the app finds it instead of making a second one.");
            }

            var booked = report.NewlyBooked[0];
            state.Step = WriteTestStep.Created;
            state.BlockId = block;
            state.PendingBlockId = null;
            state.EventId = booked.EventId;
            state.StartUtc = booked.StartUtc;
            state.EndUtc = booked.EndUtc;
            state.PassedUtc = null;

            var check = await writer.ReReadDetailedAsync(booked.EventId, cancellationToken).ConfigureAwait(false);
            if (check.Outcome != ReReadOutcome.Found || check.Event == null || check.Event.OwnershipTag != OwnershipTagValue.For(block)
                || check.Event.StartUtc != state.StartUtc || check.Event.EndUtc != state.EndUtc || check.Event.HasAttendees)
            {
                return Fail("The test event was created, but reading it back by its ID did not match. Check Outlook, then select Delete.");
            }

            return Ok("Created " + When(state, options.Zone) + " (event ID ending " + Tail(booked.EventId) + "). Check Outlook, then select Move.");
        }

        public static async Task<WriteTestResult> MoveAsync(GraphReader reader, IEventWriter writer, WriteTestState state, WriteTestOptions options, DateTime nowUtc, ILog log, CancellationToken cancellationToken)
        {
            if (state.Step != WriteTestStep.Created || state.BlockId == null || state.EventId == null)
            {
                return Fail("Create the test event first.");
            }

            var read = await ReadAsync(reader, options, nowUtc, 8, cancellationToken).ConfigureAwait(false);
            if (read == null)
            {
                return Fail(Describe("C4"), "C4");
            }

            var intent = new WriteIntent
            {
                Kind = WriteKind.Move, BlockId = state.BlockId, TaskId = WriteTest.TaskId, EventId = state.EventId,
                StartUtc = state.StartUtc.AddMinutes(WriteTest.Minutes), EndUtc = state.EndUtc.AddMinutes(WriteTest.Minutes),
            };
            var report = await WriteRunner.RunAsync(new[] { intent }, Context(options, read, nowUtc, state.BlockId, Mapped(state)), writer, cancellationToken).ConfigureAwait(false);
            log.Info("WriteTest", "write-test.move", LogField.Of("block", state.BlockId), LogField.Of("ok", report.Moved.Count == 1), LogField.Of("refused", Rule(report)));
            if (report.Refused.Count > 0 || report.StoppedByAuth)
            {
                return Fail(Describe(Rule(report) ?? "C11"), Rule(report) ?? "C11");
            }

            if (report.Moved.Count != 1)
            {
                return Fail("Outlook did not confirm the move. Check Outlook, then try Move again or select Delete.");
            }

            state.StartUtc = intent.StartUtc;
            state.EndUtc = intent.EndUtc;
            state.Step = WriteTestStep.Moved;
            var check = await writer.ReReadDetailedAsync(state.EventId, cancellationToken).ConfigureAwait(false);
            if (check.Outcome != ReReadOutcome.Found || check.Event == null || check.Event.StartUtc != state.StartUtc || check.Event.EndUtc != state.EndUtc)
            {
                return Fail("Outlook accepted the move, but reading the event back by its ID did not show the new time. Check Outlook, then select Delete.");
            }

            return Ok("Moved to " + When(state, options.Zone) + ". Check Outlook, then select Delete.");
        }

        public static async Task<WriteTestResult> DeleteAsync(GraphReader reader, IEventWriter writer, WriteTestState state, WriteTestOptions options, DateTime nowUtc, ILog log, CancellationToken cancellationToken)
        {
            if ((state.Step != WriteTestStep.Created && state.Step != WriteTestStep.Moved) || state.BlockId == null || state.EventId == null)
            {
                return Fail("There is no test event to delete.");
            }

            var read = await ReadAsync(reader, options, nowUtc, 8, cancellationToken).ConfigureAwait(false);
            if (read == null)
            {
                return Fail(Describe("C4"), "C4");
            }

            var intent = new WriteIntent { Kind = WriteKind.Delete, BlockId = state.BlockId, TaskId = WriteTest.TaskId, EventId = state.EventId, StartUtc = state.StartUtc, EndUtc = state.EndUtc };
            var report = await WriteRunner.RunAsync(new[] { intent }, Context(options, read, nowUtc, state.BlockId, Mapped(state)), writer, cancellationToken).ConfigureAwait(false);
            log.Info("WriteTest", "write-test.delete", LogField.Of("block", state.BlockId), LogField.Of("ok", report.Deleted.Count == 1), LogField.Of("refused", Rule(report)));
            if (report.Refused.Count > 0 || report.StoppedByAuth)
            {
                return Fail(Describe(Rule(report) ?? "C11"), Rule(report) ?? "C11");
            }

            var check = await writer.ReReadDetailedAsync(state.EventId, cancellationToken).ConfigureAwait(false);
            if (check.Outcome != ReReadOutcome.NotFound)
            {
                return Fail(check.Outcome == ReReadOutcome.Found
                    ? "Outlook still shows the test event. Delete it by hand, then select Start over."
                    : "The delete was sent, but it could not be confirmed. Check Outlook, then select Delete again.");
            }

            state.Step = WriteTestStep.Passed;
            state.PassedUtc = nowUtc;
            log.Info("WriteTest", "write-test.passed", LogField.Of("block", state.BlockId));
            return Ok("Deleted, and confirmed gone by its ID. The write test passed: you can now turn on booking.");
        }

        /// <summary>Plain words for a refusal. Names no meeting or task.</summary>
        public static string Describe(string rule)
        {
            switch (rule)
            {
                case "C10":
                    return "Task Planner is paused. Resume, then run the step again. Nothing was written.";
                case "C8":
                    return "This is not the account Task Planner was set up with. Nothing was written.";
                case "C11":
                    return "Outlook refused the request (sign-in or permission). Sign in again, then run the step again.";
                case "C4":
                    return "Your calendar could not be read completely, with the app's tags. Nothing was written. Try again in a moment.";
                case "C3":
                    return "The test event was not found in your calendar (deleted by hand?). Nothing was written. Select Start over.";
                case "C1":
                    return "The event does not carry this test's tag. Nothing was written.";
                case "C2":
                    return "The event has attendees, so it is never changed. Delete it by hand, then select Start over.";
                case "C7":
                    return "The test event has started, so the app no longer changes it. Delete it in Outlook, then select Start over.";
                case "C5":
                    return "An event with this test's tag already exists. Nothing was written.";
                default:
                    return "The safety gate refused the step (" + rule + "). Nothing was written.";
            }
        }

        private static async Task<CalendarReadResult?> ReadAsync(GraphReader reader, WriteTestOptions options, DateTime nowUtc, int days, CancellationToken cancellationToken)
        {
            var window = Core.Calendar.CalendarWindow.NextDays(nowUtc, options.Zone, days);
            var read = await reader.ReadCalendarViewAsync(window.Start, window.End, cancellationToken).ConfigureAwait(false);
            return read.Outcome == ReadOutcome.Complete ? read : null;
        }

        private static GateContext Context(WriteTestOptions options, CalendarReadResult read, DateTime nowUtc, string block, BookedBlock? mapped) => new GateContext
        {
            DryRun = true, // the write test runs as a confirmed user action whatever the booking switch says (C10)
            Action = UserAction.WriteTest,
            WriteTestBlockId = block,
            Paused = options.Paused,
            StopRequested = options.StopRequested,
            Clock = options.Clock,
            AuthStopped = options.AuthStopped,
            ReadComplete = true,
            // C4: a complete read that Graph answered with the tag requested. On the owner's tenant the view returns the app's
            // events without their tag (Gate 3, 2026-12-07); ownership is proven on the re-read by ID (C1) and, before the
            // create, by the look for the tag (C5, call 7; owner decision 2026-12-07).
            TagsRead = read.OwnershipTagsRead,
            Binding = options.Binding,
            NowUtc = nowUtc,
            Booked = mapped == null ? new Dictionary<string, BookedBlock>() : new Dictionary<string, BookedBlock> { [mapped.BlockId] = mapped },
            TagsInCalendar = read.Events.Where(e => e.OwnershipTag != null).Select(e => e.OwnershipTag!).ToList(),
        };

        private static BookedBlock Mapped(WriteTestState s) => new BookedBlock { BlockId = s.BlockId!, TaskId = WriteTest.TaskId, EventId = s.EventId!, StartUtc = s.StartUtc, EndUtc = s.EndUtc };

        private static string? Rule(RunReport report) => report.Refused.Count > 0 ? report.Refused[0].Value.Rule : null;

        private static string When(WriteTestState s, TimeZoneInfo zone)
        {
            var start = TimeZoneInfo.ConvertTimeFromUtc(s.StartUtc, zone);
            var end = TimeZoneInfo.ConvertTimeFromUtc(s.EndUtc, zone);
            return Core.Calendar.AgendaBuilder.FormatTimeRange(start, end, System.Globalization.CultureInfo.CurrentCulture) + " on " + start.ToString("ddd, MMM d", System.Globalization.CultureInfo.CurrentCulture);
        }

        private static string Tail(string id) => id.Length <= 6 ? id : id.Substring(id.Length - 6);

        private static WriteTestResult Ok(string message) => new WriteTestResult { Ok = true, Message = message };

        private static WriteTestResult Fail(string message, string? rule = null) => new WriteTestResult { Ok = false, Message = message, Rule = rule };
    }

    public sealed class RemovalResult
    {
        public bool ReadFailed { get; set; }
        public int Removed { get; set; }

        /// <summary>The blocks whose events were deleted (or already gone): dropped from the plan so they get fresh IDs.</summary>
        public List<string> RemovedBlockIds { get; } = new List<string>();
        public int Refused { get; set; }
        public string? FirstRefusalRule { get; set; }
    }

    /// <summary>Settings › Remove future Task Planner events (SPEC section 13): deletes only the app's own future events, through the gate.</summary>
    public static class FutureEventRemover
    {
        /// <summary>What a removal would delete now: the event map's future entries that are still the app's (not released, not removed).</summary>
        public static IReadOnlyList<BookedBlock> List(Storage.TasksFile tasks, DateTime nowUtc) =>
            (tasks?.Booked ?? new List<BookedBlock>()).Where(b => !b.Released && !b.Removed && b.StartUtc > nowUtc).OrderBy(b => b.StartUtc).ToList();

        /// <param name="confirmedBlockIds">The blocks the owner saw in the confirmation list: nothing else is deleted (SPEC section 13).</param>
        public static async Task<RemovalResult> RunAsync(GraphReader reader, IEventWriter writer, Storage.TasksFile tasks, IReadOnlyCollection<string> confirmedBlockIds, WriteTestOptions options, DateTime nowUtc, ILog log, CancellationToken cancellationToken)
        {
            var today = Core.Calendar.CalendarWindow.LocalToday(nowUtc, options.Zone);
            var lastEnd = tasks.Booked.Count == 0 ? nowUtc : tasks.Booked.Max(b => b.EndUtc);
            var days = Math.Max(1, Math.Min(120, (int)Math.Ceiling((TimeZoneInfo.ConvertTimeFromUtc(lastEnd, options.Zone).Date - today).TotalDays) + 2));
            var window = Core.Calendar.CalendarWindow.NextDays(nowUtc, options.Zone, days);
            var read = await reader.ReadCalendarViewAsync(window.Start, window.End, cancellationToken).ConfigureAwait(false);
            if (read.Outcome != ReadOutcome.Complete || !read.OwnershipTagsRead)
            {
                log.Warn("Sync", "removal.skipped", LogField.Of("rule", "C4"), LogField.Of("read", read.Outcome));
                return new RemovalResult { ReadFailed = true, FirstRefusalRule = "C4" };
            }

            var booked = tasks.Booked.Select(b => b.Clone()).ToList();
            var planned = tasks.Blocks.GroupBy(b => b.BlockId).ToDictionary(g => g.Key, g => g.First().TaskId);
            EventMap.FollowOutlook(booked, read.Events, window, planned);
            var confirmed = new HashSet<string>(confirmedBlockIds ?? Array.Empty<string>(), StringComparer.Ordinal);
            var intents = booked.Where(b => !b.Released && !b.Removed && b.StartUtc > nowUtc && confirmed.Contains(b.BlockId)).OrderBy(b => b.StartUtc)
                .Select(b => new WriteIntent { Kind = WriteKind.Delete, BlockId = b.BlockId, TaskId = b.TaskId, EventId = b.EventId, StartUtc = b.StartUtc, EndUtc = b.EndUtc })
                .ToList();
            var context = new GateContext
            {
                DryRun = true, // removal is a confirmed user action: deletes only, whatever the booking switch says (C10)
                Action = UserAction.RemoveFutureEvents,
                Paused = options.Paused,
                StopRequested = options.StopRequested,
                Clock = options.Clock,
                AuthStopped = options.AuthStopped,
                ReadComplete = true,
                TagsRead = true,
                Binding = options.Binding,
                NowUtc = nowUtc,
                Booked = booked.Where(b => !b.Removed).GroupBy(b => b.BlockId).ToDictionary(g => g.Key, g => g.First()),
                TagsInCalendar = read.Events.Where(e => e.OwnershipTag != null).Select(e => e.OwnershipTag!).ToList(),
            };
            var report = await WriteRunner.RunAsync(intents, context, writer, cancellationToken).ConfigureAwait(false);
            EventMap.Apply(booked, report);
            tasks.Booked = booked;
            var result = new RemovalResult { Removed = report.Deleted.Count, Refused = report.Refused.Count, FirstRefusalRule = report.Refused.Count > 0 ? report.Refused[0].Value.Rule : null };
            result.RemovedBlockIds.AddRange(report.Deleted.Select(d => d.BlockId));
            log.Info("Sync", "removal.done", LogField.Of("intended", intents.Count), LogField.Of("removed", result.Removed), LogField.Of("refused", result.Refused), LogField.Of("rule", result.FirstRefusalRule));
            return result;
        }
    }
}
