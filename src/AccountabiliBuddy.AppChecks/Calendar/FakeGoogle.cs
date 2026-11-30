using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace AccountabiliBuddy.AppChecks.Calendar;


/// <summary>A stand-in for Google's token and Calendar endpoints: records each request as "METHOD /path".</summary>
internal sealed class FakeGoogle : HttpMessageHandler
{
    private int _calendars;

    public List<string> Requests { get; } = [];

    public List<string> Bodies { get; } = [];

    public string Scopes { get; set; } = "";

    public bool Offline { get; set; }

    public bool ConflictOnInsert { get; set; }

    public bool CalendarGone { get; set; }

    /// <summary>Calendars the account owns named "AB Reminders" (calendarList with minAccessRole=owner).</summary>
    public List<string> OwnedAbCalendars { get; } = [];

    /// <summary>Calendars whose PATCH (the claim) Google refuses: not made by this client.</summary>
    public HashSet<string> ClaimRefused { get; } = [];

    /// <summary>Calendars whose PATCH (the claim) Google refuses as "insufficient scope".</summary>
    public HashSet<string> ClaimMissingScope { get; } = [];

    /// <summary>Calendars where reading an event by id gives 404 (the other device never wrote it).</summary>
    public HashSet<string> MissingEvents { get; } = [];

    /// <summary>The items a calendar's event list returns (JSON objects), for the reading side.</summary>
    public List<string> ListedEvents { get; } = [];

    /// <summary>How many single-event reads (GET by id) were made.</summary>
    public int EventReads => Requests.Count(r => r.StartsWith("GET") && r.Contains("/events/"));

    /// <summary>Event writes in these calendars get 403 "forbidden".</summary>
    public HashSet<string> ForbiddenCalendars { get; } = [];

    /// <summary>Every event write in an app-made calendar ("abcal...") gets 403 "forbidden".</summary>
    public bool ForbidAllApp { get; set; }

    /// <summary>The next event write gets 403 "rateLimitExceeded".</summary>
    public bool RateLimitNext { get; set; }

    /// <summary>Event writes in the picked calendar get 403 "insufficientPermissions".</summary>
    public bool PickedScopeMissing { get; set; }

    public int CalendarsMade => _calendars;

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (Offline)
        {
            throw new HttpRequestException("offline");
        }

        string path = request.RequestUri!.AbsolutePath;
        Requests.Add($"{request.Method} {request.RequestUri.GetComponents(UriComponents.Path, UriFormat.UriEscaped).Insert(0, "/")}");
        if (request.Content is not null)
        {
            Bodies.Add(await request.Content.ReadAsStringAsync(cancellationToken));
        }

        if (path == "/token")
        {
            return Json(HttpStatusCode.OK, $"{{\"access_token\":\"at\",\"refresh_token\":\"refresh-2\",\"expires_in\":3600,\"scope\":\"{Scopes}\"}}");
        }

        if (path.EndsWith("/calendarList"))
        {
            return request.RequestUri.Query.Contains("minAccessRole=owner")
                ? Json(HttpStatusCode.OK, "{\"items\":[" + string.Join(",", OwnedAbCalendars.Select(id => $"{{\"id\":\"{id}\",\"summary\":\"AB Reminders\"}}")) + "]}")
                : Json(HttpStatusCode.OK, "{\"items\":[{\"id\":\"me@example.com\",\"summary\":\"Me\",\"primary\":true}]}");
        }

        string[] parts = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        string? calendarId = parts.Length >= 4 && parts[2] == "calendars" ? Uri.UnescapeDataString(parts[3]) : null;
        bool eventWrite = path.Contains("/events");
        if (request.Method == HttpMethod.Patch && calendarId is not null && !eventWrite)
        {
            return ClaimRefused.Contains(calendarId) || (ForbidAllApp && calendarId.StartsWith("abcal")) ? Error(HttpStatusCode.Forbidden, "forbidden")
                : ClaimMissingScope.Contains(calendarId) ? Error(HttpStatusCode.Forbidden, "insufficientPermissions")
                : Json(HttpStatusCode.OK, $"{{\"id\":\"{calendarId}\"}}");
        }

        if (request.Method == HttpMethod.Get && path.EndsWith("/events"))
        {
            return Json(HttpStatusCode.OK, "{\"items\":[" + string.Join(",", ListedEvents) + "]}");
        }

        if (request.Method == HttpMethod.Get && eventWrite && calendarId is not null && MissingEvents.Contains(calendarId))
        {
            return Json(HttpStatusCode.NotFound, "{}");
        }

        if (eventWrite && RateLimitNext)
        {
            RateLimitNext = false;
            return Error(HttpStatusCode.Forbidden, "rateLimitExceeded");
        }

        if (eventWrite && calendarId is not null && (ForbiddenCalendars.Contains(calendarId) || (ForbidAllApp && calendarId.StartsWith("abcal"))))
        {
            return Error(HttpStatusCode.Forbidden, "forbidden");
        }

        if (eventWrite && PickedScopeMissing && calendarId == "me@example.com")
        {
            return Error(HttpStatusCode.Forbidden, "insufficientPermissions");
        }

        if (path == "/calendar/v3/calendars" && request.Method == HttpMethod.Post)
        {
            _calendars++;
            return Json(HttpStatusCode.OK, $"{{\"id\":\"{(_calendars == 1 ? "abcal" : "abcal" + _calendars)}\"}}");
        }

        if (CalendarGone && path.Contains("/calendars/abcal/"))
        {
            return Json(HttpStatusCode.NotFound, "{}");
        }

        if (ConflictOnInsert && request.Method == HttpMethod.Post && path.EndsWith("/events"))
        {
            return Json(HttpStatusCode.Conflict, "{}");
        }

        return request.Method == HttpMethod.Delete ? new HttpResponseMessage(HttpStatusCode.NoContent) : Json(HttpStatusCode.OK, "{\"id\":\"x\"}");
    }

    private static HttpResponseMessage Error(HttpStatusCode code, string reason)
    {
        return Json(code, $"{{\"error\":{{\"code\":{(int)code},\"errors\":[{{\"reason\":\"{reason}\"}}]}}}}");
    }

    private static HttpResponseMessage Json(HttpStatusCode code, string body)
    {
        return new HttpResponseMessage(code) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
    }
}
