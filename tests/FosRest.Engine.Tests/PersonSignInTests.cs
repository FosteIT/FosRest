using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Web;

namespace FosRest.Engine.Tests;

/// <summary>A person signing in: in the browser (to a listener on localhost), with a device code, or remembered.</summary>
public sealed class PersonSignInTests : IDisposable
{
    private readonly string _tokens = Path.Combine(Path.GetTempPath(), $"fosrest-sign-ins-{Guid.NewGuid():N}.dat");

    public void Dispose() { if (File.Exists(_tokens)) File.Delete(_tokens); }

    private static readonly EngineConfig Api = new()
    {
        Name = "Api",
        BaseUrl = "https://api.test/{TenantId}",
        AuthScheme = AuthScheme.OAuth2RefreshToken,
        TokenUrl = "https://login.test/{TenantId}/oauth2/v2.0/token",
        DefaultScope = "https://api.test/.default",
        DefaultClientId = "public-client",
    };

    /// <summary>The identity platform: device codes, and tokens for every grant, the access token naming tenant tid-1.</summary>
    private static HttpResponseMessage Respond(RecordedRequest r) => r.Uri.AbsolutePath.EndsWith("/devicecode", StringComparison.Ordinal)
        ? FakeHttp.Json("""{"device_code":"dc","user_code":"ABC","verification_uri":"https://login.test/device","interval":0,"expires_in":60}""")
        : FakeHttp.Json($$"""{"access_token":"{{AppRegistrationTests.Jwt("tid-1")}}","refresh_token":"r-{{HttpUtility.ParseQueryString(r.Body!)["grant_type"]}}","expires_in":3600}""");

    private (FakeHttp Http, FosRestContext Context) Setup(Func<Uri, bool> openBrowser)
    {
        var http = new FakeHttp(Respond);
        var ctx = new FosRestContext(new FosRestContextOptions
        {
            Handler = http, Host = NullFosRestHost.Instance, OpenBrowser = openBrowser, TokenCache = _tokens, AppRegistrationCache = null,
        });
        ctx.Engines.Register(Api);
        return (http, ctx);
    }

    /// <summary>A browser that signs in at once: it follows the redirect with a code, or what <paramref name="answer"/> makes of the page's query.</summary>
    private static Func<Uri, bool> Browser(List<Uri> opened, Func<System.Collections.Specialized.NameValueCollection, string>? answer = null) => url =>
    {
        opened.Add(url);
        var query = HttpUtility.ParseQueryString(url.Query);
        var back = answer?.Invoke(query) ?? $"code=the-code&state={Uri.EscapeDataString(query["state"]!)}";
        _ = Task.Run(async () =>
        {
            using var client = new HttpClient();
            await client.GetAsync($"{query["redirect_uri"]}?{back}");
        });
        return true;
    };

    [Fact]
    public async Task The_browser_brings_back_a_code_traded_with_its_pkce_verifier()
    {
        var opened = new List<Uri>();
        var (http, ctx) = Setup(Browser(opened));

        var session = await ctx.Sessions.ConnectAsync("Api", new ConnectOptions(), new RecordingHost());

        var page = Assert.Single(opened);
        var asked = HttpUtility.ParseQueryString(page.Query);
        // No tenant: Microsoft's any-organization endpoint, as the default public client, asking to stay signed in.
        Assert.Equal("https://login.test/organizations/oauth2/v2.0/authorize", page.GetLeftPart(UriPartial.Path));
        Assert.Equal("public-client", asked["client_id"]);
        Assert.Equal("code", asked["response_type"]);
        Assert.Equal("S256", asked["code_challenge_method"]);
        Assert.Equal("https://api.test/.default offline_access", asked["scope"]);
        Assert.StartsWith("http://localhost:", asked["redirect_uri"]);

        var exchange = HttpUtility.ParseQueryString(Assert.Single(http.Requests).Body!);
        Assert.Equal("authorization_code", exchange["grant_type"]);
        Assert.Equal("the-code", exchange["code"]);
        Assert.Equal(asked["redirect_uri"], exchange["redirect_uri"]);
        var challenge = Convert.ToBase64String(SHA256.HashData(Encoding.ASCII.GetBytes(exchange["code_verifier"]!))).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        Assert.Equal(asked["code_challenge"], challenge);

        // The token said which tenant: the base URL and later refreshes use it.
        Assert.Equal("https://api.test/tid-1", session.BaseUrl);
        Assert.Equal(AuthScheme.OAuth2RefreshToken, session.AuthScheme);
    }

    [Fact]
    public async Task A_connection_the_browser_opens_and_never_uses_holds_nothing_up()
    {
        var idle = new System.Net.Sockets.TcpClient();
        try
        {
            var (_, ctx) = Setup(url =>
            {
                var redirect = new Uri(HttpUtility.ParseQueryString(url.Query)["redirect_uri"]!);
                idle.Connect("127.0.0.1", redirect.Port); // Chrome's preconnect: open, then silence
                return Browser([])(url);
            });
            var connect = ctx.Sessions.ConnectAsync("Api", new ConnectOptions(), new RecordingHost());
            Assert.Same(connect, await Task.WhenAny(connect, Task.Delay(TimeSpan.FromSeconds(10))));
            await connect;
        }
        finally { idle.Dispose(); }
    }

    [Fact]
    public async Task A_browser_answer_with_another_state_is_refused()
    {
        var (_, ctx) = Setup(Browser([], _ => "code=stolen&state=other"));
        var ex = await Assert.ThrowsAsync<FosRestAuthException>(() => ctx.Sessions.ConnectAsync("Api", new ConnectOptions(), new RecordingHost()));
        Assert.Equal("state_mismatch", ex.ErrorCode);
    }

    [Fact]
    public async Task A_sign_in_error_in_the_browser_is_reported()
    {
        var (_, ctx) = Setup(Browser([], q => $"error=access_denied&error_description=The%20user%20said%20no&state={q["state"]}"));
        var ex = await Assert.ThrowsAsync<FosRestAuthException>(() => ctx.Sessions.ConnectAsync("Api", new ConnectOptions(), new RecordingHost()));
        Assert.Contains("The user said no", ex.Message);
    }

    [Fact]
    public async Task No_browser_falls_back_to_a_device_code_and_use_device_code_never_opens_one()
    {
        var opened = new List<Uri>();
        var host = new RecordingHost();
        var (http, ctx) = Setup(_ => false);
        await ctx.Sessions.ConnectAsync("Api", new ConnectOptions { TenantId = "contoso" }, host);
        Assert.Equal("https://login.test/contoso/oauth2/v2.0/devicecode", http.Requests[0].Url);
        Assert.Contains(host.Information, m => m.Contains("No browser"));

        var (_, other) = Setup(Browser(opened));
        await other.Sessions.ConnectAsync("Api", new ConnectOptions { AuthScheme = AuthScheme.OAuth2DeviceCode, TenantId = "fabrikam" }, new RecordingHost());
        Assert.Empty(opened);
    }

    [Fact]
    public async Task A_sign_in_is_remembered_by_the_next_process_until_a_disconnect()
    {
        var (_, first) = Setup(_ => false);
        await first.Sessions.ConnectAsync("Api", new ConnectOptions(), new RecordingHost());
        Assert.True(File.Exists(_tokens));
        // Encrypted for this user on Windows (owner-only elsewhere).
        if (OperatingSystem.IsWindows()) Assert.DoesNotContain("r-device_code", File.ReadAllText(_tokens, Encoding.Latin1).Replace("\0", ""));

        // A new process: the remembered refresh token, at the tenant the first sign-in was in - no one signs in.
        var opened = new List<Uri>();
        var (http, second) = Setup(Browser(opened));
        var session = await second.Sessions.ConnectAsync("Api", new ConnectOptions(), new RecordingHost());
        var refresh = Assert.Single(http.Requests);
        Assert.Equal("https://login.test/tid-1/oauth2/v2.0/token", refresh.Url);
        Assert.Equal("refresh_token", HttpUtility.ParseQueryString(refresh.Body!)["grant_type"]);
        Assert.Equal("https://api.test/tid-1", session.BaseUrl);
        Assert.Empty(opened);

        // Disconnecting forgets it, even in a process that never connected.
        var (_, third) = Setup(_ => false);
        await third.Sessions.DisconnectAsync("Api");
        var (again, fourth) = Setup(_ => false);
        await fourth.Sessions.ConnectAsync("Api", new ConnectOptions(), new RecordingHost());
        Assert.EndsWith("/devicecode", again.Requests[0].Uri.AbsolutePath);
    }

    [Fact]
    public async Task A_remembered_sign_in_that_no_longer_works_is_forgotten_and_a_person_signs_in()
    {
        var (_, first) = Setup(_ => false);
        await first.Sessions.ConnectAsync("Api", new ConnectOptions { TenantId = "contoso" }, new RecordingHost());

        var refused = new FakeHttp(r => HttpUtility.ParseQueryString(r.Body ?? "")["grant_type"] == "refresh_token"
            ? FakeHttp.Json("""{"error":"invalid_grant","error_description":"AADSTS70043: expired"}""", HttpStatusCode.BadRequest)
            : Respond(r));
        var ctx = new FosRestContext(new FosRestContextOptions { Handler = refused, Host = NullFosRestHost.Instance, OpenBrowser = _ => false, TokenCache = _tokens });
        ctx.Engines.Register(Api);
        await ctx.Sessions.ConnectAsync("Api", new ConnectOptions { TenantId = "contoso" }, new RecordingHost());
        Assert.Contains(refused.Requests, r => r.Uri.AbsolutePath.EndsWith("/devicecode", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_missing_environment_is_reported_before_anyone_signs_in()
    {
        var (http, ctx) = Setup(_ => false);
        ctx.Engines.Register(Api with { Name = "Bc", BaseUrl = "https://bc.test/{TenantId}/{Environment}/api" });
        await Assert.ThrowsAsync<ArgumentException>(() => ctx.Sessions.ConnectAsync("Bc", new ConnectOptions(), new RecordingHost()));
        Assert.Empty(http.Requests);
    }
}
