using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using System.Web;

namespace FosRest.Engine.Tests;

/// <summary>A device code connect without a client ID finding or making the engine's app registration through Graph.</summary>
public sealed class AppRegistrationTests : IDisposable
{
    private const string Resource = "996def3d-b36c-4153-8607-a6fd3c01b89f";
    private readonly string _cache = Path.Combine(Path.GetTempPath(), $"fosrest-apps-{Guid.NewGuid():N}.json");
    private readonly string _tokens = Path.Combine(Path.GetTempPath(), $"fosrest-sign-ins-{Guid.NewGuid():N}.dat");

    public void Dispose()
    {
        foreach (var file in new[] { _cache, _tokens }) if (File.Exists(file)) File.Delete(file);
    }

    private static readonly EngineConfig Bc = new()
    {
        Name = "BC",
        BaseUrl = "https://bc.test/v2.0/{TenantId}/{Environment}/api",
        AuthScheme = AuthScheme.OAuth2RefreshToken,
        TokenUrl = "https://login.test/{TenantId}/oauth2/v2.0/token",
        DefaultScope = "https://bc.test/.default",
        AppRegistration = new AppRegistrationConfig { DisplayName = "Fos Test App", ResourceAppId = Resource },
    };

    /// <summary>Entra and Graph as they answer a tenant: <paramref name="appExists"/> already has the app (and its consent).</summary>
    private sealed class FakeTenant(bool appExists)
    {
        public bool AppExists = appExists;
        public int UnknownClientAnswers;
        public string AppId = "app-1";

        public HttpResponseMessage Respond(RecordedRequest r)
        {
            if (r.Uri.Host == "login.test")
            {
                var form = HttpUtility.ParseQueryString(r.Body ?? "");
                var graph = form["client_id"] == "14d82eec-204b-4c2f-b7e8-296a70dab67e";
                if (r.Uri.AbsolutePath.EndsWith("/devicecode", StringComparison.Ordinal))
                {
                    if (!graph && UnknownClientAnswers > 0)
                    {
                        UnknownClientAnswers--;
                        return FakeHttp.Json("""{"error":"unauthorized_client","error_description":"AADSTS700016: Application with identifier 'x' was not found in the directory."}""", HttpStatusCode.BadRequest);
                    }
                    return FakeHttp.Json("""{"device_code":"dc","user_code":"ABC","verification_uri":"https://login.test/device","interval":0,"expires_in":60}""");
                }
                return graph
                    ? FakeHttp.Json($$"""{"access_token":"{{Jwt("tid-1")}}","expires_in":3600}""")
                    : FakeHttp.Json("""{"access_token":"bc","refresh_token":"r","expires_in":3600}""");
            }
            if (r.Uri.Host == "graph.microsoft.com")
            {
                var path = r.Uri.AbsolutePath + Uri.UnescapeDataString(r.Uri.Query);
                if (r.Method == HttpMethod.Get && path.Contains($"appId eq '{Resource}'"))
                    return FakeHttp.Json($$"""{"value":[{"id":"bc-sp","appId":"{{Resource}}","displayName":"Dynamics 365 Business Central","oauth2PermissionScopes":[{"id":"scope-1","value":"user_impersonation","isEnabled":true}]}]}""");
                if (r.Method == HttpMethod.Get && path.StartsWith("/v1.0/applications", StringComparison.Ordinal))
                    return FakeHttp.Json(AppExists
                        ? $$"""{"value":[{"id":"obj-1","appId":"{{AppId}}","isFallbackPublicClient":true,"requiredResourceAccess":[{"resourceAppId":"{{Resource}}","resourceAccess":[{"id":"scope-1","type":"Scope"}]}]}]}"""
                        : """{"value":[]}""");
                if (r.Method == HttpMethod.Post && path == "/v1.0/applications") { AppExists = true; return FakeHttp.Json($$"""{"id":"obj-1","appId":"{{AppId}}"}""", HttpStatusCode.Created); }
                if (r.Method == HttpMethod.Get && path.Contains("/v1.0/servicePrincipals") && path.Contains($"appId eq '{AppId}'"))
                    return FakeHttp.Json("""{"value":[]}""");
                if (r.Method == HttpMethod.Patch && path == "/v1.0/applications/obj-1") return new HttpResponseMessage(HttpStatusCode.NoContent);
                if (r.Method == HttpMethod.Post && path == "/v1.0/servicePrincipals") return FakeHttp.Json("""{"id":"app-sp"}""", HttpStatusCode.Created);
                if (r.Method == HttpMethod.Get && path.StartsWith("/v1.0/oauth2PermissionGrants", StringComparison.Ordinal)) return FakeHttp.Json("""{"value":[]}""");
                if (r.Method == HttpMethod.Post && path == "/v1.0/oauth2PermissionGrants") return FakeHttp.Json("""{"id":"grant-1"}""", HttpStatusCode.Created);
            }
            return FakeHttp.Json("""{"error":{"message":"unexpected"}}""", HttpStatusCode.NotFound);
        }
    }

    /// <summary>Every delay over at once, recording how long it was meant to be.</summary>
    private sealed class InstantTime : TimeProvider
    {
        public List<TimeSpan> Delays { get; } = [];
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            if (dueTime > TimeSpan.Zero && dueTime != Timeout.InfiniteTimeSpan) lock (Delays) Delays.Add(dueTime);
            return base.CreateTimer(callback, state, dueTime == Timeout.InfiniteTimeSpan ? dueTime : TimeSpan.Zero, period);
        }
    }

    internal static string Jwt(string tenant) =>
        "e30." + Convert.ToBase64String(Encoding.UTF8.GetBytes($$"""{"tid":"{{tenant}}"}""")).TrimEnd('=').Replace('+', '-').Replace('/', '_') + ".sig";

    private (FakeHttp Http, FosRestContext Context, InstantTime Time) Setup(FakeTenant tenant, bool interactive = true)
    {
        var http = new FakeHttp(tenant.Respond);
        var time = new InstantTime();
        var ctx = new FosRestContext(new FosRestContextOptions
        {
            Handler = http, Host = NullFosRestHost.Instance, Time = time, Interactive = interactive, AppRegistrationCache = _cache,
            // No browser: the device code fallback, which the fake answers.
            OpenBrowser = _ => false, TokenCache = _tokens,
        });
        ctx.Engines.Register(Bc);
        return (http, ctx, time);
    }

    private static List<RecordedRequest> Writes(FakeHttp http) =>
        http.Requests.Where(r => r.Uri.Host == "graph.microsoft.com" && r.Method != HttpMethod.Get).ToList();

    [Fact]
    public async Task No_client_id_makes_the_app_and_signs_in_as_it_in_the_graph_sign_ins_tenant()
    {
        var (http, ctx, _) = Setup(new FakeTenant(appExists: false));

        var session = await ctx.Sessions.ConnectAsync("BC", new ConnectOptions { Environment = "Sandbox" }, new RecordingHost());

        Assert.Equal("https://bc.test/v2.0/tid-1/Sandbox/api", session.BaseUrl);
        Assert.True(session.HasRefreshToken);
        // Graph first, signed in through "organizations", then BC as the new app in the tenant Graph said.
        Assert.Equal("https://login.test/organizations/oauth2/v2.0/devicecode", http.Requests[0].Url);
        var bcCode = http.Requests.Last(r => r.Uri.AbsolutePath.EndsWith("/devicecode", StringComparison.Ordinal));
        Assert.Equal("https://login.test/tid-1/oauth2/v2.0/devicecode", bcCode.Url);
        var form = HttpUtility.ParseQueryString(bcCode.Body!);
        Assert.Equal("app-1", form["client_id"]);
        Assert.Equal("https://bc.test/.default offline_access", form["scope"]);

        var writes = Writes(http);
        Assert.Equal(["/v1.0/applications", "/v1.0/servicePrincipals", "/v1.0/oauth2PermissionGrants"], writes.Select(w => w.Uri.AbsolutePath));
        var app = JsonNode.Parse(writes[0].Body!)!;
        Assert.Equal("Fos Test App", (string?)app["displayName"]);
        Assert.True((bool)app["isFallbackPublicClient"]!);
        Assert.Equal("http://localhost", (string?)app["publicClient"]!["redirectUris"]![0]);
        Assert.Equal("scope-1", (string?)app["requiredResourceAccess"]![0]!["resourceAccess"]![0]!["id"]);
        var grant = JsonNode.Parse(writes[2].Body!)!;
        Assert.Equal("AllPrincipals", (string?)grant["consentType"]);
        Assert.Equal("user_impersonation", (string?)grant["scope"]);
    }

    [Fact]
    public async Task The_client_id_is_remembered_so_the_next_connect_skips_graph()
    {
        var tenant = new FakeTenant(appExists: true);
        var (_, first, _) = Setup(tenant);
        await first.Sessions.ConnectAsync("BC", new ConnectOptions { TenantId = "contoso.onmicrosoft.com", Environment = "Production" }, new RecordingHost());

        // A new process: by the domain given, and with no tenant at all (the only one remembered).
        foreach (var tenantId in new[] { "contoso.onmicrosoft.com", null })
        {
            var (http, ctx, _) = Setup(tenant);
            var session = await ctx.Sessions.ConnectAsync("BC", new ConnectOptions { TenantId = tenantId, Environment = "Production" }, new RecordingHost());
            Assert.DoesNotContain(http.Requests, r => r.Uri.Host == "graph.microsoft.com");
            Assert.Equal("app-1", HttpUtility.ParseQueryString(http.Requests[0].Body!)["client_id"]);
            Assert.Equal($"https://bc.test/v2.0/{tenantId ?? "tid-1"}/Production/api", session.BaseUrl);
        }
    }

    [Fact]
    public async Task An_existing_app_with_consent_is_only_read()
    {
        var tenant = new FakeTenant(appExists: true);
        var (http, ctx, _) = Setup(tenant);
        await ctx.Sessions.ConnectAsync("BC", new ConnectOptions { Environment = "Production" }, new RecordingHost());
        // The app's service principal and grant are missing in the fake, so only those are made; the app only gets the
        // browser sign-in's redirect it lacked.
        var app = Assert.Single(Writes(http), w => w.Uri.AbsolutePath.StartsWith("/v1.0/applications", StringComparison.Ordinal));
        Assert.Equal(HttpMethod.Patch, app.Method);
        Assert.Equal("http://localhost", (string?)JsonNode.Parse(app.Body!)!["publicClient"]!["redirectUris"]![0]);
    }

    [Fact]
    public async Task A_new_app_entra_doesnt_know_yet_is_waited_for()
    {
        var tenant = new FakeTenant(appExists: false) { UnknownClientAnswers = 2 };
        var (_, ctx, time) = Setup(tenant);
        var host = new RecordingHost();

        var session = await ctx.Sessions.ConnectAsync("BC", new ConnectOptions { Environment = "Production" }, host);

        Assert.True(session.HasRefreshToken);
        Assert.Equal(2, time.Delays.Count(d => d == TimeSpan.FromSeconds(10)));
        Assert.Contains(host.Information, m => m.Contains("doesn't know the new app registration yet"));
    }

    [Fact]
    public async Task A_remembered_app_since_deleted_is_found_or_made_again()
    {
        File.WriteAllText(_cache, """{"tid-1|fos test app":{"tenantId":"tid-1","clientId":"gone","loopback":true}}""");
        var tenant = new FakeTenant(appExists: false) { UnknownClientAnswers = 1 };
        var (http, ctx, _) = Setup(tenant);

        await ctx.Sessions.ConnectAsync("BC", new ConnectOptions { TenantId = "tid-1", Environment = "Production" }, new RecordingHost());

        var codes = http.Requests.Where(r => r.Uri.AbsolutePath.EndsWith("/devicecode", StringComparison.Ordinal))
            .Select(r => HttpUtility.ParseQueryString(r.Body!)["client_id"]).ToList();
        // The remembered app checked and found gone, Graph, then the new app checked and signed in to.
        Assert.Equal(["gone", "14d82eec-204b-4c2f-b7e8-296a70dab67e", "app-1", "app-1"], codes);
        Assert.Contains("app-1", File.ReadAllText(_cache));
    }

    [Fact]
    public async Task Not_interactive_and_nothing_remembered_asks_for_a_client_id()
    {
        var (_, ctx, _) = Setup(new FakeTenant(appExists: true), interactive: false);
        await Assert.ThrowsAnyAsync<FosRestException>(() => ctx.Sessions.ConnectAsync("BC", new ConnectOptions { Environment = "Production" }));
    }

    [Fact]
    public void The_tenant_is_read_from_the_token()
    {
        Assert.Equal("tid-1", AppRegistrar.TenantOf(Jwt("tid-1")));
        Assert.Null(AppRegistrar.TenantOf("not-a-jwt"));
    }
}
