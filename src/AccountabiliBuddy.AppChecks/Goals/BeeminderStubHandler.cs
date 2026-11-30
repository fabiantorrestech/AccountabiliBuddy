namespace AccountabiliBuddy.AppChecks.Goals;

/// <summary>BM1: a stand-in for Beeminder (never the network): records each request as "GET url" and answers from what the check sets.</summary>
internal sealed class BeeminderStubHandler : HttpMessageHandler
{
    public List<string> Urls { get; } = [];

    public string GoalsJson { get; set; } = "[]";

    public Dictionary<string, string> Datapoints { get; } = [];

    public bool FailDatapoints { get; set; }

    public bool RateLimit { get; set; }

    /// <summary>BM1 fixes: answers a datapoints url itself (null = the usual per-slug answer).</summary>
    public Func<string, string?>? DatapointsFor { get; set; }

    /// <summary>BM1 fixes: a status other than 200 for a slug's datapoints.</summary>
    public Dictionary<string, System.Net.HttpStatusCode> SlugStatus { get; } = [];

    /// <summary>BM1 fixes: holds the datapoints call of <see cref="GateSlug"/> until the gate is set; <see cref="Entered"/> says it arrived.</summary>
    public TaskCompletionSource? Gate { get; set; }

    public string? GateSlug { get; set; }

    public TaskCompletionSource? Entered { get; set; }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        string url = request.RequestUri!.ToString();
        Urls.Add($"{request.Method} {url}");
        if (url.Contains("/datapoints.json", StringComparison.Ordinal))
        {
            if (Gate is { } gate && GateSlug is string held && url.Contains("/goals/" + held + "/", StringComparison.Ordinal))
            {
                Entered?.TrySetResult();
                await gate.Task;
            }

            if (DatapointsFor?.Invoke(url) is string custom)
            {
                return Json(custom);
            }

            if (url.Split("/goals/")[1].Split('/')[0] is string statusSlug && SlugStatus.TryGetValue(statusSlug, out System.Net.HttpStatusCode status))
            {
                return new HttpResponseMessage(status);
            }

            if (RateLimit)
            {
                return new HttpResponseMessage((System.Net.HttpStatusCode)429);
            }

            if (FailDatapoints)
            {
                return new HttpResponseMessage(System.Net.HttpStatusCode.InternalServerError) { ReasonPhrase = "Server Error" };
            }

            string slug = url.Split("/goals/")[1].Split('/')[0];
            return Json(Datapoints.TryGetValue(slug, out string? body) ? body : "[]");
        }

        return Json(GoalsJson);
    }

    private static HttpResponseMessage Json(string body) => new(System.Net.HttpStatusCode.OK) { Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json") };
}
