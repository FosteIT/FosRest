using System.Text.Json.Nodes;

namespace FosRest.Engine.Tests;

public class JsonRpcTests
{
    private static EngineConfig Engine(Func<JsonRpcConfig, JsonRpcConfig>? tweak = null) => new()
    {
        Name = "Fmg", BaseUrl = "https://fmg.test/", AuthScheme = AuthScheme.ApiKey, ItemsPaths = [],
        JsonRpc = tweak is null ? new JsonRpcConfig() : tweak(new JsonRpcConfig()),
    };

    private static FosRestContext Context(FakeHttp http, EngineConfig engine)
    {
        var context = FakeHttp.Context(http);
        context.Engines.Register(engine);
        return context;
    }

    /// <summary>A FortiManager answer: the result's status, and its data.</summary>
    private static HttpResponseMessage Answer(string? data, int code = 0, string message = "OK", string extra = "") =>
        FakeHttp.Json($$"""{"result":[{"status":{"code":{{code}},"message":"{{message}}"},"url":"/x"{{(data is null ? "" : $",\"data\":{data}")}}}],"id":1{{extra}}}""");

    private static JsonObject Envelope(RecordedRequest r) => JsonNode.Parse(r.Body!)!.AsObject();

    private sealed class Query : FosRestQuery
    {
        public JsonNode? Filter { get => GetValue<JsonNode>("filter"); set => SetValue("filter", value); }
        public IReadOnlyList<string>? Fields { get => GetValue<IReadOnlyList<string>>("fields"); set => SetValue("fields", value); }
        public int? Loadsub { get => GetValue<int?>("loadsub"); set => SetValue("loadsub", value); }
    }

    [Fact]
    public async Task Rest_shaped_requests_go_as_envelopes_and_come_back_as_their_data()
    {
        var http = new FakeHttp(r => Envelope(r)["method"]!.GetValue<string>() switch
        {
            "get" when Envelope(r)["params"]![0]!["url"]!.GetValue<string>().EndsWith("/address", StringComparison.Ordinal) => Answer("""[{"name":"a"},{"name":"b"}]"""),
            "get" => Answer("""{"name":"web"}"""),
            "delete" => Answer(null),
            _ => Answer("""{"name":"made"}"""),
        });
        var ctx = Context(http, Engine());
        await ctx.Sessions.ConnectAsync("Fmg", new ConnectOptions { ApiKey = "key" });
        const string list = "/pm/config/adom/root/obj/firewall/address";

        var items = await ctx.Client.ListAsync(new FosRestRequest { Engine = "Fmg", Resource = list });
        Assert.Equal(["a", "b"], items.Select(i => (string)i!["name"]!));
        var item = await ctx.Client.SendAsync(new FosRestRequest { Engine = "Fmg", Resource = list + "/web" });
        Assert.Equal("web", (string)item!["name"]!);
        var made = await ctx.Client.SendAsync(new FosRestRequest { Engine = "Fmg", Method = HttpMethod.Post, Resource = list, Body = new JsonObject { ["name"] = "n", ["subnet"] = "10.0.0.0/8" } });
        Assert.Equal("made", (string)made!["name"]!);
        await ctx.Client.SendAsync(new FosRestRequest { Engine = "Fmg", Method = HttpMethod.Put, Resource = list + "/web", Body = new JsonObject { ["comment"] = "c" } });
        await ctx.Client.SendAsync(new FosRestRequest { Engine = "Fmg", Method = HttpMethod.Delete, Resource = list + "/web" });
        await ctx.Client.SendAsync(new FosRestRequest { Engine = "Fmg", Method = HttpMethod.Post, Resource = list + "/web", RpcMethod = "clone", Body = new JsonObject { ["name"] = "web2" } });

        Assert.All(http.Requests, r =>
        {
            Assert.Equal(HttpMethod.Post, r.Method);
            Assert.Equal("https://fmg.test/jsonrpc", r.Url);
            // An API key goes in the header, not the envelope.
            Assert.Equal("Bearer key", r.Headers["Authorization"]);
            Assert.False(Envelope(r).ContainsKey("session"));
            Assert.Equal(1, (int)Envelope(r)["id"]!);
        });
        Assert.Equal(["get", "get", "add", "set", "delete", "clone"], http.Requests.Select(r => (string)Envelope(r)["method"]!));
        Assert.Equal(list, (string)Envelope(http.Requests[0])["params"]![0]!["url"]!);
        Assert.False(Envelope(http.Requests[0])["params"]![0]!.AsObject().ContainsKey("data"));
        Assert.Equal("""{"url":"/pm/config/adom/root/obj/firewall/address","data":{"name":"n","subnet":"10.0.0.0/8"}}""", Envelope(http.Requests[2])["params"]![0]!.ToJsonString());
        Assert.Equal(list + "/web", (string)Envelope(http.Requests[5])["params"]![0]!["url"]!);
    }

    [Fact]
    public async Task Query_parameters_are_params_fields_typed_and_names_keep_their_slashes_escaped()
    {
        var http = new FakeHttp(_ => Answer("[]"));
        var ctx = Context(http, Engine(r => r with { Envelope = new JsonObject { ["verbose"] = 1 } }));
        await ctx.Sessions.ConnectAsync("Fmg", new ConnectOptions { ApiKey = "key" });

        var query = new Query { Filter = new JsonArray("name", "==", "web"), Fields = ["name", "subnet"], Loadsub = 0 };
        await ctx.Client.ListAsync(new FosRestRequest { Engine = "Fmg", Resource = query.Apply("/pm/config/global/obj/firewall/address"), Query = query });
        // Without a typed query, the query string's values are text; a name given twice a list.
        await ctx.Client.ListAsync(new FosRestRequest { Engine = "Fmg", Resource = "/dvmdb/device?option=object%20member&fields=name&fields=ip" });
        // A subnet as a name: one segment, its slash escaped the way FortiManager reads it.
        await ctx.Client.SendAsync(new FosRestRequest { Engine = "Fmg", Resource = "/pm/config/adom/root/obj/firewall/address/" + Uri.EscapeDataString("10.0.0.0/24") });

        Assert.Equal("""{"url":"/pm/config/global/obj/firewall/address","filter":["name","==","web"],"fields":["name","subnet"],"loadsub":0}""",
            Envelope(http.Requests[0])["params"]![0]!.ToJsonString());
        Assert.Equal(1, (int)Envelope(http.Requests[0])["verbose"]!);
        Assert.Equal("""{"url":"/dvmdb/device","option":"object member","fields":["name","ip"]}""", Envelope(http.Requests[1])["params"]![0]!.ToJsonString());
        Assert.Equal(@"/pm/config/adom/root/obj/firewall/address/10.0.0.0\/24", (string)Envelope(http.Requests[2])["params"]![0]!["url"]!);
    }

    [Fact]
    public async Task Fixed_parameters_go_with_every_call_typed_as_params_fields_and_as_query_parameters_on_rest()
    {
        // FortiAnalyzer's apiver: 3, a number, beside whatever the caller asked for.
        var http = new FakeHttp(_ => Answer("[]"));
        var ctx = Context(http, Engine());
        await ctx.Sessions.ConnectAsync("Fmg", new ConnectOptions { ApiKey = "key" });
        var query = new Query { Loadsub = 0 };
        await ctx.Client.ListAsync(new FosRestRequest
        {
            Engine = "Fmg", Resource = query.Apply("/logview/adom/root/logsearch/7"), Query = query, FixedParameters = new JsonObject { ["apiver"] = 3 },
        });
        await ctx.Client.SendAsync(new FosRestRequest { Engine = "Fmg", Method = HttpMethod.Delete, Resource = "/logview/adom/root/logsearch/7", FixedParameters = new JsonObject { ["apiver"] = 3 } });
        Assert.Equal("""{"url":"/logview/adom/root/logsearch/7","loadsub":0,"apiver":3}""", Envelope(http.Requests[0])["params"]![0]!.ToJsonString());
        Assert.Equal("""{"url":"/logview/adom/root/logsearch/7","apiver":3}""", Envelope(http.Requests[1])["params"]![0]!.ToJsonString());

        var rest = new FakeHttp(_ => FakeHttp.Json("{}"));
        var restContext = FakeHttp.Context(rest);
        restContext.Engines.Register(new EngineConfig { Name = "Rest", BaseUrl = "https://api.test/", AuthScheme = AuthScheme.ApiKey, ItemsPaths = [] });
        await restContext.Sessions.ConnectAsync("Rest", new ConnectOptions { ApiKey = "key" });
        await restContext.Client.SendAsync(new FosRestRequest { Engine = "Rest", Resource = "/things?a=1", FixedParameters = new JsonObject { ["apiver"] = 3, ["kind"] = "x y" } });
        Assert.Equal("https://api.test/things?a=1&apiver=3&kind=x%20y", rest.Requests[0].Uri.AbsoluteUri);
    }

    [Fact]
    public async Task An_error_status_is_an_error_and_not_found_codes_can_be_empty()
    {
        var http = new FakeHttp(_ => Answer(null, -3, "Object does not exist"));
        var ctx = Context(http, Engine(r => r with { NotFoundCodes = [-3] }));
        await ctx.Sessions.ConnectAsync("Fmg", new ConnectOptions { ApiKey = "key" });

        var ex = await Assert.ThrowsAsync<FosRestJsonRpcException>(() => ctx.Client.SendAsync(new FosRestRequest { Engine = "Fmg", Resource = "/pm/config/global/obj/firewall/address/x" }));
        Assert.Equal("Fmg returned an error for get /pm/config/global/obj/firewall/address/x: Object does not exist (code -3)", ex.Message);
        Assert.Equal("-3", ex.ErrorCode);
        Assert.Equal("get", ex.RpcMethod);

        ctx.Engines.Register(Engine(r => r with { NotFoundCodes = [-3] }) with { NotFoundBehavior = NotFoundBehavior.EmptyResult });
        Assert.Null(await ctx.Client.SendAsync(new FosRestRequest { Engine = "Fmg", Resource = "/pm/config/global/obj/firewall/address/x" }));
    }

    [Fact]
    public async Task A_json_rpc_sign_in_puts_its_session_in_every_envelope_and_logs_out()
    {
        var http = new FakeHttp(r => (string)Envelope(r)["params"]![0]!["url"]! == "/sys/login/user"
            ? Answer(null, extra: ""","session":"s-123" """)
            : Answer("[]"));
        var ctx = Context(http, Engine() with { AuthScheme = AuthScheme.JsonRpcLogin });

        await ctx.Sessions.ConnectAsync("Fmg", new ConnectOptions { Username = "admin", Password = "pw", BaseUrl = "https://fmg2.test" });
        await ctx.Client.ListAsync(new FosRestRequest { Engine = "Fmg", Resource = "/dvmdb/adom" });
        await ctx.Sessions.DisconnectAsync("Fmg");

        Assert.Equal(["https://fmg2.test/jsonrpc"], http.Requests.Select(r => r.Url).Distinct());
        var login = Envelope(http.Requests[0]);
        Assert.Equal("exec", (string)login["method"]!);
        Assert.Equal("""{"url":"/sys/login/user","data":{"user":"admin","passwd":"pw"}}""", login["params"]![0]!.ToJsonString());
        Assert.False(login.ContainsKey("session"));
        Assert.Equal("s-123", (string)Envelope(http.Requests[1])["session"]!);
        Assert.False(http.Requests[1].Headers.ContainsKey("Authorization"));
        Assert.Equal("exec", (string)Envelope(http.Requests[2])["method"]!);
        Assert.Equal("/sys/logout", (string)Envelope(http.Requests[2])["params"]![0]!["url"]!);
        Assert.Equal("s-123", (string)Envelope(http.Requests[2])["session"]!);
    }

    [Fact]
    public async Task A_session_in_the_result_data_is_found_too_and_a_failed_sign_in_says_why()
    {
        var ok = true;
        var http = new FakeHttp(r => ok ? Answer("""{"session":"s-9"}""") : Answer(null, -11, "No permission for the resource"));
        var ctx = Context(http, Engine() with { AuthScheme = AuthScheme.JsonRpcLogin });

        await ctx.Sessions.ConnectAsync("Fmg", new ConnectOptions { Username = "admin", Password = "pw" });
        Assert.Equal("s-9", await ctx.Sessions.GetAccessTokenAsync("Fmg"));

        ok = false;
        var ex = await Assert.ThrowsAsync<FosRestAuthException>(() => ctx.Sessions.ConnectAsync("Fmg", new ConnectOptions { Username = "admin", Password = "bad" }));
        Assert.Contains("No permission for the resource (code -11)", ex.Message);
    }

    [Fact]
    public async Task An_oauth2_token_is_exchanged_for_a_session()
    {
        // FortiManager Cloud: a FortiCloud IAM password grant, then the access token for a session.
        var http = new FakeHttp(r => r.Url switch
        {
            "https://iam.test/token" => FakeHttp.Json("""{"access_token":"iam-token","expires_in":3600}"""),
            "https://fmg.test/p/forticloud_jsonrpc_login/" => FakeHttp.Json("""{"session":"cloud-session"}"""),
            _ => Answer("[]"),
        });
        var ctx = Context(http, Engine(r => r with { TokenExchangePath = "/p/forticloud_jsonrpc_login/" }) with
        {
            AuthScheme = AuthScheme.OAuth2Password, TokenUrl = "https://iam.test/token", TokenRequestJson = true,
        });

        await ctx.Sessions.ConnectAsync("Fmg", new ConnectOptions { Username = "api-user", Password = "pw", ClientId = "FortiManager" });
        await ctx.Client.ListAsync(new FosRestRequest { Engine = "Fmg", Resource = "/dvmdb/adom" });

        Assert.Equal("""{"access_token":"iam-token"}""", http.Requests[1].Body);
        Assert.Equal("cloud-session", (string)Envelope(http.Requests[2])["session"]!);
        Assert.False(http.Requests[2].Headers.ContainsKey("Authorization"));
    }

    [Fact]
    public void A_json_rpc_engine_survives_json()
    {
        var engine = Engine(r => r with { Envelope = new JsonObject { ["verbose"] = 1 }, NotFoundCodes = [-3] });
        var copy = EngineConfig.FromJson(engine.ToJson());
        Assert.Equal("/sys/login/user", copy.JsonRpc!.LoginUrl);
        Assert.Equal(1, (int)copy.JsonRpc.Envelope!["verbose"]!);
        Assert.Equal([-3L], copy.JsonRpc.NotFoundCodes);
        Assert.Equal("update", copy.JsonRpc.Methods["PATCH"]);
    }
}
