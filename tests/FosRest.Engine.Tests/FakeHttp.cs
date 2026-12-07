using System.Net;
using System.Text;

namespace FosRest.Engine.Tests;

/// <summary>An HTTP handler answering from a delegate, recording every request it saw.</summary>
internal sealed class FakeHttp : HttpMessageHandler
{
    private readonly Func<RecordedRequest, HttpResponseMessage> _respond;

    public FakeHttp(Func<RecordedRequest, HttpResponseMessage> respond) => _respond = respond;

    public List<RecordedRequest> Requests { get; } = [];

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
        var recorded = new RecordedRequest(request.Method, request.RequestUri!, request.Headers.ToDictionary(h => h.Key, h => string.Join(",", h.Value), StringComparer.OrdinalIgnoreCase),
            request.Content?.Headers.ContentType?.ToString(), body);
        lock (Requests) Requests.Add(recorded);
        return _respond(recorded);
    }

    public static HttpResponseMessage Json(string json, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    public static FosRestContext Context(FakeHttp http, int maxRetries = 3) => new(new FosRestContextOptions
    {
        Handler = http,
        Host = NullFosRestHost.Instance,
        MaxRetries = maxRetries,
        DefaultThrottleDelay = TimeSpan.Zero,
        GatewayTimeoutDelay = TimeSpan.Zero,
        // Never a real browser, nor the user's own remembered sign-ins and apps.
        OpenBrowser = _ => false,
        TokenCache = null,
        AppRegistrationCache = null,
    });
}

internal sealed record RecordedRequest(HttpMethod Method, Uri Uri, Dictionary<string, string> Headers, string? ContentType, string? Body)
{
    public string Url => Uri.ToString();
    public string Query(string name) =>
        System.Web.HttpUtility.ParseQueryString(Uri.Query)[name] ?? throw new KeyNotFoundException(name);
    public string? QueryOrNull(string name) => System.Web.HttpUtility.ParseQueryString(Uri.Query)[name];
}

/// <summary>Collects warnings, so tests can assert them.</summary>
internal sealed class RecordingHost : IFosRestHost
{
    public List<string> Warnings { get; } = [];
    public List<string> Information { get; } = [];
    public void WriteVerbose(string message) { }
    public void WriteWarning(string message) => Warnings.Add(message);
    public void WriteInformation(string message) => Information.Add(message);
}
