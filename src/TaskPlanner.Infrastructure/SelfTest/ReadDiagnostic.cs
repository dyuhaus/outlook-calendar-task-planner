using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.Json;
using TaskPlanner.Core.Graph;

namespace TaskPlanner.Infrastructure.SelfTest
{
    /// <summary>One read-only way of asking Graph for the write-test event, to learn which ones return its ownership tag.</summary>
    public sealed class ReadVariant
    {
        public ReadVariant(string id, string name, string url, bool immutableIds)
        {
            Id = id;
            Name = name;
            Url = url;
            ImmutableIds = immutableIds;
        }

        public string Id { get; }
        public string Name { get; }
        public string Url { get; }

        /// <summary>Whether the request carries Prefer: IdType="ImmutableId", as every production read does.</summary>
        public bool ImmutableIds { get; }
    }

    public sealed class VariantAnswer
    {
        public int Events { get; set; }
        public int EventsWithAnyTag { get; set; }

        /// <summary>An event in the answer carries exactly the write-test block's tag.</summary>
        public bool TestTagFound { get; set; }
        public bool MorePages { get; set; }
        public bool Readable { get; set; }
    }

    /// <summary>
    /// The read diagnostic of the automated test run (Gate 3 log review, 2026-12-07: the calendar view returns the app's
    /// events without their tag). Only GETs on /me/calendar paths, each checked by <see cref="GraphRequests.IsAllowedRequestUrl"/>,
    /// asking for times and the tag only. Answers are reduced to counts here and never logged.
    /// </summary>
    public static class ReadDiagnostic
    {
        private static string Tag => Uri.EscapeDataString("singleValueExtendedProperties($filter=id eq '" + OwnershipTag.PropertyId + "')");

        public static IReadOnlyList<ReadVariant> Variants(DateTime startUtc, DateTime endUtc, string blockId, string eventId)
        {
            var view = GraphRequests.BaseUrl + "/me/calendar/calendarView?startDateTime=" + Iso(startUtc) + "&endDateTime=" + Iso(endUtc);
            var range = Uri.EscapeDataString("start/dateTime ge '" + Local(startUtc) + "' and start/dateTime lt '" + Local(endUtc) + "'");
            return new[]
            {
                new ReadVariant("D1", "Calendar view as the app reads it (call 2)", GraphRequests.CalendarView(startUtc, endUtc, true, 100), true),
                new ReadVariant("D2", "Calendar view, $select=id only, with the tag", view + "&$select=id&$expand=" + Tag + "&$top=100", true),
                new ReadVariant("D3", "Calendar view as the app reads it, without immutable IDs", GraphRequests.CalendarView(startUtc, endUtc, true, 100), false),
                new ReadVariant("D4", "Calendar view, $expand before $select", view + "&$expand=" + Tag + "&$select=id,start,end&$top=100", true),
                new ReadVariant("D5", "Events list filtered by start time, with the tag", GraphRequests.Events() + "?$filter=" + range + "&$select=id,start,end&$expand=" + Tag + "&$top=100", true),
                new ReadVariant("D6", "Look for the tag (call 7, new in v0.3.3)", GraphRequests.TagLookup(blockId), true),
                new ReadVariant("D7", "Event by its ID (call 3, the re-read)", GraphRequests.EventReRead(eventId), true),
            };
        }

        /// <summary>Reduces an answer (a "value" array, or one event) to counts. The body is never kept or logged.</summary>
        public static VariantAnswer Analyse(string body, string blockId)
        {
            var answer = new VariantAnswer();
            var wanted = "v1|" + blockId;
            try
            {
                using (var doc = JsonDocument.Parse(body))
                {
                    var root = doc.RootElement;
                    if (root.ValueKind != JsonValueKind.Object)
                    {
                        return answer;
                    }

                    if (root.TryGetProperty("value", out var value) && value.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var item in value.EnumerateArray())
                        {
                            Count(item, wanted, answer);
                        }

                        answer.MorePages = root.TryGetProperty("@odata.nextLink", out _);
                    }
                    else if (root.TryGetProperty("id", out _))
                    {
                        Count(root, wanted, answer);
                    }
                    else
                    {
                        return answer;
                    }

                    answer.Readable = true;
                }
            }
            catch (JsonException)
            {
            }

            return answer;
        }

        private static void Count(JsonElement item, string wanted, VariantAnswer answer)
        {
            answer.Events++;
            if (!item.TryGetProperty("singleValueExtendedProperties", out var props) || props.ValueKind != JsonValueKind.Array)
            {
                return;
            }

            var any = false;
            foreach (var p in props.EnumerateArray())
            {
                if (p.ValueKind == JsonValueKind.Object && p.TryGetProperty("id", out var id) && id.ValueKind == JsonValueKind.String
                    && string.Equals(id.GetString(), OwnershipTag.PropertyId, StringComparison.OrdinalIgnoreCase))
                {
                    any = true;
                    if (p.TryGetProperty("value", out var v) && v.ValueKind == JsonValueKind.String && v.GetString() == wanted)
                    {
                        answer.TestTagFound = true;
                    }
                }
            }

            if (any)
            {
                answer.EventsWithAnyTag++;
            }
        }

        private static string Iso(DateTime utc) => utc.ToString("yyyy-MM-dd'T'HH:mm:ss.fffffff'Z'", CultureInfo.InvariantCulture);

        /// <summary>The events list compares start/dateTime in the Prefer time zone (UTC), without a zone suffix.</summary>
        private static string Local(DateTime utc) => utc.ToString("yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture);
    }
}
