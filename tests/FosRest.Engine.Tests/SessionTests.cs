using System.Net;
using System.Web;

namespace FosRest.Engine.Tests;

public class SessionTests
{
    private static readonly EngineConfig OAuthEngine = new()
    {
        Name = "OAuth",
        BaseUrl = "https://api.test",
        AuthScheme = AuthScheme.OAuth2RefreshToken,
        TokenUrl = "https://login.test/{TenantId}/oauth2/v2.0/token",
        DefaultScope = "api://test/.default",
    };

    private static (FakeHttp Http, FosRestContext Context) Setup(Func<RecordedRequest, HttpResponseMessage> respond)
    {
        var http = new FakeHttp(respond);
        var ctx = FakeHttp.Context(http);
        ctx.Engines.Register(OAuthEngine);
        return (http, ctx);
    }

    private static string Form(RecordedRequest r, string key) => HttpUtility.ParseQueryString(r.Body!)[key]!;

    [Fact]
    public async Task Client_credentials_refreshes_near_expiry()
    {
        var issued = 0;
        var (http, ctx) = Setup(r => r.Uri.Host == "login.test"
            ? FakeHttp.Json($$"""{"access_token":"t{{++issued}}","expires_in":30}""") // inside the 60 s margin: every use refreshes
            : FakeHttp.Json("""{"ok":true}"""));

        await ctx.Sessions.ConnectAsync("OAuth", new ConnectOptions
        {
            AuthScheme = AuthScheme.OAuth2ClientCredentials, TenantId = "contoso", ClientId = "app", ClientSecret = "s3cret",
        });
        await ctx.Client.SendAsync(new FosRestRequest { Engine = "OAuth", Resource = "x" });

        var tokenRequests = http.Requests.Where(r => r.Uri.Host == "login.test").ToList();
        Assert.Equal(2, tokenRequests.Count);
        Assert.Equal("https://login.test/contoso/oauth2/v2.0/token", tokenRequests[0].Url);
        Assert.Equal("client_credentials", Form(tokenRequests[0], "grant_type"));
        Assert.Equal("s3cret", Form(tokenRequests[0], "client_secret"));
        Assert.Equal("api://test/.default", Form(tokenRequests[0], "scope"));
        Assert.Equal("Bearer t2", http.Requests.Last().Headers["Authorization"]);
    }

    [Fact]
    public async Task Refresh_token_rotates()
    {
        var (http, ctx) = Setup(r => r.Uri.Host == "login.test"
            ? FakeHttp.Json($$"""{"access_token":"a","refresh_token":"rt-{{Form(r, "refresh_token")}}","expires_in":30}""")
            : FakeHttp.Json("{}"));

        await ctx.Sessions.ConnectAsync("OAuth", new ConnectOptions { TenantId = "t", ClientId = "app", RefreshToken = "first" });
        await ctx.Sessions.GetAccessTokenAsync("OAuth");

        var refreshes = http.Requests.Select(r => Form(r, "refresh_token")).ToList();
        Assert.Equal(["first", "rt-first"], refreshes);
        Assert.True(ctx.Sessions.Get("OAuth")!.HasRefreshToken);
        Assert.Null(HttpUtility.ParseQueryString(http.Requests[0].Body!)["client_secret"]); // public client
    }

    [Fact]
    public async Task Password_grant_as_json_then_refreshes_with_the_refresh_token()
    {
        // FortiCloud's IAM: { username, password, client_id, grant_type } as JSON, a refresh token back.
        var http = new FakeHttp(r => r.Uri.Host == "iam.test"
            ? FakeHttp.Json($$"""{"access_token":"a{{r.Body!.Length}}","refresh_token":"r","expires_in":30}""")
            : FakeHttp.Json("{}"));
        var ctx = FakeHttp.Context(http);
        ctx.Engines.Register(new EngineConfig
        {
            Name = "Cloud", BaseUrl = "https://api.test", AuthScheme = AuthScheme.OAuth2Password, TokenUrl = "https://iam.test/oauth/token/", TokenRequestJson = true,
        });

        var session = await ctx.Sessions.ConnectAsync("Cloud", new ConnectOptions { Username = "api-user", Password = "pw", ClientId = "fortiztp" });
        await ctx.Sessions.GetAccessTokenAsync("Cloud");

        Assert.Equal(AuthScheme.OAuth2RefreshToken, session.AuthScheme);
        var login = System.Text.Json.Nodes.JsonNode.Parse(http.Requests[0].Body!)!;
        Assert.Equal("password", (string?)login["grant_type"]);
        Assert.Equal("api-user", (string?)login["username"]);
        Assert.Equal("pw", (string?)login["password"]);
        Assert.Equal("fortiztp", (string?)login["client_id"]);
        Assert.StartsWith("application/json", http.Requests[0].ContentType);
        var refresh = System.Text.Json.Nodes.JsonNode.Parse(http.Requests[1].Body!)!;
        Assert.Equal("refresh_token", (string?)refresh["grant_type"]);
        Assert.Null(refresh["password"]);
    }

    [Fact]
    public async Task Password_grant_without_a_refresh_token_signs_in_again()
    {
        var http = new FakeHttp(r => r.Uri.Host == "iam.test" ? FakeHttp.Json("""{"access_token":"a","expires_in":30}""") : FakeHttp.Json("{}"));
        var ctx = FakeHttp.Context(http);
        ctx.Engines.Register(new EngineConfig { Name = "Cloud", BaseUrl = "https://api.test", AuthScheme = AuthScheme.OAuth2Password, TokenUrl = "https://iam.test/token" });

        var session = await ctx.Sessions.ConnectAsync("Cloud", new ConnectOptions { Username = "u", Password = "p", ClientId = "c" });
        await ctx.Sessions.GetAccessTokenAsync("Cloud");

        Assert.Equal(AuthScheme.OAuth2Password, session.AuthScheme);
        Assert.Equal(["password", "password"], http.Requests.Select(r => Form(r, "grant_type")));
        Assert.Equal("p", Form(http.Requests[1], "password"));
    }

    [Fact]
    public async Task Missing_refresh_token_falls_back_to_device_code_only_when_scheme_was_not_explicit()
    {
        var polls = 0;
        var (http, ctx) = Setup(r => r.Url.EndsWith("/devicecode")
            ? FakeHttp.Json("""{"device_code":"dc","user_code":"ABC","verification_uri":"https://login.test/device","interval":0,"expires_in":60}""")
            : ++polls == 1
                ? FakeHttp.Json("""{"error":"authorization_pending"}""", HttpStatusCode.BadRequest)
                : FakeHttp.Json("""{"access_token":"a","refresh_token":"r","expires_in":3600}"""));
        var host = new RecordingHost();

        var session = await ctx.Sessions.ConnectAsync("OAuth", new ConnectOptions { TenantId = "t", ClientId = "app" }, host);

        Assert.Equal(AuthScheme.OAuth2RefreshToken, session.AuthScheme);
        Assert.True(session.HasRefreshToken);
        Assert.Equal("https://login.test/t/oauth2/v2.0/devicecode", http.Requests[0].Url);
        Assert.Contains(host.Information, m => m.Contains("ABC"));

        await Assert.ThrowsAsync<ArgumentException>(() => ctx.Sessions.ConnectAsync("OAuth",
            new ConnectOptions { AuthScheme = AuthScheme.OAuth2RefreshToken, TenantId = "t", ClientId = "app" }));
    }

    [Fact]
    public async Task Device_code_explains_public_client_setting()
    {
        var (_, ctx) = Setup(r => r.Url.EndsWith("/devicecode")
            ? FakeHttp.Json("""{"device_code":"dc","user_code":"ABC","interval":0,"expires_in":60}""")
            : FakeHttp.Json("""{"error":"invalid_client","error_description":"AADSTS7000218: The request body must contain client_assertion or client_secret."}""", HttpStatusCode.Unauthorized));

        var ex = await Assert.ThrowsAsync<FosRestAuthException>(() => ctx.Sessions.ConnectAsync("OAuth",
            new ConnectOptions { AuthScheme = AuthScheme.OAuth2DeviceCode, TenantId = "t", ClientId = "app" }, new RecordingHost()));
        Assert.Contains("Allow public client flows", ex.Message);
    }

    [Fact]
    public async Task Token_endpoint_error_is_reported()
    {
        var (_, ctx) = Setup(_ => FakeHttp.Json("""{"error":"invalid_grant","error_description":"expired"}""", HttpStatusCode.BadRequest));
        var ex = await Assert.ThrowsAsync<FosRestAuthException>(() => ctx.Sessions.ConnectAsync("OAuth", new ConnectOptions { TenantId = "t", ClientId = "app", RefreshToken = "x" }));
        Assert.Equal("invalid_grant", ex.ErrorCode);
        Assert.Contains("expired", ex.Message);
    }

    [Fact]
    public async Task Basic_encodes_credentials()
    {
        var (http, ctx) = Setup(_ => FakeHttp.Json("{}"));
        ctx.Engines.Register(new EngineConfig { Name = "B", BaseUrl = "https://b.test", AuthScheme = AuthScheme.Basic, AuthHeaderValueTemplate = "Basic {0}" });

        await ctx.Sessions.ConnectAsync("B", new ConnectOptions { Username = "user", Password = "pa:ss" });
        await ctx.Client.SendAsync(new FosRestRequest { Engine = "B", Resource = "x" });

        Assert.Equal("Basic dXNlcjpwYTpzcw==", http.Requests[0].Headers["Authorization"]);
    }

    [Fact]
    public async Task Custom_plugin_logs_in_refreshes_and_logs_out()
    {
        var (http, ctx) = Setup(_ => FakeHttp.Json("{}"));
        ctx.Engines.Register(new EngineConfig { Name = "Rpc", BaseUrl = "https://rpc.test", AuthScheme = AuthScheme.Custom, AuthPluginName = "Rpc.OnPrem", SuppressAuthHeader = true });
        var loggedOut = new List<object?>();
        ctx.AuthPlugins.Register(new DelegateAuthPlugin("Rpc.OnPrem",
            // Already expired, so the first token lookup refreshes.
            login: (c, p) => Task.FromResult(new AuthResult($"session-{p}", DateTimeOffset.UtcNow, State: 1)),
            refresh: (_, s) => Task.FromResult(new AuthResult($"refreshed-{s}", null, (int)s! + 1)),
            logout: (_, s) => { loggedOut.Add(s); return Task.CompletedTask; }));

        await ctx.Sessions.ConnectAsync("Rpc", new ConnectOptions { PluginParameters = "p" });
        Assert.Equal("refreshed-1", await ctx.Sessions.GetAccessTokenAsync("Rpc"));
        Assert.Equal("refreshed-1", await ctx.Sessions.GetAccessTokenAsync("Rpc")); // no expiry any more

        await ctx.Client.SendAsync(new FosRestRequest { Engine = "Rpc", Resource = "jsonrpc" });
        Assert.False(http.Requests[0].Headers.ContainsKey("Authorization"));

        await ctx.Sessions.DisconnectAsync("Rpc");
        Assert.Equal([2], loggedOut);
        Assert.False(ctx.Sessions.IsConnected("Rpc"));
    }

    [Fact]
    public void Plugin_names_must_be_namespaced() =>
        Assert.Throws<ArgumentException>(() => new DelegateAuthPlugin("OnPrem", (_, _) => Task.FromResult(new AuthResult("x"))));

    [Fact]
    public async Task Acquire_token_does_not_store_a_session()
    {
        var (_, ctx) = Setup(_ => FakeHttp.Json("""{"access_token":"one-off"}"""));
        var token = await ctx.Sessions.AcquireTokenAsync(new ConnectOptions { AuthScheme = AuthScheme.OAuth2ClientCredentials, TenantId = "t", ClientId = "a", ClientSecret = "s" }, "OAuth");
        Assert.Equal("one-off", token);
        Assert.False(ctx.Sessions.IsConnected("OAuth"));
    }
}
