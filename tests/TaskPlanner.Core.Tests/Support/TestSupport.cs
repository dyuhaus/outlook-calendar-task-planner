using System.Net;
using System.Text;

namespace TaskPlanner.Core.Tests.Support;

/// <summary>Made-up values only. No real tenant, user, token or task data appears in tests (CLAUDE.md).</summary>
internal static class Fake
{
    public const string TenantId = "11111111-2222-3333-4444-555555555555";
    public const string ClientId = "66666666-7777-8888-9999-000000000000";
    public const string UserObjectId = "aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee";
    public const string CalendarId = "AAMkAGFakeCalendarIdForTestsOnly000000000000000000000000000000000AAA=";

    /// <summary>A JWT-shaped string ({"typ":"JWT","alg":"none"}.{"sub":"fake"}.fakesig). Not a real token.</summary>
    public const string AccessToken = "eyJ0eXAiOiJKV1QiLCJhbGciOiJub25lIn0.eyJzdWIiOiJmYWtlLXVzZXItZm9yLXRlc3RzIn0.ZmFrZS1zaWduYXR1cmUtZm9yLXRlc3Rz";

    public const string RefreshToken = "0.AXoAfakeRefreshTokenForTestsOnlyAbCdEfGhIjKlMnOpQrStUvWxYz0123456789-_AbCdEfGhIjKl";
}

internal static class Zones
{
    public static TimeZoneInfo NewYork => TimeZoneInfo.FindSystemTimeZoneById("America/New_York");
}

internal static class Utc
{
    public static DateTime At(int y, int mo, int d, int h = 0, int mi = 0) => new DateTime(y, mo, d, h, mi, 0, DateTimeKind.Utc);
}

internal sealed class TempDir : IDisposable
{
    public TempDir()
    {
        Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "tp-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path);
    }

    public string Path { get; }

    public void Dispose()
    {
        try
        {
            Directory.Delete(Path, true);
        }
        catch (IOException)
        {
        }
    }
}

internal sealed record RecordedRequest(HttpMethod Method, Uri Uri, string? Authorization, IReadOnlyList<string> Prefer, string? ClientRequestId, string? Body = null);

/// <summary>Simulated Microsoft Graph: records every request and answers from a script.</summary>
internal sealed class FakeGraph : HttpMessageHandler
{
    private readonly Func<HttpRequestMessage, int, HttpResponseMessage> _respond;

    public FakeGraph(Func<HttpRequestMessage, int, HttpResponseMessage> respond)
    {
        _respond = respond;
    }

    public List<RecordedRequest> Requests { get; } = new();

    public static FakeGraph Sequence(params Func<HttpResponseMessage>[] responses) =>
        new((_, i) => i < responses.Length ? responses[i]() : throw new InvalidOperationException("unexpected request #" + i));

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var prefer = request.Headers.TryGetValues("Prefer", out var p) ? p.SelectMany(v => v.Split(',')).Select(v => v.Trim()).ToList() : new List<string>();
        var crid = request.Headers.TryGetValues("client-request-id", out var c) ? c.FirstOrDefault() : null;
        var body = request.Content?.ReadAsStringAsync(cancellationToken).GetAwaiter().GetResult();
        Requests.Add(new RecordedRequest(request.Method, request.RequestUri!, request.Headers.Authorization?.ToString(), prefer, crid, body));
        return Task.FromResult(_respond(request, Requests.Count - 1));
    }
}

internal static class GraphJson
{
    public static HttpResponseMessage Ok(string body, string requestId = "req-0001") => Status(HttpStatusCode.OK, body, requestId);

    public static HttpResponseMessage Status(HttpStatusCode code, string body = "{}", string requestId = "req-0001")
    {
        var r = new HttpResponseMessage(code) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        r.Headers.TryAddWithoutValidation("request-id", requestId);
        return r;
    }

    public static string Page(string? nextLink, params string[] events)
    {
        var next = nextLink == null ? "" : ",\"@odata.nextLink\":\"" + nextLink + "\"";
        return "{\"@odata.context\":\"https://graph.microsoft.com/v1.0/$metadata#Collection(event)\",\"value\":[" + string.Join(",", events) + "]" + next + "}";
    }

    public static string Event(string id, DateTime startUtc, DateTime endUtc, string showAs = "busy", bool allDay = false, bool cancelled = false,
        string type = "singleInstance", string? tag = null, string? extra = null, string timeZone = "UTC")
    {
        var sb = new StringBuilder();
        sb.Append("{\"id\":\"").Append(id).Append('"');
        sb.Append(",\"start\":{\"dateTime\":\"").Append(startUtc.ToString("yyyy-MM-ddTHH:mm:ss.fffffff")).Append("\",\"timeZone\":\"").Append(timeZone).Append("\"}");
        sb.Append(",\"end\":{\"dateTime\":\"").Append(endUtc.ToString("yyyy-MM-ddTHH:mm:ss.fffffff")).Append("\",\"timeZone\":\"").Append(timeZone).Append("\"}");
        sb.Append(",\"showAs\":\"").Append(showAs).Append('"');
        sb.Append(",\"isAllDay\":").Append(allDay ? "true" : "false");
        sb.Append(",\"isCancelled\":").Append(cancelled ? "true" : "false");
        sb.Append(",\"type\":\"").Append(type).Append('"');
        if (tag != null)
        {
            sb.Append(",\"singleValueExtendedProperties\":[{\"id\":\"").Append(TaskPlanner.Core.Graph.OwnershipTag.PropertyId).Append("\",\"value\":\"").Append(tag).Append("\"}]");
        }

        if (extra != null)
        {
            sb.Append(',').Append(extra);
        }

        sb.Append('}');
        return sb.ToString();
    }

    public static string Next(int skip) =>
        "https://graph.microsoft.com/v1.0/me/calendar/calendarView?startDateTime=2026-11-18T05:00:00.0000000Z&endDateTime=2026-11-25T05:00:00.0000000Z&$select=id,start,end,showAs,isAllDay,isCancelled,type&$top=100&$skip=" + skip;
}

internal sealed class RecordingDelay : TaskPlanner.Infrastructure.Graph.IDelay
{
    public List<TimeSpan> Delays { get; } = new();

    public Task Delay(TimeSpan duration, CancellationToken cancellationToken)
    {
        Delays.Add(duration);
        return Task.CompletedTask;
    }
}

internal sealed class MemoryLog : TaskPlanner.Infrastructure.Logging.ILog
{
    public List<string> Lines { get; } = new();

    public void Write(TaskPlanner.Infrastructure.Logging.LogLevel level, string component, string evt, params TaskPlanner.Infrastructure.Logging.LogField[] fields)
    {
        lock (Lines)
        {
            Lines.Add(level + " " + component + " " + evt + " " + string.Join(" ", fields.Select(f => f.Key + "=" + f.Value)));
        }
    }

    public void Exception(TaskPlanner.Infrastructure.Logging.LogLevel level, string component, string evt, Exception exception, params TaskPlanner.Infrastructure.Logging.LogField[] fields)
        => Write(level, component, evt, fields);
}
