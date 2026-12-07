namespace FosRest.Engine.Tests;

/// <summary>What Business Central's OData API needs from the engine.</summary>
public class ODataTests
{
    [Fact]
    public void A_quoted_key_doubles_its_quotes_and_a_bare_one_is_only_escaped()
    {
        var path = UriTools.ExpandPath("/features('{FeatureId}')/items({ItemId})", new Dictionary<string, string?> { ["FeatureId"] = "O'Brien", ["ItemId"] = "a b" });
        Assert.Equal("/features('O%27%27Brien')/items(a%20b)", path);
    }

    [Fact]
    public async Task Updates_and_deletes_send_the_engines_if_match_unless_the_caller_sends_one()
    {
        var http = new FakeHttp(_ => FakeHttp.Json("{}"));
        var context = FakeHttp.Context(http);
        context.Engines.Register(new EngineConfig { Name = "Bc", BaseUrl = "https://bc.test/", AuthScheme = AuthScheme.ApiKey, IfMatch = "*" });
        await context.Sessions.ConnectAsync("Bc", new ConnectOptions { ApiKey = "k" });

        foreach (var method in new[] { HttpMethod.Get, HttpMethod.Post, HttpMethod.Patch, HttpMethod.Put, HttpMethod.Delete })
            await context.Client.SendAsync(new FosRestRequest { Engine = "Bc", Method = method, Resource = "/customers(1)", Body = method == HttpMethod.Get || method == HttpMethod.Delete ? null : new System.Text.Json.Nodes.JsonObject() });
        await context.Client.SendAsync(new FosRestRequest { Engine = "Bc", Method = HttpMethod.Patch, Resource = "/customers(1)", Body = new System.Text.Json.Nodes.JsonObject(),
            Headers = new Dictionary<string, string> { ["If-Match"] = "W/\"etag\"" } });

        Assert.Equal([null, null, "*", "*", "*", "W/\"etag\""], http.Requests.Select(r => r.Headers.GetValueOrDefault("If-Match")));
    }

    [Fact]
    public async Task Connecting_fills_the_tenant_and_environment_in_the_base_url()
    {
        var http = new FakeHttp(_ => FakeHttp.Json("""{"value":[]}"""));
        var context = FakeHttp.Context(http);
        context.Engines.Register(new EngineConfig { Name = "Bc", BaseUrl = "https://bc.test/v2.0/{TenantId}/{Environment}/api", AuthScheme = AuthScheme.ApiKey });

        var missing = await Assert.ThrowsAsync<ArgumentException>(() => context.Sessions.ConnectAsync("Bc", new ConnectOptions { ApiKey = "k", TenantId = "contoso.onmicrosoft.com" }));
        Assert.Contains("-Environment", missing.Message, StringComparison.Ordinal);

        await context.Sessions.ConnectAsync("Bc", new ConnectOptions { ApiKey = "k", TenantId = "contoso.onmicrosoft.com", Environment = "Sandbox" });
        await context.Client.ListAsync(new FosRestRequest { Engine = "Bc", Resource = "/v2.0/companies" });

        Assert.Equal("https://bc.test/v2.0/contoso.onmicrosoft.com/Sandbox/api/v2.0/companies", http.Requests.Single().Url);
    }
}
