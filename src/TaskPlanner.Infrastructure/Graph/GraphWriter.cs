using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using TaskPlanner.Core.Graph;
using TaskPlanner.Core.Planning;
using TaskPlanner.Core.Safety;
using TaskPlanner.Infrastructure.Logging;

namespace TaskPlanner.Infrastructure.Graph
{
    public enum ReReadOutcome
    {
        Found,
        NotFound,
        AuthRequired,
        Failed,
    }

    public sealed class ReReadResult
    {
        public ReReadOutcome Outcome { get; set; }
        public LiveEvent? Event { get; set; }
        public string? RequestId { get; set; }
    }

    /// <summary>
    /// SPEC section 7, calls 3 to 6: re-read, create, move and delete the app's own events. Every write carries the gate's
    /// permit and passes <see cref="WritePermitGuardHandler"/>. Creates use one fixed template: no attendees field, no online
    /// meeting, Private, reminder off. Task titles go to Graph as the subject and are never logged.
    /// </summary>
    public sealed class GraphWriter : Sync.IEventWriter, IDisposable
    {
        public const string Category = "Task Planner";
        public const string BodyText = "Planned by Task Planner. Move or delete it in Outlook and the app follows your change.";

        private const string Component = "Graph";
        private static readonly Regex SafeErrorCode = new Regex("^[A-Za-z][A-Za-z0-9_.]{0,63}$", RegexOptions.CultureInvariant);

        private readonly HttpClient _http;
        private readonly AccessTokenProvider _tokens;
        private readonly Func<string, string?> _taskTitle;
        private readonly ILog _log;
        private readonly IDelay _delay;
        private readonly GraphReaderOptions _options;

        public GraphWriter(HttpMessageHandler transport, AccessTokenProvider tokens, Func<string, string?> taskTitle, ILog log, IDelay? delay = null, GraphReaderOptions? options = null)
        {
            if (transport == null)
            {
                throw new ArgumentNullException(nameof(transport));
            }

            _tokens = tokens ?? throw new ArgumentNullException(nameof(tokens));
            _taskTitle = taskTitle ?? throw new ArgumentNullException(nameof(taskTitle));
            _log = log ?? throw new ArgumentNullException(nameof(log));
            _delay = delay ?? new TaskDelay();
            _options = options ?? new GraphReaderOptions();
            _http = new HttpClient(new WritePermitGuardHandler(transport, log), true) { Timeout = _options.RequestTimeout };
        }

        public string? LastRequestId { get; private set; }

        public async Task<ReReadResult> ReReadDetailedAsync(string eventId, CancellationToken cancellationToken)
        {
            var response = await SendAsync(HttpMethod.Get, GraphRequests.EventReRead(eventId), null, null, cancellationToken).ConfigureAwait(false);
            var result = new ReReadResult { RequestId = response.RequestId };
            switch (response.Kind)
            {
                case ResponseKind.Ok:
                    result.Event = ParseLiveEvent(response.Body, eventId);
                    result.Outcome = result.Event == null ? ReReadOutcome.Failed : ReReadOutcome.Found;
                    break;
                case ResponseKind.NotFound:
                    result.Outcome = ReReadOutcome.NotFound;
                    break;
                case ResponseKind.Auth:
                    result.Outcome = ReReadOutcome.AuthRequired;
                    break;
                default:
                    result.Outcome = ReReadOutcome.Failed;
                    break;
            }

            return result;
        }

        /// <summary>For the gate: found, not found (C3), 401/403 (C11) or failed (nothing is written).</summary>
        public async Task<LiveRead> ReReadAsync(string eventId, CancellationToken cancellationToken)
        {
            var r = await ReReadDetailedAsync(eventId, cancellationToken).ConfigureAwait(false);
            switch (r.Outcome)
            {
                case ReReadOutcome.Found:
                    return LiveRead.Found(r.Event!);
                case ReReadOutcome.NotFound:
                    return LiveRead.Of(ReReadStatus.NotFound);
                case ReReadOutcome.AuthRequired:
                    return LiveRead.Of(ReReadStatus.AuthFailed);
                default:
                    return LiveRead.Of(ReReadStatus.Failed);
            }
        }

        /// <summary>SPEC section 7, call 7: the events carrying one block's tag, right before it is created (C5). A GET: no permit.</summary>
        public async Task<TagLookup> LookUpTagAsync(string blockId, CancellationToken cancellationToken)
        {
            var response = await SendAsync(HttpMethod.Get, GraphRequests.TagLookup(blockId), null, null, cancellationToken).ConfigureAwait(false);
            switch (response.Kind)
            {
                case ResponseKind.Ok:
                    var events = ParseLiveEvents(response.Body);
                    if (events == null)
                    {
                        return TagLookup.Of(ReReadStatus.Failed);
                    }

                    _log.Info(Component, "graph.tag-lookup", LogField.Of("block", blockId), LogField.Of("found", events.Count));
                    return events.Count == 0 ? TagLookup.None() : TagLookup.Found(events);
                case ResponseKind.Auth:
                    return TagLookup.Of(ReReadStatus.AuthFailed);
                default:
                    return TagLookup.Of(ReReadStatus.Failed);
            }
        }

        /// <summary>A collection answer ("value" array) of events with id, start, end and the tag. Null when unreadable or paged (more than one page means more than 10 events with one tag: conclude nothing).</summary>
        internal static System.Collections.Generic.List<LiveEvent>? ParseLiveEvents(string body)
        {
            try
            {
                using (var doc = JsonDocument.Parse(body))
                {
                    var root = doc.RootElement;
                    if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("value", out var value) || value.ValueKind != JsonValueKind.Array
                        || root.TryGetProperty("@odata.nextLink", out _))
                    {
                        return null;
                    }

                    var list = new System.Collections.Generic.List<LiveEvent>();
                    foreach (var item in value.EnumerateArray())
                    {
                        if (item.ValueKind == JsonValueKind.Object && item.TryGetProperty("isCancelled", out var c) && c.ValueKind == JsonValueKind.True)
                        {
                            continue;
                        }

                        var live = ParseLiveEvent(item.GetRawText(), string.Empty);
                        if (live == null || string.IsNullOrEmpty(live.EventId))
                        {
                            return null;
                        }

                        list.Add(live);
                    }

                    return list;
                }
            }
            catch (JsonException)
            {
                return null;
            }
        }

        public async Task<WriteResult> CreateAsync(WritePermit permit, string ownershipTag, CancellationToken cancellationToken)
        {
            var isTest = string.Equals(permit.TaskId, WriteTest.TaskId, StringComparison.Ordinal);
            var isLunch = Lunch.IsLunchTaskId(permit.TaskId);
            var subject = isTest ? WriteTest.Subject : isLunch ? Lunch.Subject : (_taskTitle(permit.TaskId) ?? "Task Planner block");
            var body = Json(w =>
            {
                w.WriteString("subject", subject);
                w.WriteStartObject("body");
                w.WriteString("contentType", "text");
                w.WriteString("content", BodyText);
                w.WriteEndObject();
                WriteTime(w, "start", permit.StartUtc);
                WriteTime(w, "end", permit.EndUtc);
                w.WriteString("showAs", isTest ? "free" : isLunch ? "oof" : "busy"); // SPEC section 7, call 4
                w.WriteString("sensitivity", "private");
                w.WriteStartArray("categories");
                w.WriteStringValue(Category);
                w.WriteEndArray();
                w.WriteBoolean("isReminderOn", false);
                w.WriteString("transactionId", permit.BlockId); // C5: Graph drops a repeated create with the same ID
                w.WriteStartArray("singleValueExtendedProperties");
                w.WriteStartObject();
                w.WriteString("id", OwnershipTag.PropertyId);
                w.WriteString("value", ownershipTag);
                w.WriteEndObject();
                w.WriteEndArray();
            });
            var response = await SendAsync(HttpMethod.Post, GraphRequests.Events(), body, permit, cancellationToken).ConfigureAwait(false);
            if (response.Kind != ResponseKind.Ok)
            {
                return new WriteResult { Status = Status(response.Kind) };
            }

            var id = ReadId(response.Body);
            return string.IsNullOrEmpty(id) ? new WriteResult { Status = WriteStatus.Failed } : new WriteResult { Status = WriteStatus.Ok, EventId = id };
        }

        public async Task<WriteResult> MoveAsync(WritePermit permit, CancellationToken cancellationToken)
        {
            var body = Json(w =>
            {
                WriteTime(w, "start", permit.StartUtc);
                WriteTime(w, "end", permit.EndUtc);
            });
            var response = await SendAsync(new HttpMethod("PATCH"), GraphRequests.Event(permit.EventId!), body, permit, cancellationToken).ConfigureAwait(false);
            return new WriteResult { Status = Status(response.Kind), EventId = permit.EventId };
        }

        /// <summary>M3: the task was renamed; its future appointment gets the new title. PATCH carries the subject only.</summary>
        public async Task<WriteResult> RenameAsync(WritePermit permit, CancellationToken cancellationToken)
        {
            var title = _taskTitle(permit.TaskId);
            if (string.IsNullOrEmpty(title) || Lunch.IsLunchTaskId(permit.TaskId) || string.Equals(permit.TaskId, WriteTest.TaskId, StringComparison.Ordinal))
            {
                permit.Finish();
                return new WriteResult { Status = WriteStatus.Failed, EventId = permit.EventId };
            }

            var body = Json(w => w.WriteString("subject", title));
            var response = await SendAsync(new HttpMethod("PATCH"), GraphRequests.Event(permit.EventId!), body, permit, cancellationToken).ConfigureAwait(false);
            return new WriteResult { Status = Status(response.Kind), EventId = permit.EventId };
        }

        public async Task<WriteResult> DeleteAsync(WritePermit permit, CancellationToken cancellationToken)
        {
            var response = await SendAsync(HttpMethod.Delete, GraphRequests.Event(permit.EventId!), null, permit, cancellationToken).ConfigureAwait(false);
            return new WriteResult { Status = Status(response.Kind), EventId = permit.EventId };
        }

        public void Dispose() => _http.Dispose();

        private static WriteStatus Status(ResponseKind kind) =>
            kind == ResponseKind.Ok ? WriteStatus.Ok : kind == ResponseKind.Auth ? WriteStatus.AuthFailed : kind == ResponseKind.NotFound ? WriteStatus.NotFound : WriteStatus.Failed;

        private enum ResponseKind
        {
            Ok,
            NotFound,
            Auth,
            Failed,
        }

        private sealed class Response
        {
            public ResponseKind Kind;
            public string Body = string.Empty;
            public string? RequestId;
        }

        private async Task<Response> SendAsync(HttpMethod method, string url, string? json, WritePermit? permit, CancellationToken cancellationToken)
        {
            var endpoint = GraphRequests.EndpointPattern(url);
            try
            {
                if (!GraphRequests.IsAllowedRequestUrl(url, out var refusal))
                {
                    _log.Warn("Safety", "safety.refused", LogField.Of("rule", refusal.StartsWith("C6", StringComparison.Ordinal) ? "C6" : "C3"), LogField.Of("reason", refusal));
                    return new Response { Kind = ResponseKind.Failed };
                }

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
                        return new Response { Kind = ResponseKind.Auth };
                    }
                    catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                    {
                        throw;
                    }
                    catch (Exception ex)
                    {
                        _log.Exception(LogLevel.Warn, Component, "graph.token-failed", ex, LogField.Of("endpoint", endpoint));
                        return new Response { Kind = ResponseKind.Failed };
                    }

                    var clientRequestId = Guid.NewGuid().ToString("D");
                    var stopwatch = Stopwatch.StartNew();
                    HttpResponseMessage response;
                    try
                    {
                        using (var request = new HttpRequestMessage(method, url))
                        {
                            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                            request.Headers.TryAddWithoutValidation("Prefer", "IdType=\"ImmutableId\"");
                            request.Headers.TryAddWithoutValidation("Prefer", "outlook.timezone=\"UTC\"");
                            request.Headers.TryAddWithoutValidation("client-request-id", clientRequestId);
                            request.Headers.TryAddWithoutValidation("return-client-request-id", "true");
                            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
                            if (json != null)
                            {
                                request.Content = new StringContent(json, Encoding.UTF8, "application/json");
                            }

                            if (permit != null)
                            {
#pragma warning disable CS0618 // HttpRequestMessage.Properties: the .NET Framework 4.8 way to pass the permit to the guard
                                request.Properties[WritePermitGuardHandler.PermitProperty] = permit;
#pragma warning restore CS0618
                            }

                            response = await _http.SendAsync(request, HttpCompletionOption.ResponseContentRead, cancellationToken).ConfigureAwait(false);
                        }
                    }
                    catch (WriteBlockedException)
                    {
                        return new Response { Kind = ResponseKind.Failed };
                    }
                    catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                    {
                        throw;
                    }
                    catch (Exception ex) when (ex is HttpRequestException || ex is OperationCanceledException || ex is IOException)
                    {
                        _log.Warn(Component, "graph.call", LogField.Of("method", method.Method), LogField.Of("endpoint", endpoint), LogField.Of("status", "network"),
                            LogField.Of("error", ex.GetType().Name), LogField.Of("ms", stopwatch.Elapsed), LogField.Of("attempt", attempt),
                            LogField.Of("block", permit?.BlockId), LogField.Of("clientRequestId", clientRequestId));
                        if (attempt >= _options.MaxAttempts)
                        {
                            return new Response { Kind = ResponseKind.Failed };
                        }

                        await _delay.Delay(Backoff(attempt), cancellationToken).ConfigureAwait(false);
                        continue;
                    }

                    using (response)
                    {
                        var status = (int)response.StatusCode;
                        var requestId = Header(response, "request-id");
                        LastRequestId = requestId ?? LastRequestId;
                        var text = response.Content == null ? string.Empty : await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                        _log.Write(response.IsSuccessStatusCode ? LogLevel.Info : LogLevel.Warn, Component, "graph.call",
                            LogField.Of("method", method.Method),
                            LogField.Of("endpoint", endpoint),
                            LogField.Of("status", status),
                            LogField.Of("ms", stopwatch.Elapsed),
                            LogField.Of("attempt", attempt),
                            LogField.Of("block", permit?.BlockId),
                            LogField.Of("requestId", requestId),
                            LogField.Of("clientRequestId", Header(response, "client-request-id") ?? clientRequestId),
                            LogField.Of("error", response.IsSuccessStatusCode ? null : ErrorCode(text)));

                        if (response.IsSuccessStatusCode)
                        {
                            return new Response { Kind = ResponseKind.Ok, Body = text, RequestId = requestId };
                        }

                        if (response.StatusCode == HttpStatusCode.Unauthorized || response.StatusCode == HttpStatusCode.Forbidden)
                        {
                            _log.Warn("Safety", "safety.stop", LogField.Of("rule", "C11"), LogField.Of("status", status), LogField.Of("requestId", requestId));
                            return new Response { Kind = ResponseKind.Auth, RequestId = requestId };
                        }

                        if (response.StatusCode == HttpStatusCode.NotFound)
                        {
                            return new Response { Kind = ResponseKind.NotFound, RequestId = requestId };
                        }

                        if ((status == 429 || status == 503) && attempt < _options.MaxAttempts)
                        {
                            await _delay.Delay(RetryWait(response, attempt), cancellationToken).ConfigureAwait(false);
                            continue;
                        }

                        return new Response { Kind = ResponseKind.Failed, RequestId = requestId };
                    }
                }
            }
            finally
            {
                permit?.Finish(); // the write has its final answer: this permit cannot be used again
            }
        }

        private static string Json(Action<Utf8JsonWriter> write)
        {
            using (var stream = new MemoryStream())
            {
                using (var w = new Utf8JsonWriter(stream))
                {
                    w.WriteStartObject();
                    write(w);
                    w.WriteEndObject();
                }

                return Encoding.UTF8.GetString(stream.ToArray());
            }
        }

        private static void WriteTime(Utf8JsonWriter w, string name, DateTime utc)
        {
            w.WriteStartObject(name);
            w.WriteString("dateTime", DateTime.SpecifyKind(utc, DateTimeKind.Unspecified).ToString("yyyy-MM-dd'T'HH:mm:ss.fffffff", CultureInfo.InvariantCulture));
            w.WriteString("timeZone", "UTC");
            w.WriteEndObject();
        }

        private static string? ReadId(string body)
        {
            try
            {
                using (var doc = JsonDocument.Parse(body))
                {
                    return doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty("id", out var id) && id.ValueKind == JsonValueKind.String ? id.GetString() : null;
                }
            }
            catch (JsonException)
            {
                return null;
            }
        }

        internal static LiveEvent? ParseLiveEvent(string body, string expectedId)
        {
            try
            {
                using (var doc = JsonDocument.Parse(body))
                {
                    var root = doc.RootElement;
                    if (root.ValueKind != JsonValueKind.Object)
                    {
                        return null;
                    }

                    var id = root.TryGetProperty("id", out var idEl) && idEl.ValueKind == JsonValueKind.String ? idEl.GetString() : null;
                    if (!TryTime(root, "start", out var start) || !TryTime(root, "end", out var end))
                    {
                        return null;
                    }

                    var attendees = root.TryGetProperty("attendees", out var a) && a.ValueKind == JsonValueKind.Array && a.GetArrayLength() > 0;
                    string? tag = null;
                    if (root.TryGetProperty("singleValueExtendedProperties", out var props) && props.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var p in props.EnumerateArray())
                        {
                            if (p.ValueKind == JsonValueKind.Object && p.TryGetProperty("id", out var pid) && pid.ValueKind == JsonValueKind.String
                                && string.Equals(pid.GetString(), OwnershipTag.PropertyId, StringComparison.OrdinalIgnoreCase)
                                && p.TryGetProperty("value", out var v) && v.ValueKind == JsonValueKind.String)
                            {
                                tag = v.GetString();
                            }
                        }
                    }

                    return new LiveEvent { EventId = id ?? expectedId, OwnershipTag = tag, StartUtc = start, EndUtc = end, HasAttendees = attendees };
                }
            }
            catch (JsonException)
            {
                return null;
            }
        }

        private static bool TryTime(JsonElement root, string name, out DateTime utc)
        {
            utc = default;
            if (!root.TryGetProperty(name, out var dtz) || dtz.ValueKind != JsonValueKind.Object || !dtz.TryGetProperty("dateTime", out var dt) || dt.ValueKind != JsonValueKind.String)
            {
                return false;
            }

            if (!DateTime.TryParse(dt.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out utc))
            {
                return false;
            }

            utc = DateTime.SpecifyKind(utc, DateTimeKind.Utc);
            return true;
        }

        private TimeSpan Backoff(int attempt)
        {
            var wait = TimeSpan.FromSeconds(Math.Pow(2, attempt));
            return wait > _options.MaxRetryAfter ? _options.MaxRetryAfter : wait;
        }

        private TimeSpan RetryWait(HttpResponseMessage response, int attempt)
        {
            var delta = response.Headers.RetryAfter?.Delta;
            if (delta == null || delta.Value <= TimeSpan.Zero)
            {
                return Backoff(attempt);
            }

            return delta.Value > _options.MaxRetryAfter ? _options.MaxRetryAfter : delta.Value;
        }

        private static string? Header(HttpResponseMessage response, string name) =>
            response.Headers.TryGetValues(name, out var values) ? values.FirstOrDefault() : null;

        private static string? ErrorCode(string body)
        {
            try
            {
                using (var doc = JsonDocument.Parse(body))
                {
                    if (doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty("error", out var error) && error.ValueKind == JsonValueKind.Object
                        && error.TryGetProperty("code", out var code) && code.ValueKind == JsonValueKind.String)
                    {
                        var c = code.GetString();
                        return c != null && SafeErrorCode.IsMatch(c) ? c : "(unrecognised)";
                    }
                }
            }
            catch (JsonException)
            {
            }

            return null;
        }
    }

    /// <summary>
    /// The writer's guard (SPEC 0.11): a GET may only re-read one event or look for one block's tag (call 7); any other method is sent only with a gate permit
    /// that matches it and is not spent. Everything else is refused before it leaves the process and counted on About.
    /// </summary>
    public sealed class WritePermitGuardHandler : DelegatingHandler
    {
        public const string PermitProperty = "TaskPlanner.WritePermit";

        private readonly ILog _log;

        public WritePermitGuardHandler(HttpMessageHandler inner, ILog log)
            : base(inner)
        {
            _log = log ?? throw new ArgumentNullException(nameof(log));
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var uri = request.RequestUri;
            var path = uri?.AbsolutePath ?? string.Empty;
            if (request.Method == HttpMethod.Get)
            {
                var single = path.Split('/').Length == 6 && path.StartsWith("/v1.0/me/calendar/events/", StringComparison.OrdinalIgnoreCase);
                var lookup = GraphRequests.IsTagLookup(uri?.AbsoluteUri); // call 7, before a create (C5)
                if (!(single || lookup) || !GraphRequests.IsAllowedRequestUrl(uri?.AbsoluteUri, out _))
                {
                    Refuse(request, "writer-reads-single-events-only");
                }

                return base.SendAsync(request, cancellationToken);
            }

#pragma warning disable CS0618 // HttpRequestMessage.Properties is what .NET Framework 4.8 offers
            var permit = request.Properties.TryGetValue(PermitProperty, out var value) ? value as WritePermit : null;
#pragma warning restore CS0618
            if (permit == null || !permit.Matches(request.Method.Method, path) || !permit.TryUse())
            {
                Refuse(request, permit == null ? "no-permit" : "permit-mismatch-or-spent");
            }

            return base.SendAsync(request, cancellationToken);
        }

        private void Refuse(HttpRequestMessage request, string rule)
        {
            ReadOnlyGuardHandler.CountBlocked();
            _log.Warn("Safety", "safety.refused",
                LogField.Of("rule", rule),
                LogField.Of("method", request.Method.Method),
                LogField.Of("endpoint", GraphRequests.EndpointPattern(request.RequestUri?.AbsoluteUri ?? string.Empty)));
            throw new WriteBlockedException("Refused: " + request.Method.Method + " without a matching permit from the safety gate.");
        }
    }
}
