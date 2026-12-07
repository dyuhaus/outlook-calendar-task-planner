using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace TaskPlanner.Core.Graph
{
    /// <summary>
    /// Builds and checks Microsoft Graph request URLs. Controls C3 (primary calendar paths only) and
    /// C6 (calendar reads ask only for times and status) are enforced here.
    /// </summary>
    public static class GraphRequests
    {
        public const string Host = "graph.microsoft.com";
        public const string BaseUrl = "https://graph.microsoft.com/v1.0";

        private const string CalendarPath = "/v1.0/me/calendar";

        /// <summary>Exactly the fields SPEC section 7, call 2 allows. The subject is for display only (C6, SPEC 0.8).</summary>
        public static readonly IReadOnlyList<string> CalendarViewSelect = new[] { "id", "start", "end", "showAs", "isAllDay", "isCancelled", "type", "subject" };

        /// <summary>Content of other people's meetings beyond the title. Never requested.</summary>
        public static readonly IReadOnlyList<string> ForbiddenFields = new[]
        {
            "body", "bodyPreview", "uniqueBody", "attendees", "location", "locations", "organizer", "onlineMeeting", "onlineMeetingUrl",
        };

        private static readonly Regex TokenSplit = new Regex("[^A-Za-z0-9_]+", RegexOptions.CultureInvariant);

        /// <summary>SPEC section 7, call 1.</summary>
        public static string PrimaryCalendar() => BaseUrl + "/me/calendar?$select=id,name,owner";

        /// <summary>SPEC section 7, call 2. Bounded range, restricted $select, optional ownership tag.</summary>
        public static string CalendarView(DateTime startUtc, DateTime endUtc, bool includeOwnershipTag, int pageSize)
        {
            if (startUtc.Kind != DateTimeKind.Utc || endUtc.Kind != DateTimeKind.Utc)
            {
                throw new ArgumentException("The read window must be given in UTC.");
            }

            if (endUtc <= startUtc)
            {
                throw new ArgumentException("The read window must end after it starts.");
            }

            if (pageSize < 1 || pageSize > 1000)
            {
                throw new ArgumentOutOfRangeException(nameof(pageSize));
            }

            var url = BaseUrl + "/me/calendar/calendarView"
                + "?startDateTime=" + Iso(startUtc)
                + "&endDateTime=" + Iso(endUtc)
                + "&$select=" + string.Join(",", CalendarViewSelect)
                + "&$top=" + pageSize.ToString(CultureInfo.InvariantCulture);
            if (includeOwnershipTag)
            {
                url += "&$expand=" + Uri.EscapeDataString("singleValueExtendedProperties($filter=id eq '" + OwnershipTag.PropertyId + "')");
            }

            return url;
        }

        /// <summary>SPEC section 7, call 3: one of the app's own events, re-read right before a change. Only here may attendees be asked for.</summary>
        public static string EventReRead(string eventId) =>
            Event(eventId) + "?$select=id,start,end,attendees&$expand=" + Uri.EscapeDataString("singleValueExtendedProperties($filter=id eq '" + OwnershipTag.PropertyId + "')");

        /// <summary>
        /// SPEC section 7, call 7 (v0.3.3, owner decision 2026-12-07): the primary calendar's events carrying one block's
        /// ownership tag, looked for right before that block is created (C5). Read-only; asks for times and the tag only.
        /// </summary>
        public static string TagLookup(string blockId)
        {
            if (string.IsNullOrWhiteSpace(blockId))
            {
                throw new ArgumentException("A block ID is required.", nameof(blockId));
            }

            var value = ("v1|" + blockId).Replace("'", "''");
            var filter = "singleValueExtendedProperties/any(ep: ep/id eq '" + OwnershipTag.PropertyId + "' and ep/value eq '" + value + "')";
            return Events() + "?$filter=" + Uri.EscapeDataString(filter)
                + "&$select=id,start,end,isCancelled"
                + "&$expand=" + Uri.EscapeDataString("singleValueExtendedProperties($filter=id eq '" + OwnershipTag.PropertyId + "')")
                + "&$top=10";
        }

        /// <summary>True only for a URL built by <see cref="TagLookup"/>: the writer's guard lets this collection GET through (SPEC section 7, call 7).</summary>
        public static bool IsTagLookup(string? url)
        {
            if (!IsAllowedRequestUrl(url, out _) || !Uri.TryCreate(url, UriKind.Absolute, out var uri)
                || !string.Equals(uri.AbsolutePath, CalendarPath + "/events", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            const string Start = "singleValueExtendedProperties/any(ep: ep/id eq '" + OwnershipTag.PropertyId + "' and ep/value eq 'v1|";
            foreach (var pair in uri.Query.TrimStart('?').Split(new[] { '&' }, StringSplitOptions.RemoveEmptyEntries))
            {
                var eq = pair.IndexOf('=');
                if (eq > 0 && Uri.UnescapeDataString(pair.Substring(0, eq)) == "$filter")
                {
                    var filter = Uri.UnescapeDataString(pair.Substring(eq + 1));
                    if (!filter.StartsWith(Start, StringComparison.Ordinal) || !filter.EndsWith("')", StringComparison.Ordinal))
                    {
                        return false;
                    }

                    var block = filter.Substring(Start.Length, filter.Length - Start.Length - 2).Replace("''", "'");
                    return block.Length > 0 && string.Equals(TagLookup(block), uri.AbsoluteUri, StringComparison.Ordinal);
                }
            }

            return false;
        }

        /// <summary>SPEC section 7, call 4.</summary>
        public static string Events() => BaseUrl + "/me/calendar/events";

        /// <summary>SPEC section 7, calls 5 and 6.</summary>
        public static string Event(string eventId)
        {
            if (string.IsNullOrWhiteSpace(eventId))
            {
                throw new ArgumentException("An event ID is required.", nameof(eventId));
            }

            return Events() + "/" + Uri.EscapeDataString(eventId);
        }

        /// <summary>
        /// True only for https://graph.microsoft.com/v1.0/me/calendar, .../calendarView, .../events and .../events/{id}
        /// whose $select and $expand name no forbidden field.
        /// </summary>
        public static bool IsAllowedRequestUrl(string? url, out string reason)
        {
            reason = string.Empty;
            if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url, UriKind.Absolute, out var uri))
            {
                reason = "not an absolute URL";
                return false;
            }

            if (uri.Scheme != Uri.UriSchemeHttps)
            {
                reason = "not https";
                return false;
            }

            if (!string.Equals(uri.Host, Host, StringComparison.OrdinalIgnoreCase) || !uri.IsDefaultPort || !string.IsNullOrEmpty(uri.UserInfo))
            {
                reason = "not graph.microsoft.com";
                return false;
            }

            if (!IsAllowedPath(uri.AbsolutePath, out var singleEvent))
            {
                reason = "C3: outside /me/calendar";
                return false;
            }

            foreach (var pair in uri.Query.TrimStart('?').Split(new[] { '&' }, StringSplitOptions.RemoveEmptyEntries))
            {
                var eq = pair.IndexOf('=');
                var key = Uri.UnescapeDataString(eq < 0 ? pair : pair.Substring(0, eq)).TrimStart('$').ToLowerInvariant();
                if (key != "select" && key != "expand")
                {
                    continue;
                }

                var value = eq < 0 ? string.Empty : Uri.UnescapeDataString(pair.Substring(eq + 1).Replace('+', ' '));
                foreach (var token in TokenSplit.Split(value))
                {
                    // C6 (SPEC 0.11): attendees only on the re-read of a single event, to see whether it has any (C2).
                    if (singleEvent && key == "select" && string.Equals(token, "attendees", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    if (ForbiddenFields.Any(f => string.Equals(f, token, StringComparison.OrdinalIgnoreCase)))
                    {
                        reason = "C6: requests forbidden field " + token;
                        return false;
                    }
                }
            }

            return true;
        }

        /// <summary>Path for logs, with the query removed and IDs replaced by {id}.</summary>
        public static string EndpointPattern(string url)
        {
            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || !string.Equals(uri.Host, Host, StringComparison.OrdinalIgnoreCase))
            {
                return "(other)";
            }

            var path = uri.AbsolutePath;
            if (path.StartsWith("/v1.0/", StringComparison.OrdinalIgnoreCase))
            {
                path = path.Substring("/v1.0".Length);
            }

            var segments = path.Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries);
            for (var i = 0; i < segments.Length; i++)
            {
                var previous = i > 0 ? segments[i - 1].ToLowerInvariant() : string.Empty;
                if (previous == "events" || previous == "calendars" || previous == "users" || segments[i].Length > 40)
                {
                    segments[i] = "{id}";
                }
            }

            return "/" + string.Join("/", segments);
        }

        /// <summary>Checks the still-escaped path segment by segment, so an event ID holding an escaped "/" stays one segment.</summary>
        private static bool IsAllowedPath(string escapedPath, out bool singleEvent)
        {
            singleEvent = false;
            if (string.Equals(escapedPath, CalendarPath, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            if (!escapedPath.StartsWith(CalendarPath + "/", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            var rest = escapedPath.Substring(CalendarPath.Length + 1).Split('/');
            if (rest.Length == 1)
            {
                return string.Equals(rest[0], "calendarView", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(rest[0], "events", StringComparison.OrdinalIgnoreCase);
            }

            singleEvent = rest.Length == 2 && string.Equals(rest[0], "events", StringComparison.OrdinalIgnoreCase) && Uri.UnescapeDataString(rest[1]).Trim().Length > 0;
            return singleEvent;
        }

        private static string Iso(DateTime utc) => utc.ToString("yyyy-MM-dd'T'HH:mm:ss.fffffff'Z'", CultureInfo.InvariantCulture);
    }
}
