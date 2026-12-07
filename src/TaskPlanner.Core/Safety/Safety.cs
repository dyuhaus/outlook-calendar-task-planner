using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using TaskPlanner.Core.Identity;
using TaskPlanner.Core.Planning;

namespace TaskPlanner.Core.Safety
{
    public enum WriteKind
    {
        Create,
        Move,
        Delete,

        /// <summary>M3: a renamed task's future booked appointment gets the new title (PATCH subject only).</summary>
        Rename,
    }

    /// <summary>A change the plan would make to the calendar. Every one passes the safety gate (SPEC section 8).</summary>
    public sealed class WriteIntent
    {
        public WriteKind Kind { get; set; }
        public string BlockId { get; set; } = "";
        public string TaskId { get; set; } = "";

        /// <summary>Target times (Create, Move); the current times for Delete.</summary>
        public DateTime StartUtc { get; set; }
        public DateTime EndUtc { get; set; }

        /// <summary>The booked event's ID (Move, Delete, Rename), from the event map.</summary>
        public string? EventId { get; set; }

        /// <summary>Create, Rename: a hash of the title the event will carry, kept in the event map (never the title itself).</summary>
        public string? SubjectHash { get; set; }
    }

    /// <summary>An entry of the event map: a block booked as an Outlook event (from M2).</summary>
    public sealed class BookedBlock
    {
        public string BlockId { get; set; } = "";
        public string TaskId { get; set; } = "";
        public string EventId { get; set; } = "";
        public DateTime StartUtc { get; set; }
        public DateTime EndUtc { get; set; }

        /// <summary>Released from management (attendees added): never written again; its time still counts.</summary>
        public bool Released { get; set; }

        /// <summary>Moved or resized in Outlook: the app keeps the new time and never moves it again (SPEC section 9).</summary>
        public bool Pinned { get; set; }

        /// <summary>Deleted in Outlook: kept as a marker so the block is never recreated; its work goes elsewhere.</summary>
        public bool Removed { get; set; }

        /// <summary>Hash of the title the event was created or last renamed with (M3). Null for events booked before v1.0: never renamed.</summary>
        public string? SubjectHash { get; set; }

        /// <summary>A full copy. Every copy of a map entry goes through here.</summary>
        public BookedBlock Clone() => new BookedBlock
        {
            BlockId = BlockId,
            TaskId = TaskId,
            EventId = EventId,
            StartUtc = StartUtc,
            EndUtc = EndUtc,
            Released = Released,
            Pinned = Pinned,
            Removed = Removed,
            SubjectHash = SubjectHash,
        };
    }

    /// <summary>The title hash kept in the event map (M3), so a renamed task can be found without storing titles twice.</summary>
    public static class SubjectHash
    {
        public static string Of(string subject)
        {
            using (var sha = System.Security.Cryptography.SHA256.Create())
            {
                var bytes = sha.ComputeHash(System.Text.Encoding.UTF8.GetBytes(subject ?? string.Empty));
                return BitConverter.ToString(bytes, 0, 12).Replace("-", string.Empty).ToLowerInvariant();
            }
        }
    }

    /// <summary>An event as re-read just before a change (SPEC section 7, call 3).</summary>
    public sealed class LiveEvent
    {
        public string EventId { get; set; } = "";
        public string? OwnershipTag { get; set; }
        public DateTime StartUtc { get; set; }
        public DateTime EndUtc { get; set; }
        public bool HasAttendees { get; set; }
    }

    /// <summary>The two confirmed user actions that may write while booking is off (C10, SPEC 0.11).</summary>
    public enum UserAction
    {
        None,

        /// <summary>The write test: create, move and delete its one test event.</summary>
        WriteTest,

        /// <summary>Settings › Remove future Task Planner events: deletes only.</summary>
        RemoveFutureEvents,
    }

    /// <summary>The write test's fixed values (SPEC section 8, "Before any live write").</summary>
    public static class WriteTest
    {
        public const string TaskId = "write-test";
        public const string BlockIdPrefix = "write-test-";
        public const string Subject = "Task Planner write test (safe to delete)";
        public const int Minutes = 15;
    }

    public enum ReReadStatus
    {
        Found,
        NotFound,

        /// <summary>401 or 403 (C11).</summary>
        AuthFailed,

        /// <summary>Network or server failure: nothing is known, so nothing is written.</summary>
        Failed,
    }

    /// <summary>The result of re-reading one event right before a change (SPEC section 7, call 3).</summary>
    public sealed class LiveRead
    {
        public ReReadStatus Status { get; set; }
        public LiveEvent? Event { get; set; }

        public static LiveRead Found(LiveEvent e) => new LiveRead { Status = ReReadStatus.Found, Event = e };

        public static LiveRead Of(ReReadStatus status) => new LiveRead { Status = status };
    }

    /// <summary>
    /// The answer to the look for a block's ownership tag right before it is created (SPEC section 7, call 7; C5, owner
    /// decision 2026-12-07). The calendar view on the owner's tenant returns the app's events without their tag, so the
    /// view alone cannot show that a block already has an event.
    /// </summary>
    public sealed class TagLookup
    {
        public ReReadStatus Status { get; set; }

        /// <summary>Events in the primary calendar carrying the tag (Found only).</summary>
        public IReadOnlyList<LiveEvent> Events { get; set; } = Array.Empty<LiveEvent>();

        public static TagLookup None() => new TagLookup { Status = ReReadStatus.NotFound };

        public static TagLookup Of(ReReadStatus status) => new TagLookup { Status = status };

        public static TagLookup Found(IReadOnlyList<LiveEvent> events) => new TagLookup { Status = ReReadStatus.Found, Events = events };
    }

    public sealed class GateContext
    {
        /// <summary>A start this close to now counts as started (C7): nothing is written to an event about to begin.</summary>
        public static readonly TimeSpan StartMargin = TimeSpan.FromMinutes(1);

        /// <summary>Checked before every write: Pause pressed, or booking switched off, while the sync runs (C10).</summary>
        public Func<bool>? StopRequested { get; set; }

        /// <summary>The clock, read at each check (C7). Without it, <see cref="NowUtc"/>.</summary>
        public Func<DateTime>? Clock { get; set; }

        /// <summary>C5: the plan, with every block ID about to be created, is saved, so a restart can find what was created.</summary>
        public bool PlanSaved { get; set; } = true;

        /// <summary>Now, as read by the gate at this check.</summary>
        public DateTime Now => Clock?.Invoke() ?? NowUtc;

        /// <summary>C10: Preview only (dry-run). Blocks every write the scheduler intends.</summary>
        public bool DryRun { get; set; } = true;

        /// <summary>The confirmed user action this context serves, if any (C10).</summary>
        public UserAction Action { get; set; }

        /// <summary>For <see cref="UserAction.WriteTest"/>: the only block the test may write.</summary>
        public string? WriteTestBlockId { get; set; }

        public bool Paused { get; set; }

        /// <summary>C4: the calendar read was complete, every page, with ownership tags.</summary>
        public bool ReadComplete { get; set; }

        public bool TagsRead { get; set; }

        /// <summary>C8.</summary>
        public BindingStatus Binding { get; set; } = BindingStatus.NotBound;

        /// <summary>C11: a 401 or 403 was seen and the user has not reconnected.</summary>
        public bool AuthStopped { get; set; }

        /// <summary>C9.</summary>
        public int WritesThisCycle { get; set; }

        public int MaxWritesPerCycle { get; set; } = 50;

        public DateTime NowUtc { get; set; }

        /// <summary>The event map, by block ID (C1).</summary>
        public IReadOnlyDictionary<string, BookedBlock> Booked { get; set; } = new Dictionary<string, BookedBlock>();

        /// <summary>Ownership tag values seen in this cycle's complete read (C5).</summary>
        public IReadOnlyCollection<string> TagsInCalendar { get; set; } = Array.Empty<string>();

        /// <summary>
        /// C5 (v0.3.3): a create needs the look for its block's tag, just before, to have found nothing. On by default;
        /// only gate tests that are not about C5 switch it off.
        /// </summary>
        public bool RequireTagLookup { get; set; } = true;

        /// <summary>Block IDs whose tag was looked for in this cycle and found on no event (filled by <see cref="WriteRunner"/>).</summary>
        public ISet<string> TagLookedUpAbsent { get; } = new HashSet<string>(StringComparer.Ordinal);
    }

    public sealed class GateDecision
    {
        private GateDecision(bool allowed, string rule, string reason)
        {
            Allowed = allowed;
            Rule = rule;
            Reason = reason;
        }

        public bool Allowed { get; }

        /// <summary>The control that refused it (C1 to C11), or empty when allowed.</summary>
        public string Rule { get; }

        public string Reason { get; }

        /// <summary>For an allowed write: the single-use permit the writer's guard requires (SPEC 0.11).</summary>
        public WritePermit? Permit { get; private set; }

        public static GateDecision Allow() => new GateDecision(true, string.Empty, string.Empty);

        internal static GateDecision Allow(WriteIntent intent) => new GateDecision(true, string.Empty, string.Empty) { Permit = new WritePermit(intent) };

        public static GateDecision Refuse(string rule, string reason) => new GateDecision(false, rule, reason);
    }

    /// <summary>
    /// Proof that the safety gate allowed one exact write. Only the gate creates permits. The writer's HTTP guard sends a
    /// write only with a matching permit (method, and the event's path for a change or delete); a finished permit is spent.
    /// </summary>
    public sealed class WritePermit
    {
        /// <summary>Sends allowed for one write, so 429/503 and network retries work; nothing after it is finished.</summary>
        public const int MaxSends = 3;

        internal WritePermit(WriteIntent intent)
        {
            Kind = intent.Kind;
            BlockId = intent.BlockId;
            TaskId = intent.TaskId;
            EventId = intent.EventId;
            StartUtc = intent.StartUtc;
            EndUtc = intent.EndUtc;
        }

        public WriteKind Kind { get; }
        public string BlockId { get; }
        public string TaskId { get; }
        public string? EventId { get; }
        public DateTime StartUtc { get; }
        public DateTime EndUtc { get; }

        private int _sends;
        private int _finished;

        public string Method => Kind == WriteKind.Create ? "POST" : Kind == WriteKind.Move || Kind == WriteKind.Rename ? "PATCH" : "DELETE";

        public bool IsFinished => Volatile.Read(ref _finished) != 0;

        /// <summary>True only for this permit's method and path: POST /v1.0/me/calendar/events, or PATCH/DELETE on its own event.</summary>
        public bool Matches(string method, string absolutePath)
        {
            if (!string.Equals(method, Method, StringComparison.OrdinalIgnoreCase) || string.IsNullOrEmpty(absolutePath))
            {
                return false;
            }

            var segments = absolutePath.Split('/');
            if (segments.Length < 5 || segments[0].Length != 0
                || !string.Equals(segments[1], "v1.0", StringComparison.OrdinalIgnoreCase)
                || !string.Equals(segments[2], "me", StringComparison.OrdinalIgnoreCase)
                || !string.Equals(segments[3], "calendar", StringComparison.OrdinalIgnoreCase)
                || !string.Equals(segments[4], "events", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            if (Kind == WriteKind.Create)
            {
                return segments.Length == 5;
            }

            return segments.Length == 6 && !string.IsNullOrEmpty(EventId) && string.Equals(Uri.UnescapeDataString(segments[5]), EventId, StringComparison.Ordinal);
        }

        /// <summary>Counts one send. False once finished or after <see cref="MaxSends"/>.</summary>
        public bool TryUse() => !IsFinished && Interlocked.Increment(ref _sends) <= MaxSends;

        /// <summary>The write got its final answer: no further send with this permit.</summary>
        public void Finish() => Interlocked.Exchange(ref _finished, 1);
    }

    /// <summary>The value of the hidden ownership tag for a block: "v1|&lt;block ID&gt;".</summary>
    public static class OwnershipTagValue
    {
        private const string Prefix = "v1|";

        public static string For(string blockId) => Prefix + blockId;

        public static string? BlockIdOf(string? tagValue)
        {
            if (tagValue == null || !tagValue.StartsWith(Prefix, StringComparison.Ordinal) || tagValue.Length == Prefix.Length)
            {
                return null;
            }

            return tagValue.Substring(Prefix.Length);
        }
    }

    /// <summary>Turns the new plan and the event map into write intents.</summary>
    public static class Reconciler
    {
        /// <summary>
        /// Deletes first (freeing time), then moves, then creates. Blocks that have started are never targeted (C7); released
        /// blocks are never targeted again.
        /// </summary>
        /// <param name="subjectHashOf">The hash of a task's current title (M3), or null where the title is not the app's to set (write test, lunch).</param>
        public static IReadOnlyList<WriteIntent> Diff(IReadOnlyList<PlannedBlock> plan, IReadOnlyList<BookedBlock> booked, DateTime nowUtc, Func<string, string?>? subjectHashOf = null)
        {
            // Released (C2) and removed-in-Outlook blocks are never written again, and a removed block is never recreated.
            var released = new HashSet<string>((booked ?? Array.Empty<BookedBlock>()).Where(b => b.Released || b.Removed).Select(b => b.BlockId), StringComparer.Ordinal);
            var map = new Dictionary<string, BookedBlock>(StringComparer.Ordinal);
            foreach (var b in (booked ?? Array.Empty<BookedBlock>()).Where(b => !b.Released && !b.Removed))
            {
                if (!map.ContainsKey(b.BlockId))
                {
                    map.Add(b.BlockId, b);
                }
            }

            var planned = new HashSet<string>(StringComparer.Ordinal);
            var moves = new List<WriteIntent>();
            var renames = new List<WriteIntent>();
            var creates = new List<WriteIntent>();
            foreach (var p in (plan ?? Array.Empty<PlannedBlock>()).OrderBy(p => p.StartUtc).ThenBy(p => p.BlockId, StringComparer.Ordinal))
            {
                planned.Add(p.BlockId);
                if (p.StartUtc <= nowUtc || released.Contains(p.BlockId))
                {
                    continue;
                }

                var hash = subjectHashOf?.Invoke(p.TaskId);
                if (map.TryGetValue(p.BlockId, out var b))
                {
                    if (!b.Pinned && b.StartUtc > nowUtc && (b.StartUtc != p.StartUtc || b.EndUtc != p.EndUtc))
                    {
                        moves.Add(new WriteIntent { Kind = WriteKind.Move, BlockId = p.BlockId, TaskId = p.TaskId, EventId = b.EventId, StartUtc = p.StartUtc, EndUtc = p.EndUtc });
                    }

                    if (hash != null && b.SubjectHash != null && b.StartUtc > nowUtc && !string.Equals(hash, b.SubjectHash, StringComparison.Ordinal))
                    {
                        renames.Add(new WriteIntent { Kind = WriteKind.Rename, BlockId = p.BlockId, TaskId = p.TaskId, EventId = b.EventId, StartUtc = b.StartUtc, EndUtc = b.EndUtc, SubjectHash = hash });
                    }
                }
                else
                {
                    creates.Add(new WriteIntent { Kind = WriteKind.Create, BlockId = p.BlockId, TaskId = p.TaskId, StartUtc = p.StartUtc, EndUtc = p.EndUtc, SubjectHash = hash });
                }
            }

            var deletes = map.Values
                .Where(b => !planned.Contains(b.BlockId) && b.StartUtc > nowUtc)
                .OrderBy(b => b.StartUtc)
                .Select(b => new WriteIntent { Kind = WriteKind.Delete, BlockId = b.BlockId, TaskId = b.TaskId, EventId = b.EventId, StartUtc = b.StartUtc, EndUtc = b.EndUtc });
            return deletes.Concat(moves).Concat(renames).Concat(creates).ToList();
        }
    }

    /// <summary>
    /// The one gate every calendar write passes (SPEC section 8). It refuses anything not proven to be the app's own
    /// future appointment, and every write while paused, in dry-run, unbound, after a partial read or a 401/403, or past
    /// the per-sync cap.
    /// </summary>
    public static class SafetyGate
    {
        /// <summary>Rules that hold for the whole cycle: C10, C11, C8, C4, C9.</summary>
        public static GateDecision CheckCycle(GateContext context)
        {
            if (context == null)
            {
                throw new ArgumentNullException(nameof(context));
            }

            if (context.Paused || (context.StopRequested?.Invoke() ?? false))
            {
                return GateDecision.Refuse("C10", "Paused, or booking switched off: nothing is written.");
            }

            if (context.DryRun && context.Action == UserAction.None)
            {
                return GateDecision.Refuse("C10", "Preview only: plans are shown, nothing is written.");
            }

            if (context.AuthStopped)
            {
                return GateDecision.Refuse("C11", "A 401 or 403 stopped writes until the user reconnects.");
            }

            if (context.Binding != BindingStatus.Match)
            {
                return GateDecision.Refuse("C8", "The signed-in tenant, user or calendar does not match the binding.");
            }

            if (!context.ReadComplete || !context.TagsRead)
            {
                return GateDecision.Refuse("C4", "This cycle's calendar read was not complete, or Graph refused the ownership tag.");
            }

            if (!context.PlanSaved)
            {
                return GateDecision.Refuse("C5", "The plan could not be saved before writing, so a restart could not find what was created.");
            }

            if (context.WritesThisCycle >= context.MaxWritesPerCycle)
            {
                return GateDecision.Refuse("C9", "The limit of " + context.MaxWritesPerCycle + " writes per sync was reached.");
            }

            return GateDecision.Allow();
        }

        /// <summary>All rules for one intent. Move and Delete need the event re-read just before (<paramref name="live"/>; null = not found in the primary calendar).</summary>
        public static GateDecision Check(WriteIntent intent, GateContext context, LiveEvent? live) => Check(intent, context, live, false);

        /// <summary>As <see cref="Check(WriteIntent, GateContext, LiveEvent?)"/>; <paramref name="beforeTagLookup"/> skips only the look-for-the-tag rule, so the runner looks only for creates that pass everything else.</summary>
        internal static GateDecision Check(WriteIntent intent, GateContext context, LiveEvent? live, bool beforeTagLookup)
        {
            if (intent == null)
            {
                throw new ArgumentNullException(nameof(intent));
            }

            var cycle = CheckCycle(context);
            if (!cycle.Allowed)
            {
                return cycle;
            }

            if (context.DryRun && context.Action == UserAction.WriteTest
                && (string.IsNullOrEmpty(context.WriteTestBlockId) || !string.Equals(intent.BlockId, context.WriteTestBlockId, StringComparison.Ordinal)))
            {
                return GateDecision.Refuse("C10", "Preview only: the write test may touch only its own test event.");
            }

            if (context.DryRun && context.Action == UserAction.RemoveFutureEvents && intent.Kind != WriteKind.Delete)
            {
                return GateDecision.Refuse("C10", "Preview only: removal may only delete the app's own future events.");
            }

            var now = context.Now + GateContext.StartMargin; // about to start counts as started
            if (intent.Kind == WriteKind.Create)
            {
                if (intent.StartUtc <= now)
                {
                    return GateDecision.Refuse("C7", "A block is never created at a time that has started.");
                }

                if (context.Booked.ContainsKey(intent.BlockId) || context.TagsInCalendar.Contains(OwnershipTagValue.For(intent.BlockId)))
                {
                    return GateDecision.Refuse("C5", "An event with this block's tag already exists.");
                }

                if (!beforeTagLookup && context.RequireTagLookup && !context.TagLookedUpAbsent.Contains(intent.BlockId))
                {
                    return GateDecision.Refuse("C5", "The look for this block's tag, just before creating, did not show that no event carries it.");
                }

                return beforeTagLookup ? GateDecision.Allow() : GateDecision.Allow(intent);
            }

            if (!context.Booked.TryGetValue(intent.BlockId, out var mapped) || mapped.Released || !string.Equals(mapped.EventId, intent.EventId, StringComparison.Ordinal))
            {
                return GateDecision.Refuse("C1", "The event is not this block's entry in the event map.");
            }

            if (mapped.StartUtc <= now || (intent.Kind == WriteKind.Move && intent.StartUtc <= now))
            {
                return GateDecision.Refuse("C7", "Events that have started are never moved, renamed or deleted, and nothing is moved into the past.");
            }

            if (intent.Kind == WriteKind.Rename && (intent.StartUtc != mapped.StartUtc || intent.EndUtc != mapped.EndUtc))
            {
                return GateDecision.Refuse("C1", "A rename changes only the title, at the event map's times.");
            }

            if (intent.Kind == WriteKind.Move && mapped.Pinned)
            {
                return GateDecision.Refuse("C1", "Moved or resized in Outlook: the owner's time is kept, never moved by the app.");
            }

            if (live == null)
            {
                return GateDecision.Refuse("C3", "The event was not found in the primary calendar.");
            }

            if (!string.Equals(live.EventId, mapped.EventId, StringComparison.Ordinal)
                || !string.Equals(OwnershipTagValue.BlockIdOf(live.OwnershipTag), intent.BlockId, StringComparison.Ordinal))
            {
                return GateDecision.Refuse("C1", "The event's ownership tag does not match this block.");
            }

            if (live.StartUtc <= now)
            {
                return GateDecision.Refuse("C7", "The event has started.");
            }

            if (live.StartUtc != mapped.StartUtc || live.EndUtc != mapped.EndUtc)
            {
                return GateDecision.Refuse("C1", "Changed in Outlook since the read: the owner's time is kept.");
            }

            if (live.HasAttendees)
            {
                return GateDecision.Refuse("C2", "The event has attendees: it is released from management and never changed.");
            }

            return GateDecision.Allow(intent);
        }
    }

    public enum WriteStatus
    {
        Ok,
        AuthFailed,
        NotFound,
        Failed,
    }

    public sealed class WriteResult
    {
        public WriteStatus Status { get; set; }

        /// <summary>The new event's ID after a Create.</summary>
        public string? EventId { get; set; }
    }

    /// <summary>Where writes go: the Graph client from M2, a simulated calendar in tests.</summary>
    public interface IWriteTarget
    {
        Task<LiveRead> ReReadAsync(string eventId, CancellationToken cancellationToken);

        /// <summary>Read-only: the primary calendar's events carrying this block's ownership tag (SPEC section 7, call 7; C5).</summary>
        Task<TagLookup> LookUpTagAsync(string blockId, CancellationToken cancellationToken);

        Task<WriteResult> CreateAsync(WritePermit permit, string ownershipTag, CancellationToken cancellationToken);

        Task<WriteResult> MoveAsync(WritePermit permit, CancellationToken cancellationToken);

        Task<WriteResult> DeleteAsync(WritePermit permit, CancellationToken cancellationToken);

        /// <summary>M3: PATCH the subject only, to the task's current title (SPEC section 7, call 5).</summary>
        Task<WriteResult> RenameAsync(WritePermit permit, CancellationToken cancellationToken);
    }

    public sealed class RunReport
    {
        public int Attempted { get; set; }
        public int Succeeded { get; set; }
        public List<KeyValuePair<WriteIntent, GateDecision>> Refused { get; } = new List<KeyValuePair<WriteIntent, GateDecision>>();

        /// <summary>C9: the cap was reached; automatic scheduling must pause and the user be alerted.</summary>
        public bool PausedByCap { get; set; }

        /// <summary>C11: a write got 401 or 403; no further writes until the user reconnects.</summary>
        public bool StoppedByAuth { get; set; }

        /// <summary>C2: blocks whose events gained attendees: released from management.</summary>
        public List<string> Released { get; } = new List<string>();

        public List<BookedBlock> NewlyBooked { get; } = new List<BookedBlock>();

        /// <summary>Moves Outlook confirmed.</summary>
        public List<WriteIntent> Moved { get; } = new List<WriteIntent>();

        /// <summary>M3: events renamed to their task's new title.</summary>
        public List<WriteIntent> Renamed { get; } = new List<WriteIntent>();

        /// <summary>Deletes Outlook confirmed, or events already gone (404).</summary>
        public List<WriteIntent> Deleted { get; } = new List<WriteIntent>();

        /// <summary>Events the owner changed in Outlook after the sync's read: left alone, and to be pinned at these times.</summary>
        public List<LiveEvent> ChangedSinceRead { get; } = new List<LiveEvent>();

        /// <summary>C5: a create refused because exactly one event already carries the block's tag (a lost answer, a restart): to adopt.</summary>
        public List<KeyValuePair<WriteIntent, LiveEvent>> FoundByTag { get; } = new List<KeyValuePair<WriteIntent, LiveEvent>>();

        /// <summary>Looks for a tag made before creates (SPEC section 7, call 7).</summary>
        public int TagLookups { get; set; }
    }

    /// <summary>Runs intents through the gate, one at a time, into a write target.</summary>
    public static class WriteRunner
    {
        public static async Task<RunReport> RunAsync(IReadOnlyList<WriteIntent> intents, GateContext context, IWriteTarget target, CancellationToken cancellationToken)
        {
            if (context == null || target == null)
            {
                throw new ArgumentNullException(context == null ? nameof(context) : nameof(target));
            }

            var report = new RunReport();
            foreach (var intent in intents ?? Array.Empty<WriteIntent>())
            {
                var cycle = SafetyGate.CheckCycle(context);
                if (!cycle.Allowed)
                {
                    Refuse(report, intent, cycle);
                    continue;
                }

                LiveEvent? live = null;
                if (intent.Kind == WriteKind.Create && context.RequireTagLookup && !context.TagLookedUpAbsent.Contains(intent.BlockId))
                {
                    // C5: every rule that needs no network first; only then look for the block's tag (call 7).
                    var before = SafetyGate.Check(intent, context, null, true);
                    if (!before.Allowed)
                    {
                        Refuse(report, intent, before);
                        continue;
                    }

                    report.TagLookups++;
                    var lookup = await target.LookUpTagAsync(intent.BlockId, cancellationToken).ConfigureAwait(false);
                    if (lookup.Status == ReReadStatus.AuthFailed)
                    {
                        context.AuthStopped = true;
                        report.StoppedByAuth = true;
                        Refuse(report, intent, GateDecision.Refuse("C11", "A 401 or 403 on the look for the tag stopped writes."));
                        continue;
                    }

                    if (lookup.Status == ReReadStatus.Failed)
                    {
                        Refuse(report, intent, GateDecision.Refuse("C4", "The look for this block's tag failed, so it is not known whether the event exists."));
                        continue;
                    }

                    var carrying = lookup.Status == ReReadStatus.Found
                        ? lookup.Events.Where(e => OwnershipTagValue.BlockIdOf(e.OwnershipTag) == intent.BlockId).ToList()
                        : new List<LiveEvent>();
                    if (lookup.Status == ReReadStatus.Found && carrying.Count == 0 && lookup.Events.Count > 0)
                    {
                        // Graph's filter matched, but no event showed the tag: conclude nothing.
                        Refuse(report, intent, GateDecision.Refuse("C4", "The look for this block's tag returned events without the tag."));
                        continue;
                    }

                    if (carrying.Count > 0)
                    {
                        Refuse(report, intent, GateDecision.Refuse("C5", "An event with this block's tag already exists."));
                        if (carrying.Count == 1)
                        {
                            report.FoundByTag.Add(new KeyValuePair<WriteIntent, LiveEvent>(intent, carrying[0]));
                        }

                        continue;
                    }

                    context.TagLookedUpAbsent.Add(intent.BlockId);
                }

                if (intent.Kind != WriteKind.Create)
                {
                    // Every rule that needs no network is checked first; only then is the event re-read (call 3).
                    var before = SafetyGate.Check(intent, context, null);
                    if (!before.Allowed && before.Rule != "C3")
                    {
                        Refuse(report, intent, before);
                        continue;
                    }

                    var read = await target.ReReadAsync(intent.EventId!, cancellationToken).ConfigureAwait(false);
                    if (read.Status == ReReadStatus.AuthFailed)
                    {
                        context.AuthStopped = true; // C11: nothing more this sync, nor until the user signs in again
                        report.StoppedByAuth = true;
                        Refuse(report, intent, GateDecision.Refuse("C11", "A 401 or 403 on the re-read stopped writes."));
                        continue;
                    }

                    if (read.Status == ReReadStatus.Failed)
                    {
                        Refuse(report, intent, GateDecision.Refuse("C4", "The event could not be re-read, so nothing is known about it."));
                        continue;
                    }

                    live = read.Event;
                }

                var decision = SafetyGate.Check(intent, context, live);
                if (!decision.Allowed)
                {
                    Refuse(report, intent, decision);
                    if (live != null && context.Booked.TryGetValue(intent.BlockId, out var known)
                        && OwnershipTagValue.BlockIdOf(live.OwnershipTag) == intent.BlockId
                        && (live.StartUtc != known.StartUtc || live.EndUtc != known.EndUtc))
                    {
                        report.ChangedSinceRead.Add(live); // the owner's new time, to pin in the event map
                    }

                    continue;
                }

                var permit = decision.Permit ?? throw new InvalidOperationException("An allowed write has no permit.");
                WriteResult result;
                switch (intent.Kind)
                {
                    case WriteKind.Create:
                        result = await target.CreateAsync(permit, OwnershipTagValue.For(intent.BlockId), cancellationToken).ConfigureAwait(false);
                        break;
                    case WriteKind.Move:
                        result = await target.MoveAsync(permit, cancellationToken).ConfigureAwait(false);
                        break;
                    case WriteKind.Rename:
                        result = await target.RenameAsync(permit, cancellationToken).ConfigureAwait(false);
                        break;
                    case WriteKind.Delete:
                        result = await target.DeleteAsync(permit, cancellationToken).ConfigureAwait(false);
                        break;
                    default:
                        throw new InvalidOperationException("Unknown write kind.");
                }

                context.WritesThisCycle++;
                report.Attempted++;
                if (result.Status == WriteStatus.AuthFailed)
                {
                    context.AuthStopped = true;
                    report.StoppedByAuth = true;
                    continue;
                }

                if (result.Status == WriteStatus.Ok)
                {
                    report.Succeeded++;
                    if (intent.Kind == WriteKind.Create && !string.IsNullOrEmpty(result.EventId))
                    {
                        report.NewlyBooked.Add(new BookedBlock { BlockId = intent.BlockId, TaskId = intent.TaskId, EventId = result.EventId!, StartUtc = intent.StartUtc, EndUtc = intent.EndUtc, SubjectHash = intent.SubjectHash });
                    }
                    else if (intent.Kind == WriteKind.Move)
                    {
                        report.Moved.Add(intent);
                    }
                    else if (intent.Kind == WriteKind.Delete)
                    {
                        report.Deleted.Add(intent);
                    }
                    else if (intent.Kind == WriteKind.Rename)
                    {
                        report.Renamed.Add(intent);
                    }
                }
                else if (result.Status == WriteStatus.NotFound && intent.Kind == WriteKind.Delete)
                {
                    report.Deleted.Add(intent); // already gone: the goal of the delete holds
                }
            }

            return report;
        }

        private static void Refuse(RunReport report, WriteIntent intent, GateDecision decision)
        {
            report.Refused.Add(new KeyValuePair<WriteIntent, GateDecision>(intent, decision));
            if (decision.Rule == "C9")
            {
                report.PausedByCap = true;
            }

            if (decision.Rule == "C2" && !report.Released.Contains(intent.BlockId))
            {
                report.Released.Add(intent.BlockId);
            }
        }
    }
}
