using TaskPlanner.Core.Safety;

namespace TaskPlanner.Core.Tests.Safety;

/// <summary>A made-up calendar that records every write attempt (SPEC section 16, "Safety gate").</summary>
internal sealed class SimulatedCalendar : TaskPlanner.Infrastructure.Sync.IEventWriter
{
    internal sealed class SimEvent
    {
        public string Id = "";
        public string? Tag;
        public DateTime Start;
        public DateTime End;
        public bool HasAttendees;
        public string Calendar = "primary";
        public string Subject = "";
    }

    private int _next;

    public Dictionary<string, SimEvent> Events { get; } = new();
    public List<string> Requests { get; } = new();
    public bool FailWithAuth { get; set; }

    /// <summary>The re-read before a change answers 401/403, or fails.</summary>
    public bool ReReadAuthFails { get; set; }
    public bool ReReadFails { get; set; }

    /// <summary>Called after each write, e.g. to press Pause or move the clock mid-sync.</summary>
    public Action? AfterWrite { get; set; }
    public bool TimeOutAfterCreate { get; set; }

    public int WriteCount => Requests.Count(r => !r.StartsWith("GET", StringComparison.Ordinal));

    public SimEvent Add(string id, DateTime start, DateTime end, string? tag = null, bool attendees = false, string calendar = "primary", string subject = "")
    {
        var e = new SimEvent { Id = id, Start = start, End = end, Tag = tag, HasAttendees = attendees, Calendar = calendar, Subject = subject };
        Events[id] = e;
        return e;
    }

    public async Task<TaskPlanner.Infrastructure.Graph.ReReadResult> ReReadDetailedAsync(string eventId, CancellationToken cancellationToken)
    {
        var live = await ReReadAsync(eventId, cancellationToken);
        var outcome = live.Status == ReReadStatus.Found ? TaskPlanner.Infrastructure.Graph.ReReadOutcome.Found
            : live.Status == ReReadStatus.NotFound ? TaskPlanner.Infrastructure.Graph.ReReadOutcome.NotFound
            : live.Status == ReReadStatus.AuthFailed ? TaskPlanner.Infrastructure.Graph.ReReadOutcome.AuthRequired
            : TaskPlanner.Infrastructure.Graph.ReReadOutcome.Failed;
        return new TaskPlanner.Infrastructure.Graph.ReReadResult { Outcome = outcome, Event = live.Event };
    }

    public Task<LiveRead> ReReadAsync(string eventId, CancellationToken cancellationToken)
    {
        Requests.Add("GET " + eventId);
        if (ReReadAuthFails)
        {
            return Task.FromResult(LiveRead.Of(ReReadStatus.AuthFailed));
        }

        if (ReReadFails)
        {
            return Task.FromResult(LiveRead.Of(ReReadStatus.Failed));
        }

        // /me/calendar/events/{id} only finds events in the primary calendar (C3).
        if (!Events.TryGetValue(eventId, out var e) || e.Calendar != "primary")
        {
            return Task.FromResult(LiveRead.Of(ReReadStatus.NotFound));
        }

        return Task.FromResult(LiveRead.Found(new LiveEvent { EventId = e.Id, OwnershipTag = e.Tag, StartUtc = e.Start, EndUtc = e.End, HasAttendees = e.HasAttendees }));
    }

    /// <summary>The look for a tag answers 401/403, or fails.</summary>
    public bool LookupAuthFails { get; set; }
    public bool LookupFails { get; set; }

    public int LookupCount => Requests.Count(r => r.StartsWith("GET tag:", StringComparison.Ordinal));

    /// <summary>/me/calendar/events?$filter=... on the tag: primary calendar only (C3).</summary>
    public Task<TagLookup> LookUpTagAsync(string blockId, CancellationToken cancellationToken)
    {
        Requests.Add("GET tag:" + blockId);
        if (LookupAuthFails)
        {
            return Task.FromResult(TagLookup.Of(ReReadStatus.AuthFailed));
        }

        if (LookupFails)
        {
            return Task.FromResult(TagLookup.Of(ReReadStatus.Failed));
        }

        var tag = OwnershipTagValue.For(blockId);
        var found = Events.Values.Where(e => e.Calendar == "primary" && e.Tag == tag)
            .Select(e => new LiveEvent { EventId = e.Id, OwnershipTag = e.Tag, StartUtc = e.Start, EndUtc = e.End, HasAttendees = e.HasAttendees }).ToList();
        return Task.FromResult(found.Count == 0 ? TagLookup.None() : TagLookup.Found(found));
    }

    /// <summary>Every write must carry a gate permit for exactly that write, used once (SPEC 0.11).</summary>
    private static void CheckPermit(WritePermit permit, string method, string path)
    {
        if (permit == null || !permit.Matches(method, path) || !permit.TryUse())
        {
            throw new InvalidOperationException("write without a matching gate permit: " + method + " " + path);
        }

        permit.Finish();
    }

    public Task<WriteResult> CreateAsync(WritePermit permit, string ownershipTag, CancellationToken cancellationToken)
    {
        CheckPermit(permit, "POST", "/v1.0/me/calendar/events");
        var intent = permit;
        Requests.Add("POST " + intent.BlockId);
        if (FailWithAuth)
        {
            return Task.FromResult(new WriteResult { Status = WriteStatus.AuthFailed });
        }

        var id = "ev" + (++_next);
        Add(id, intent.StartUtc, intent.EndUtc, ownershipTag);
        AfterWrite?.Invoke();
        return Task.FromResult(TimeOutAfterCreate ? new WriteResult { Status = WriteStatus.Failed } : new WriteResult { Status = WriteStatus.Ok, EventId = id });
    }

    public Task<WriteResult> MoveAsync(WritePermit permit, CancellationToken cancellationToken)
    {
        CheckPermit(permit, "PATCH", "/v1.0/me/calendar/events/" + permit.EventId);
        var intent = permit;
        Requests.Add("PATCH " + intent.EventId);
        if (FailWithAuth)
        {
            return Task.FromResult(new WriteResult { Status = WriteStatus.AuthFailed });
        }

        var e = Events[intent.EventId!];
        e.Start = intent.StartUtc;
        e.End = intent.EndUtc;
        AfterWrite?.Invoke();
        return Task.FromResult(new WriteResult { Status = WriteStatus.Ok, EventId = e.Id });
    }

    public Task<WriteResult> DeleteAsync(WritePermit permit, CancellationToken cancellationToken)
    {
        CheckPermit(permit, "DELETE", "/v1.0/me/calendar/events/" + permit.EventId);
        var intent = permit;
        Requests.Add("DELETE " + intent.EventId);
        if (FailWithAuth)
        {
            return Task.FromResult(new WriteResult { Status = WriteStatus.AuthFailed });
        }

        if (!Events.Remove(intent.EventId!))
        {
            return Task.FromResult(new WriteResult { Status = WriteStatus.NotFound });
        }

        return Task.FromResult(new WriteResult { Status = WriteStatus.Ok });
    }

    /// <summary>Renames recorded as "RENAME eventId taskId"; the simulated event's subject becomes "title of task".</summary>
    public Task<WriteResult> RenameAsync(WritePermit permit, CancellationToken cancellationToken)
    {
        CheckPermit(permit, "PATCH", "/v1.0/me/calendar/events/" + permit.EventId);
        Requests.Add("RENAME " + permit.EventId + " " + permit.TaskId);
        if (FailWithAuth)
        {
            return Task.FromResult(new WriteResult { Status = WriteStatus.AuthFailed });
        }

        Events[permit.EventId!].Subject = "renamed " + permit.TaskId;
        AfterWrite?.Invoke();
        return Task.FromResult(new WriteResult { Status = WriteStatus.Ok, EventId = permit.EventId });
    }
}
