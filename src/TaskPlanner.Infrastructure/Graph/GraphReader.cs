using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using TaskPlanner.Core.Calendar;
using TaskPlanner.Core.Graph;
using TaskPlanner.Infrastructure.Logging;

namespace TaskPlanner.Infrastructure.Graph
{
    /// <summary>Returns a Graph access token. Called before each request; MSAL serves it from memory when still valid.</summary>
    public delegate Task<string> AccessTokenProvider(CancellationToken cancellationToken);

    public interface IDelay
    {
        Task Delay(TimeSpan duration, CancellationToken cancellationToken);
    }

    public sealed class TaskDelay : IDelay
    {
        public Task Delay(TimeSpan duration, CancellationToken cancellationToken) => Task.Delay(duration, cancellationToken);
    }

    public sealed class GraphReaderOptions
    {
        public int PageSize { get; set; } = 100;
        public int MaxPages { get; set; } = 100;
        public int MaxAttempts { get; set; } = 3;
        public TimeSpan MaxRetryAfter { get; set; } = TimeSpan.FromSeconds(60);
        public TimeSpan RequestTimeout { get; set; } = TimeSpan.FromSeconds(60);
    }

    public enum ReadOutcome
    {
        Complete,
        Failed,
        AuthRequired,
    }

    public sealed class CalendarReadResult
    {
        public ReadOutcome Outcome { get; set; }

        /// <summary>Empty unless <see cref="Outcome"/> is Complete: a failed or partial read is never used (control C4).</summary>
        public IReadOnlyList<CalendarEvent> Events { get; set; } = Array.Empty<CalendarEvent>();

        public int Pages { get; set; }

        /// <summary>False when Graph refused the tag $expand and the events were read without it (M0 diagnostic only).</summary>
        public bool OwnershipTagsRead { get; set; }

        /// <summary>
        /// Meeting titles by event ID, for display only (C6 as revised in SPEC 0.8). Kept apart from <see cref="Events"/>
        /// so the scheduler never sees them. Never logged, stored or exported. Empty unless the read is complete.
        /// </summary>
        public IReadOnlyDictionary<string, string> Titles { get; set; } = new Dictionary<string, string>();

        public string? FailureReason { get; set; }
        public int? StatusCode { get; set; }
        public string? RequestId { get; set; }

        /// <summary>Basis for writes from M1 on: only a complete read that includes ownership tags (controls C1, C4).</summary>
        public bool AllowsWrites => Outcome == ReadOutcome.Complete && OwnershipTagsRead;
    }

    public sealed class PrimaryCalendarResult
    {
        public ReadOutcome Outcome { get; set; }
        public string? CalendarId { get; set; }
        public string? Name { get; set; }

        /// <summary>Shown on screen to confirm the account; never logged.</summary>
        public string? OwnerAddress { get; set; }

        public string? FailureReason { get; set; }
        public int? StatusCode { get; set; }
        public string? RequestId { get; set; }
    }

    /// <summary>
    /// The read-only part of the Graph client (SPEC section 7, calls 1 and 2). Every request is a GET to
    /// https://graph.microsoft.com/v1.0/me/calendar..., checked before the token is attached, and goes through
    /// <see cref="ReadOnlyGuardHandler"/>. Response bodies are parsed for the allowed fields only and never logged.
    /// </summary>
    public sealed class GraphReader : IDisposable
    {
        private const string Component = "Graph";
        private static readonly Regex SafeErrorCode = new Regex("^[A-Za-z][A-Za-z0-9_.]{0,63}$", RegexOptions.CultureInvariant);

        private readonly HttpClient _http;
        private readonly AccessTokenProvider _tokens;
        private readonly ILog _log;
        private readonly IDelay _delay;
        private readonly GraphReaderOptions _options;

        public GraphReader(HttpMessageHandler transport, AccessTokenProvider tokens, ILog log, IDelay? delay = null, GraphReaderOptions? options = null)
        {
            if (transport == null)
            {
                throw new ArgumentNullException(nameof(transport));
            }

            _tokens = tokens ?? throw new ArgumentNullException(nameof(tokens));
            _log = log ?? throw new ArgumentNullException(nameof(log));
            _delay = delay ?? new TaskDelay();
            _options = options ?? new GraphReaderOptions();
            _http = new HttpClient(new ReadOnlyGuardHandler(transport, log), true) { Timeout = _options.RequestTimeout };
        }

        public string? LastRequestId { get; private set; }

        public async Task<PrimaryCalendarResult> GetPrimaryCalendarAsync(CancellationToken cancellationToken)
        {
            var response = await GetAsync(GraphRequests.PrimaryCalendar(), cancellationToken).ConfigureAwait(false);
            var result = new PrimaryCalendarResult
            {
                Outcome = response.Outcome,
                StatusCode = response.StatusCode,
                RequestId = response.RequestId,
                FailureReason = response.Reason,
            };
            if (response.Outcome != ReadOutcome.Complete)
            {
                return result;
            }

            try
            {
                using (var doc = JsonDocument.Parse(response.Body))
                {
                    var root = doc.RootElement;
                    var id = GetString(root, "id");
                    if (string.IsNullOrEmpty(id))
                    {
                        return Fail(result, "calendar has no id");
                    }

                    result.CalendarId = id;
                    result.Name = GetString(root, "name");
                    if (root.TryGetProperty("owner", out var owner) && owner.ValueKind == JsonValueKind.Object)
                    {
                        result.OwnerAddress = GetString(owner, "address");
                    }
                }
            }
            catch (JsonException)
            {
                return Fail(result, "unreadable calendar response");
            }

            _log.Info(Component, "graph.calendar-read", LogField.Of("requestId", result.RequestId));
            return result;
        }

        /// <summary>
        /// Reads every page of the calendar view. Any failed or unreadable page fails the whole read (control C4).
        /// If Graph refuses the ownership-tag $expand on the first page, the read is repeated without it and flagged.
        /// </summary>
        public async Task<CalendarReadResult> ReadCalendarViewAsync(DateTime startUtc, DateTime endUtc, CancellationToken cancellationToken)
        {
            var result = await ReadAllPagesAsync(startUtc, endUtc, true, cancellationToken).ConfigureAwait(false);
            if (result.Outcome == ReadOutcome.Failed && result.StatusCode == 400 && result.Pages == 0)
            {
                _log.Warn(Component, "graph.tag-expand-refused", LogField.Of("requestId", result.RequestId), LogField.Of("effect", "read repeated without ownership tags; writes would be blocked"));
                result = await ReadAllPagesAsync(startUtc, endUtc, false, cancellationToken).ConfigureAwait(false);
            }

            return result;
        }

        public void Dispose() => _http.Dispose();

        private async Task<CalendarReadResult> ReadAllPagesAsync(DateTime startUtc, DateTime endUtc, bool includeTag, CancellationToken cancellationToken)
        {
            string? url = GraphRequests.CalendarView(startUtc, endUtc, includeTag, _options.PageSize);
            var events = new List<CalendarEvent>();
            var titles = new Dictionary<string, string>(StringComparer.Ordinal);
            var pages = 0;
            string? lastRequestId = null;
            while (url != null)
            {
                if (pages >= _options.MaxPages)
                {
                    return ReadFailed("more than " + _options.MaxPages + " pages", pages, null, lastRequestId);
                }

                var response = await GetAsync(url, cancellationToken).ConfigureAwait(false);
                lastRequestId = response.RequestId ?? lastRequestId;
                if (response.Outcome != ReadOutcome.Complete)
                {
                    var failed = ReadFailed(response.Reason ?? "request failed", pages, response.StatusCode, lastRequestId);
                    failed.Outcome = response.Outcome;
                    return failed;
                }

                pages++;
                if (!TryParsePage(response.Body, events, titles, out var next, out var error))
                {
                    return ReadFailed("unreadable page: " + error, pages, response.StatusCode, lastRequestId);
                }

                if (next != null && !GraphRequests.IsAllowedRequestUrl(next, out var reason))
                {
                    _log.Warn("Safety", "safety.refused", LogField.Of("rule", reason.StartsWith("C6", StringComparison.Ordinal) ? "C6" : "C3"), LogField.Of("what", "nextLink"), LogField.Of("reason", reason));
                    return ReadFailed("next page link refused: " + reason, pages, null, lastRequestId);
                }

                url = next;
            }

            _log.Info(Component, "graph.read-complete", LogField.Of("events", events.Count), LogField.Of("pages", pages), LogField.Of("tags", includeTag));
            return new CalendarReadResult
            {
                Outcome = ReadOutcome.Complete,
                Events = events,
                Titles = titles,
                Pages = pages,
                OwnershipTagsRead = includeTag,
                RequestId = lastRequestId,
            };
        }

        /// <summary>
        /// Reads one event by its ID (SPEC section 7, call 3 shape), to confirm what a calendar read could not show: an app
        /// event missing from the read was either deleted or moved outside the window. Read-only, like every reader call.
        /// </summary>
        public async Task<Core.Safety.LiveRead> ReadEventAsync(string eventId, CancellationToken cancellationToken)
        {
            var response = await GetAsync(GraphRequests.EventReRead(eventId), cancellationToken).ConfigureAwait(false);
            if (response.Outcome == ReadOutcome.Complete)
            {
                var live = GraphWriter.ParseLiveEvent(response.Body, eventId);
                return live == null ? Core.Safety.LiveRead.Of(Core.Safety.ReReadStatus.Failed) : Core.Safety.LiveRead.Found(live);
            }

            if (response.Outcome == ReadOutcome.AuthRequired)
            {
                return Core.Safety.LiveRead.Of(Core.Safety.ReReadStatus.AuthFailed);
            }

            return Core.Safety.LiveRead.Of(response.StatusCode == 404 ? Core.Safety.ReReadStatus.NotFound : Core.Safety.ReReadStatus.Failed);
        }

        private CalendarReadResult ReadFailed(string reason, int pages, int? status, string? requestId)
        {
            _log.Warn(Component, "graph.read-failed", LogField.Of("reason", reason), LogField.Of("pages", pages), LogField.Of("status", status), LogField.Of("requestId", requestId));
            return new CalendarReadResult { Outcome = ReadOutcome.Failed, FailureReason = reason, Pages = pages, StatusCode = status, RequestId = requestId };
        }

        private static PrimaryCalendarResult Fail(PrimaryCalendarResult r, string reason)
        {
            r.Outcome = ReadOutcome.Failed;
            r.FailureReason = reason;
            r.CalendarId = null;
            return r;
        }

        /// <summary>
        /// The automated test run's read diagnostic only: one GET, checked like every read (C3, C6) and sent through the
        /// read-only guard. The answer goes back to the caller to be reduced to counts; it is never logged.
        /// </summary>
        public async Task<(ReadOutcome Outcome, int? Status, string Body)> DiagnosticGetAsync(string url, bool immutableIds, CancellationToken cancellationToken)
        {
            var r = await GetAsync(url, cancellationToken, immutableIds).ConfigureAwait(false);
            return (r.Outcome, r.StatusCode, r.Body);
        }

        private async Task<GetResult> GetAsync(string url, CancellationToken cancellationToken, bool immutableIds = true)
        {
            if (!GraphRequests.IsAllowedRequestUrl(url, out var refusal))
            {
                _log.Warn("Safety", "safety.refused", LogField.Of("rule", refusal.StartsWith("C6", StringComparison.Ordinal) ? "C6" : "C3"), LogField.Of("reason", refusal));
                return GetResult.Failed("refused: " + refusal, null, null);
            }

            var endpoint = GraphRequests.EndpointPattern(url);
            for (var attempt = 1; ; attempt++)
            {
                string token;
                try
                {
                    token = await _tokens(cancellationToken).ConfigureAwait(false);
                }
                catch (AuthenticationRequiredException)
                {
                    _log.Warn(Component, "graph.sign-in-needed", LogField.Of("endpoint", endpoint));
                    return new GetResult { Outcome = ReadOutcome.AuthRequired, Reason = "sign-in needed" };
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    _log.Exception(LogLevel.Warn, Component, "graph.token-failed", ex, LogField.Of("endpoint", endpoint));
                    return GetResult.Failed("could not get a token", null, null);
                }

                var clientRequestId = Guid.NewGuid().ToString("D");
                var stopwatch = Stopwatch.StartNew();
                HttpResponseMessage response;
                try
                {
                    using (var request = new HttpRequestMessage(HttpMethod.Get, url))
                    {
                        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                        if (immutableIds)
                        {
                            request.Headers.TryAddWithoutValidation("Prefer", "IdType=\"ImmutableId\"");
                        }

                        request.Headers.TryAddWithoutValidation("Prefer", "outlook.timezone=\"UTC\"");
                        request.Headers.TryAddWithoutValidation("client-request-id", clientRequestId);
                        request.Headers.TryAddWithoutValidation("return-client-request-id", "true");
                        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
                        response = await _http.SendAsync(request, HttpCompletionOption.ResponseContentRead, cancellationToken).ConfigureAwait(false);
                    }
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex) when (ex is HttpRequestException || ex is OperationCanceledException || ex is System.IO.IOException)
                {
                    _log.Warn(Component, "graph.call", LogField.Of("method", "GET"), LogField.Of("endpoint", endpoint), LogField.Of("status", "network"),
                        LogField.Of("error", ex.GetType().Name), LogField.Of("ms", stopwatch.Elapsed), LogField.Of("attempt", attempt), LogField.Of("clientRequestId", clientRequestId));
                    if (attempt >= _options.MaxAttempts)
                    {
                        return GetResult.Failed("network error", null, null);
                    }

                    await _delay.Delay(Backoff(attempt), cancellationToken).ConfigureAwait(false);
                    continue;
                }

                using (response)
                {
                    var status = (int)response.StatusCode;
                    var requestId = Header(response, "request-id");
                    LastRequestId = requestId ?? LastRequestId;
                    string body = response.Content == null ? string.Empty : await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                    var level = response.IsSuccessStatusCode ? LogLevel.Info : LogLevel.Warn;
                    _log.Write(level, Component, "graph.call",
                        LogField.Of("method", "GET"),
                        LogField.Of("endpoint", endpoint),
                        LogField.Of("status", status),
                        LogField.Of("ms", stopwatch.Elapsed),
                        LogField.Of("attempt", attempt),
                        LogField.Of("requestId", requestId),
                        LogField.Of("clientRequestId", Header(response, "client-request-id") ?? clientRequestId),
                        LogField.Of("error", response.IsSuccessStatusCode ? null : ErrorCode(body)));

                    if (response.IsSuccessStatusCode)
                    {
                        return new GetResult { Outcome = ReadOutcome.Complete, Body = body, StatusCode = status, RequestId = requestId };
                    }

                    if (response.StatusCode == HttpStatusCode.Unauthorized || response.StatusCode == HttpStatusCode.Forbidden)
                    {
                        _log.Warn("Safety", "safety.stop", LogField.Of("rule", "C11"), LogField.Of("status", status), LogField.Of("requestId", requestId));
                        return new GetResult { Outcome = ReadOutcome.AuthRequired, StatusCode = status, RequestId = requestId, Reason = "HTTP " + status };
                    }

                    if ((status == 429 || status == 503) && attempt < _options.MaxAttempts)
                    {
                        await _delay.Delay(RetryWait(response, attempt), cancellationToken).ConfigureAwait(false);
                        continue;
                    }

                    return GetResult.Failed("HTTP " + status, status, requestId);
                }
            }
        }

        private TimeSpan Backoff(int attempt)
        {
            var wait = TimeSpan.FromSeconds(Math.Pow(2, attempt));
            return wait > _options.MaxRetryAfter ? _options.MaxRetryAfter : wait;
        }

        private TimeSpan RetryWait(HttpResponseMessage response, int attempt)
        {
            TimeSpan? wait = null;
            var retryAfter = response.Headers.RetryAfter;
            if (retryAfter?.Delta != null)
            {
                wait = retryAfter.Delta.Value;
            }
            else if (retryAfter?.Date != null)
            {
                wait = retryAfter.Date.Value - DateTimeOffset.UtcNow;
            }

            if (wait == null || wait.Value <= TimeSpan.Zero)
            {
                return Backoff(attempt);
            }

            return wait.Value > _options.MaxRetryAfter ? _options.MaxRetryAfter : wait.Value;
        }

        private static string? Header(HttpResponseMessage response, string name) =>
            response.Headers.TryGetValues(name, out var values) ? values.FirstOrDefault() : null;

        /// <summary>Graph's error.code only when it looks like a code (e.g. ErrorAccessDenied). The message is never logged.</summary>
        private static string? ErrorCode(string body)
        {
            try
            {
                using (var doc = JsonDocument.Parse(body))
                {
                    if (doc.RootElement.ValueKind == JsonValueKind.Object
                        && doc.RootElement.TryGetProperty("error", out var error)
                        && error.ValueKind == JsonValueKind.Object)
                    {
                        var code = GetString(error, "code");
                        return code != null && SafeErrorCode.IsMatch(code) ? code : "(unrecognised)";
                    }
                }
            }
            catch (JsonException)
            {
            }

            return null;
        }

        private static bool TryParsePage(string body, List<CalendarEvent> events, Dictionary<string, string> titles, out string? next, out string error)
        {
            next = null;
            error = string.Empty;
            var parsed = new List<CalendarEvent>();
            var parsedTitles = new List<KeyValuePair<string, string>>();
            try
            {
                using (var doc = JsonDocument.Parse(body))
                {
                    var root = doc.RootElement;
                    if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("value", out var value) || value.ValueKind != JsonValueKind.Array)
                    {
                        error = "no value array";
                        return false;
                    }

                    foreach (var item in value.EnumerateArray())
                    {
                        if (!TryParseEvent(item, out var ev, out error))
                        {
                            return false;
                        }

                        parsed.Add(ev!);
                        var subject = GetString(item, "subject");
                        if (!string.IsNullOrEmpty(subject))
                        {
                            parsedTitles.Add(new KeyValuePair<string, string>(ev!.Id, subject!));
                        }
                    }

                    if (root.TryGetProperty("@odata.nextLink", out var link))
                    {
                        if (link.ValueKind != JsonValueKind.String)
                        {
                            error = "bad nextLink";
                            return false;
                        }

                        next = link.GetString();
                    }
                }
            }
            catch (JsonException)
            {
                error = "invalid JSON";
                return false;
            }

            events.AddRange(parsed);
            foreach (var kv in parsedTitles)
            {
                titles[kv.Key] = kv.Value;
            }

            return true;
        }

        private static bool TryParseEvent(JsonElement item, out CalendarEvent? ev, out string error)
        {
            ev = null;
            error = string.Empty;
            if (item.ValueKind != JsonValueKind.Object)
            {
                error = "event is not an object";
                return false;
            }

            var id = GetString(item, "id");
            if (string.IsNullOrEmpty(id))
            {
                error = "event without id";
                return false;
            }

            if (!TryParseUtc(item, "start", out var start) || !TryParseUtc(item, "end", out var end))
            {
                error = "event time missing or not UTC";
                return false;
            }

            string? tag = null;
            if (item.TryGetProperty("singleValueExtendedProperties", out var props) && props.ValueKind == JsonValueKind.Array)
            {
                foreach (var p in props.EnumerateArray())
                {
                    if (p.ValueKind == JsonValueKind.Object && string.Equals(GetString(p, "id"), OwnershipTag.PropertyId, StringComparison.OrdinalIgnoreCase))
                    {
                        tag = GetString(p, "value");
                    }
                }
            }

            try
            {
                ev = new CalendarEvent(id!, start, end, FreeBusy.Parse(GetString(item, "showAs")), GetBool(item, "isAllDay"), GetBool(item, "isCancelled"),
                    CalendarEvent.ParseKind(GetString(item, "type")), tag);
                return true;
            }
            catch (ArgumentException)
            {
                error = "invalid event times";
                return false;
            }
        }

        private static bool TryParseUtc(JsonElement item, string name, out DateTime utc)
        {
            utc = default;
            if (!item.TryGetProperty(name, out var dtz) || dtz.ValueKind != JsonValueKind.Object)
            {
                return false;
            }

            var zone = GetString(dtz, "timeZone");
            if (!string.Equals(zone, "UTC", StringComparison.OrdinalIgnoreCase) && !string.Equals(zone, "Etc/UTC", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            return DateTime.TryParse(GetString(dtz, "dateTime"), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out utc)
                && utc.Kind == DateTimeKind.Utc;
        }

        private static string? GetString(JsonElement obj, string name) =>
            obj.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

        private static bool GetBool(JsonElement obj, string name) =>
            obj.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;

        private sealed class GetResult
        {
            public ReadOutcome Outcome { get; set; }
            public string Body { get; set; } = string.Empty;
            public int? StatusCode { get; set; }
            public string? RequestId { get; set; }
            public string? Reason { get; set; }

            public static GetResult Failed(string reason, int? status, string? requestId) =>
                new GetResult { Outcome = ReadOutcome.Failed, Reason = reason, StatusCode = status, RequestId = requestId };
        }
    }
}
