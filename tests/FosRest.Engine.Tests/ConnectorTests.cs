namespace FosRest.Engine.Tests;

public class ConnectorTests
{
    private static readonly EngineConfig Hosted = new()
    {
        Name = "Hosted", BaseUrl = "https://{host}", AuthScheme = AuthScheme.Basic, AuthHeaderValueTemplate = "Basic {0}",
    };

    [Fact]
    public async Task A_context_connects_on_demand_once_however_many_requests_wait()
    {
        var http = new FakeHttp(_ => FakeHttp.Json("{}"));
        var asked = 0;
        using var context = new FosRestContext(new FosRestContextOptions
        {
            Handler = http,
            Host = NullFosRestHost.Instance,
            Connector = async (engine, ct) =>
            {
                Interlocked.Increment(ref asked);
                await Task.Delay(20, ct);
                return new ConnectOptions { BaseUrl = "https://acme.test", Username = "u", Password = "p" };
            },
        });
        context.Engines.Register(Hosted);

        await Task.WhenAll(Enumerable.Range(0, 10).Select(_ => context.Client.SendAsync(new FosRestRequest { Engine = "Hosted", Resource = "/x" })));

        Assert.Equal(1, asked);
        Assert.All(http.Requests, r => Assert.Equal("https://acme.test/x", r.Url));
        await context.Sessions.DisconnectAsync("Hosted");
        await context.Client.SendAsync(new FosRestRequest { Engine = "Hosted", Resource = "/x" });
        Assert.Equal(2, asked);
    }

    [Fact]
    public async Task A_connector_with_nothing_for_the_engine_leaves_the_usual_error()
    {
        using var context = new FosRestContext(new FosRestContextOptions
        {
            Handler = new FakeHttp(_ => FakeHttp.Json("{}")), Host = NullFosRestHost.Instance, Connector = (_, _) => ValueTask.FromResult<ConnectOptions?>(null),
        });
        context.Engines.Register(Hosted);
        var ex = await Assert.ThrowsAsync<FosRestException>(() => context.Client.SendAsync(new FosRestRequest { Engine = "Hosted", Resource = "/x" }));
        Assert.StartsWith("No active session for engine 'Hosted'", ex.Message);
    }

    [Fact]
    public async Task A_context_that_isnt_interactive_refuses_device_code_sign_in()
    {
        var http = new FakeHttp(_ => FakeHttp.Json("{}"));
        using var context = new FosRestContext(new FosRestContextOptions { Handler = http, Host = NullFosRestHost.Instance, Interactive = false });
        context.Engines.Register(new EngineConfig { Name = "OAuth", BaseUrl = "https://api.test", AuthScheme = AuthScheme.OAuth2RefreshToken, TokenUrl = "https://login.test/token" });

        // No refresh token: the engine's default would fall back to device code and wait for someone to sign in.
        var ex = await Assert.ThrowsAsync<FosRestException>(() => context.Sessions.ConnectAsync("OAuth", new ConnectOptions { ClientId = "app" }));
        Assert.Contains("isn't interactive", ex.Message);
        Assert.Empty(http.Requests);
    }

    [Fact]
    public async Task Requests_go_through_the_http_client_factory_when_there_is_one()
    {
        var http = new FakeHttp(_ => FakeHttp.Json("{}"));
        var created = new List<bool>();
        using var context = new FosRestContext(new FosRestContextOptions
        {
            Host = NullFosRestHost.Instance,
            HttpClientFactory = skip => { created.Add(skip); return new HttpClient(http, disposeHandler: false); },
        });
        context.Engines.Register(new EngineConfig { Name = "Open", BaseUrl = "https://open.test" });
        context.Engines.Register(new EngineConfig { Name = "Appliance", BaseUrl = "https://appliance.test", SkipCertificateCheck = true });

        await context.Client.SendAsync(new FosRestRequest { Engine = "Open", Resource = "/a" });
        await context.Client.SendAsync(new FosRestRequest { Engine = "Appliance", Resource = "/b" });

        Assert.Equal([false, true], created);
        Assert.Equal(["https://open.test/a", "https://appliance.test/b"], http.Requests.Select(r => r.Url));
    }

    [Fact]
    public async Task A_session_can_skip_the_certificate_check_its_engine_keeps()
    {
        var http = new FakeHttp(_ => FakeHttp.Json("{}"));
        var created = new List<bool>();
        using var context = new FosRestContext(new FosRestContextOptions
        {
            Host = NullFosRestHost.Instance,
            HttpClientFactory = skip => { created.Add(skip); return new HttpClient(http, disposeHandler: false); },
        });
        context.Engines.Register(new EngineConfig { Name = "Console", BaseUrl = "https://{console}", AuthScheme = AuthScheme.ApiKey, AuthHeaderName = "X-API-Key", AuthHeaderValueTemplate = "{0}" });

        await context.Sessions.ConnectAsync("Console", new ConnectOptions { ApiKey = "k", BaseUrl = "https://192.168.1.1", SkipCertificateCheck = true });
        await context.Client.SendAsync(new FosRestRequest { Engine = "Console", Resource = "/proxy/network/integration/v1/sites" });
        Assert.True(context.Sessions.Get("Console")!.SkipCertificateCheck);

        await context.Sessions.ConnectAsync("Console", new ConnectOptions { ApiKey = "k", BaseUrl = "https://api.test/v1/connector/consoles/abc" });
        await context.Client.SendAsync(new FosRestRequest { Engine = "Console", Resource = "/proxy/network/integration/v1/sites" });

        // Connecting and the request each take a client: the local session's skip the check, the connector's don't.
        Assert.Equal([true, true, false, false], created);
        Assert.Equal(["https://192.168.1.1/proxy/network/integration/v1/sites", "https://api.test/v1/connector/consoles/abc/proxy/network/integration/v1/sites"],
            http.Requests.Select(r => r.Url));
        Assert.False(context.Engines.TryGet("Console", out var config) && config.SkipCertificateCheck);
    }
}
