using System;

namespace TaskPlanner.Core.Calendar
{
    /// <summary>Graph event "type".</summary>
    public enum EventKind
    {
        SingleInstance,
        Occurrence,
        Exception,
        SeriesMaster,
        Unknown,
    }

    /// <summary>
    /// One event from the calendar read. Holds only what calendarView is allowed to return (SPEC section 7, call 2):
    /// there is deliberately no subject, body, attendee, location or organizer field.
    /// </summary>
    public sealed class CalendarEvent
    {
        public CalendarEvent(string id, DateTime startUtc, DateTime endUtc, FreeBusyStatus showAs, bool isAllDay, bool isCancelled, EventKind kind, string? ownershipTag)
        {
            if (string.IsNullOrWhiteSpace(id))
            {
                throw new ArgumentException("Event ID is required.", nameof(id));
            }

            if (startUtc.Kind != DateTimeKind.Utc || endUtc.Kind != DateTimeKind.Utc)
            {
                throw new ArgumentException("Event times must be UTC.");
            }

            if (endUtc < startUtc)
            {
                throw new ArgumentException("Event ends before it starts.");
            }

            Id = id;
            StartUtc = startUtc;
            EndUtc = endUtc;
            ShowAs = showAs;
            IsAllDay = isAllDay;
            IsCancelled = isCancelled;
            Kind = kind;
            OwnershipTag = ownershipTag;
        }

        public string Id { get; }
        public DateTime StartUtc { get; }
        public DateTime EndUtc { get; }
        public FreeBusyStatus ShowAs { get; }
        public bool IsAllDay { get; }
        public bool IsCancelled { get; }
        public EventKind Kind { get; }
        public string? OwnershipTag { get; }

        public static EventKind ParseKind(string? type)
        {
            switch ((type ?? string.Empty).Trim().ToLowerInvariant())
            {
                case "singleinstance":
                    return EventKind.SingleInstance;
                case "occurrence":
                    return EventKind.Occurrence;
                case "exception":
                    return EventKind.Exception;
                case "seriesmaster":
                    return EventKind.SeriesMaster;
                default:
                    return EventKind.Unknown;
            }
        }
    }
}
