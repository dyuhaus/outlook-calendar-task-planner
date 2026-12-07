using System;
using System.Collections.Generic;
using System.Linq;
using TaskPlanner.Core.Calendar;
using TaskPlanner.Core.Planning;

namespace TaskPlanner.Core.Safety
{
    /// <summary>What a complete read showed about the app's booked events (SPEC section 9, "Changes made in Outlook").</summary>
    public sealed class EventMapChanges
    {
        public List<string> MovedInOutlook { get; } = new List<string>();
        public List<string> DeletedInOutlook { get; } = new List<string>();
        public List<string> Adopted { get; } = new List<string>();
    }

    /// <summary>How a calendar read showed the app's booked events (SPEC section 9, "As built in v0.3.2").</summary>
    public sealed class ReadMatch
    {
        private readonly Dictionary<string, CalendarEvent> _byBlock = new Dictionary<string, CalendarEvent>(StringComparer.Ordinal);

        /// <summary>Found with the booked event ID and its tag.</summary>
        public int Both { get; internal set; }

        /// <summary>Found by the booked event ID, but the read carried no tag for it.</summary>
        public int IdOnly { get; internal set; }

        /// <summary>Found by its tag alone: the read showed the event under another ID.</summary>
        public int TagOnly { get; internal set; }

        /// <summary>Not recognised in the read: re-read by ID before anything is concluded.</summary>
        public int Unmatched { get; internal set; }

        /// <summary>The read dropped the tag of an event the app knows by ID: the tag lookup before a create (C5) cannot be trusted.</summary>
        public bool TagsMissing => IdOnly > 0;

        public bool TryGet(string blockId, out CalendarEvent ev) => _byBlock.TryGetValue(blockId, out ev!);

        internal void Add(string blockId, CalendarEvent ev) => _byBlock[blockId] = ev;

        internal bool Claimed(CalendarEvent ev) => _byBlock.Values.Any(x => ReferenceEquals(x, ev));
    }

    /// <summary>The event map (booked blocks) kept in step with Outlook and with the plan (M2).</summary>
    public static class EventMap
    {
        /// <summary>
        /// Recognises the app's booked events in a read, for planning only (writes still need the tag and the ID on the live
        /// re-read, C1). First by the booked event ID: with its tag, or with no tag at all (the read dropped it). Then, for the
        /// rest, by the tag alone when exactly one event carries it (the read showed the event under another ID). An event with
        /// the booked ID but another block's tag, or a tag carried by several events, settles nothing: the re-read by ID decides.
        /// </summary>
        public static ReadMatch Match(IReadOnlyList<BookedBlock> booked, IReadOnlyList<CalendarEvent> read)
        {
            var match = new ReadMatch();
            var events = read ?? Array.Empty<CalendarEvent>();
            var open = (booked ?? Array.Empty<BookedBlock>()).Where(b => !b.Removed).ToList();
            var rest = new List<BookedBlock>();
            foreach (var b in open)
            {
                var byId = events.Where(e => string.Equals(e.Id, b.EventId, StringComparison.Ordinal)).ToList();
                if (byId.Count != 1 || match.Claimed(byId[0]))
                {
                    rest.Add(b);
                    continue;
                }

                var e = byId[0];
                if (e.OwnershipTag == null)
                {
                    match.Add(b.BlockId, e);
                    match.IdOnly++;
                }
                else if (OwnershipTagValue.BlockIdOf(e.OwnershipTag) == b.BlockId)
                {
                    match.Add(b.BlockId, e);
                    match.Both++;
                }
                else
                {
                    match.Unmatched++; // the booked ID with another block's tag: conclude nothing
                }
            }

            var bookedIds = new HashSet<string>(open.Select(b => b.EventId), StringComparer.Ordinal);
            foreach (var b in rest)
            {
                var byTag = events.Where(e => OwnershipTagValue.BlockIdOf(e.OwnershipTag) == b.BlockId).ToList();
                if (byTag.Count == 1 && !match.Claimed(byTag[0]) && !bookedIds.Contains(byTag[0].Id))
                {
                    match.Add(b.BlockId, byTag[0]);
                    match.TagOnly++;
                }
                else
                {
                    match.Unmatched++;
                }
            }

            return match;
        }

        /// <summary>
        /// Follows changes made in Outlook, from a complete read with tags: a moved or resized event keeps its new time and is
        /// pinned; a deleted one inside the read window is marked removed, never recreated; a tagged event of a planned block
        /// missing from the map (a lost answer, a restart) is adopted, so it is never created twice (C5).
        /// </summary>
        public static EventMapChanges FollowOutlook(List<BookedBlock> booked, IReadOnlyList<CalendarEvent> read, UtcRange window, IReadOnlyDictionary<string, string> plannedTaskOf,
            IReadOnlyDictionary<string, LiveRead>? confirmations = null)
        {
            if (booked == null)
            {
                throw new ArgumentNullException(nameof(booked));
            }

            var changes = new EventMapChanges();
            var match = Match(booked, read ?? Array.Empty<CalendarEvent>());
            var tagged = (read ?? Array.Empty<CalendarEvent>())
                .Select(e => new { Event = e, Block = OwnershipTagValue.BlockIdOf(e.OwnershipTag) })
                .Where(x => x.Block != null)
                .ToList();

            foreach (var b in booked.Where(b => !b.Removed))
            {
                if (match.TryGet(b.BlockId, out var seen))
                {
                    if (seen.StartUtc != b.StartUtc || seen.EndUtc != b.EndUtc)
                    {
                        b.StartUtc = seen.StartUtc;
                        b.EndUtc = seen.EndUtc;
                        if (!b.Released)
                        {
                            b.Pinned = true;
                        }

                        changes.MovedInOutlook.Add(b.BlockId);
                    }

                    continue;
                }

                // Missing from the read: only its re-read by ID tells a move beyond the window from a deletion.
                // Without a clear answer nothing is concluded.
                if (confirmations == null || !confirmations.TryGetValue(b.EventId, out var confirmed))
                {
                    continue;
                }

                if (confirmed.Status == ReReadStatus.NotFound)
                {
                    b.Removed = true;
                    changes.DeletedInOutlook.Add(b.BlockId);
                }
                else if (confirmed.Status == ReReadStatus.Found && confirmed.Event != null
                    && OwnershipTagValue.BlockIdOf(confirmed.Event.OwnershipTag) == b.BlockId
                    && (confirmed.Event.StartUtc != b.StartUtc || confirmed.Event.EndUtc != b.EndUtc))
                {
                    b.StartUtc = confirmed.Event.StartUtc;
                    b.EndUtc = confirmed.Event.EndUtc;
                    if (!b.Released)
                    {
                        b.Pinned = true;
                    }

                    changes.MovedInOutlook.Add(b.BlockId);
                }
            }

            var known = new HashSet<string>(booked.Select(b => b.BlockId), StringComparer.Ordinal);
            foreach (var x in tagged.Where(x => !x.Event.IsCancelled))
            {
                if (!known.Contains(x.Block!) && plannedTaskOf != null && plannedTaskOf.TryGetValue(x.Block!, out var taskId))
                {
                    booked.Add(new BookedBlock { BlockId = x.Block!, TaskId = taskId, EventId = x.Event.Id, StartUtc = x.Event.StartUtc, EndUtc = x.Event.EndUtc });
                    known.Add(x.Block!);
                    changes.Adopted.Add(x.Block!);
                }
            }

            // Markers for deletions long past can go: nothing is planned in the past.
            booked.RemoveAll(b => b.Removed && b.EndUtc < window.Start.AddDays(-30));
            return changes;
        }

        /// <summary>Booked events the read should have shown but did not: each is re-read by its ID before anything is concluded.</summary>
        public static List<BookedBlock> MissingFromRead(IReadOnlyList<BookedBlock> booked, IReadOnlyList<CalendarEvent> read, UtcRange window)
        {
            var match = Match(booked, read);
            return (booked ?? Array.Empty<BookedBlock>())
                .Where(b => !b.Removed && b.EndUtc > window.Start && b.StartUtc < window.End && !match.TryGet(b.BlockId, out _))
                .ToList();
        }

        /// <summary>The kept plan as the scheduler's input: booked times win, pinned and released blocks are fixed, Outlook deletions dropped.
        /// While booking, a block whose time has started but was never booked is dropped: only booked time counts as worked.</summary>
        public static List<PlannedBlock> PlanningBlocks(IReadOnlyList<PlannedBlock> kept, IReadOnlyList<BookedBlock> booked, DateTime nowUtc, bool booking)
        {
            var map = new Dictionary<string, BookedBlock>(StringComparer.Ordinal);
            foreach (var b in booked ?? Array.Empty<BookedBlock>())
            {
                map[b.BlockId] = b;
            }

            var result = new List<PlannedBlock>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var p in kept ?? Array.Empty<PlannedBlock>())
            {
                if (!seen.Add(p.BlockId))
                {
                    continue;
                }

                if (map.TryGetValue(p.BlockId, out var b))
                {
                    if (b.Removed)
                    {
                        continue; // deleted in Outlook: its work goes to another slot
                    }

                    result.Add(new PlannedBlock { BlockId = p.BlockId, TaskId = p.TaskId, StartUtc = b.StartUtc, EndUtc = b.EndUtc, Fixed = b.Pinned || b.Released });
                    continue;
                }

                if (booking && p.StartUtc <= nowUtc)
                {
                    continue; // planned but never booked: it did not happen
                }

                result.Add(new PlannedBlock { BlockId = p.BlockId, TaskId = p.TaskId, StartUtc = p.StartUtc, EndUtc = p.EndUtc, Fixed = p.Fixed });
            }

            foreach (var b in map.Values.Where(b => !b.Removed && !seen.Contains(b.BlockId)))
            {
                // Booked but missing from the plan (a restored or older plan): the scheduler keeps it or drops it, and a drop becomes a delete.
                result.Add(new PlannedBlock { BlockId = b.BlockId, TaskId = b.TaskId, StartUtc = b.StartUtc, EndUtc = b.EndUtc, Fixed = b.Pinned || b.Released });
            }

            return result;
        }

        /// <summary>Busy time for the scheduler: every read event except the app's own managed blocks.</summary>
        public static List<CalendarEvent> Meetings(IReadOnlyList<CalendarEvent> read, IReadOnlyList<BookedBlock> booked)
        {
            var match = Match(booked, read);
            var managed = new List<CalendarEvent>();
            foreach (var b in (booked ?? Array.Empty<BookedBlock>()).Where(b => !b.Released && !b.Removed))
            {
                if (match.TryGet(b.BlockId, out var own))
                {
                    managed.Add(own);
                }
            }

            var meetings = (read ?? Array.Empty<CalendarEvent>())
                .Where(e => !managed.Any(m => ReferenceEquals(m, e)))
                .ToList();

            // A block the owner deleted in Outlook frees that time for the owner: it is not booked again (SPEC section 9).
            foreach (var b in (booked ?? Array.Empty<BookedBlock>()).Where(b => b.Removed && b.EndUtc > b.StartUtc))
            {
                meetings.Add(new CalendarEvent("removed:" + b.BlockId, b.StartUtc, b.EndUtc, FreeBusyStatus.Busy, false, false, EventKind.SingleInstance, null));
            }

            return meetings;
        }

        /// <summary>Records what Outlook confirmed: new bookings, moves, deletes, and blocks released under C2.</summary>
        public static void Apply(List<BookedBlock> booked, RunReport report)
        {
            if (booked == null || report == null)
            {
                throw new ArgumentNullException(booked == null ? nameof(booked) : nameof(report));
            }

            foreach (var n in report.NewlyBooked)
            {
                booked.RemoveAll(b => b.BlockId == n.BlockId);
                booked.Add(n);
            }

            foreach (var m in report.Moved)
            {
                var b = booked.FirstOrDefault(x => x.BlockId == m.BlockId);
                if (b != null)
                {
                    b.StartUtc = m.StartUtc;
                    b.EndUtc = m.EndUtc;
                }
            }

            foreach (var r in report.Renamed)
            {
                var b = booked.FirstOrDefault(x => x.BlockId == r.BlockId);
                if (b != null)
                {
                    b.SubjectHash = r.SubjectHash;
                }
            }

            foreach (var d in report.Deleted)
            {
                booked.RemoveAll(b => b.BlockId == d.BlockId);
            }

            foreach (var live in report.ChangedSinceRead)
            {
                var b = booked.FirstOrDefault(x => x.EventId == live.EventId && x.BlockId == OwnershipTagValue.BlockIdOf(live.OwnershipTag));
                if (b != null && !b.Released)
                {
                    b.StartUtc = live.StartUtc;
                    b.EndUtc = live.EndUtc;
                    b.Pinned = true;
                }
            }

            foreach (var id in report.Released)
            {
                var b = booked.FirstOrDefault(x => x.BlockId == id);
                if (b != null)
                {
                    b.Released = true;
                }
            }
        }
    }
}
