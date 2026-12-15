using System.Net;
using System.Text.Json.Nodes;

namespace FosRest.Engine.Tests;

public class FosRestClientTests
{
    private static EngineConfig Engine(Func<EngineConfig, EngineConfig>? tweak = null)
    {
        var engine = new EngineConfig { Name = "Test", BaseUrl = "https://api.test/", AuthScheme = AuthScheme.ApiKey, AuthHeaderValueTemplate = "{0}", AuthHeaderName = "X-Key" };
        return tweak is null ? engine : tweak(engine);
    }

    private static async Task<(FakeHttp Http, FosRestContext Context)> Connected(EngineConfig engine, Func<RecordedRequest, HttpResponseMessage> respond)
    {
        var http = new FakeHttp(respond);
        var context = FakeHttp.Context(http);
        context.Engines.Register(engine);
        await context.Sessions.ConnectAsync(engine.Name, new ConnectOptions { ApiKey = "secret" });
        return (http, context);
    }

    private static FosRestRequest Get(string resource) => new() { Engine = "Test", Resource = resource };

    [Fact]
    public async Task Downloads_a_file_answer_with_its_type_and_name()
    {
        var (http, ctx) = await Connected(Engine(), _ =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([0x89, 0x50, 0x4E, 0x47]) };
            response.Content.Headers.ContentType = new("image/png");
            response.Content.Headers.ContentDisposition = new("attachment") { FileName = "\"../snap shot.png\"" };
            return response;
        });

        var file = await ctx.Client.DownloadAsync(Get("/cameras/c1/snapshot"));

        Assert.NotNull(file);
        Assert.Equal([0x89, 0x50, 0x4E, 0x47], file.Content);
        Assert.Equal("image/png", file.ContentType);
        Assert.Equal("snap shot.png", file.FileName);   // the name alone, never a path
        Assert.Equal("secret", http.Requests[0].Headers["X-Key"]);
        var path = Path.Combine(Path.GetTempPath(), $"fosrest-download-{Guid.NewGuid():N}.png");
        try
        {
            await file.SaveAsync(path);
            Assert.Equal(file.Content, await File.ReadAllBytesAsync(path));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task Follows_body_next_links_and_unwraps_items()
    {
        var (http, ctx) = await Connected(Engine(e => e with { NextLinkPath = ["@odata.nextLink"] }), r => r.Url.Contains("page2")
            ? FakeHttp.Json("""{"value":[{"id":3}]}""")
            : FakeHttp.Json("""{"value":[{"id":1},{"id":2}],"@odata.nextLink":"https://api.test/things?page2"}"""));

        var items = await ctx.Client.ListAsync(Get("/things"));

        Assert.Equal([1, 2, 3], items.Select(i => (int)i!["id"]!));
        Assert.Equal("https://api.test/things", http.Requests[0].Url);
        Assert.All(http.Requests, r => Assert.Equal("secret", r.Headers["X-Key"]));
    }

    [Fact]
    public async Task Relative_next_link_gets_the_base_url()
    {
        var (http, ctx) = await Connected(Engine(e => e with { NextLinkPath = ["links", "next", "uri"], NextLinkIsRelative = true, ItemsPaths = ["items"] }),
            r => r.Url.Contains("seek")
                ? FakeHttp.Json("""{"items":[{"id":2}]}""")
                : FakeHttp.Json("""{"items":[{"id":1}],"links":{"next":{"uri":"/things?seek=1"}}}"""));

        var items = await ctx.Client.ListAsync(Get("things"));

        Assert.Equal(2, items.Count);
        Assert.Equal("https://api.test/things?seek=1", http.Requests[1].Url);
    }

    [Fact]
    public async Task Follows_link_header_over_bare_arrays()
    {
        var (_, ctx) = await Connected(Engine(e => e with { ItemsPaths = [], NextLinkHeaderName = "Link" }), r =>
        {
            var page = r.Url.Contains("startingAfter=2") ? 2 : 1;
            var response = FakeHttp.Json(page == 1 ? """[{"id":1},{"id":2}]""" : """[{"id":3}]""");
            if (page == 1) response.Headers.TryAddWithoutValidation("Link", "<https://api.test/x?a=1,2>; rel=\"first\", <https://api.test/x?startingAfter=2>; rel=\"next\"");
            return response;
        });

        var items = await ctx.Client.ListAsync(Get("x"));

        Assert.Equal([1, 2, 3], items.Select(i => (int)i!["id"]!));
    }

    [Fact]
    public async Task Follows_a_bare_url_next_page_header_over_partial_content()
    {
        // TOPdesk incidents: a bare array, 206 while there is more, the next page's URL alone in X-Next-Page-Url.
        var (http, ctx) = await Connected(Engine(e => e with { ItemsPaths = ["results"], NextLinkHeaderName = "X-Next-Page-Url" }), r =>
        {
            if (r.Url.Contains("pageStart=2")) return FakeHttp.Json("""[{"id":3}]""");
            var partial = FakeHttp.Json("""[{"id":1},{"id":2}]""", HttpStatusCode.PartialContent);
            partial.Headers.TryAddWithoutValidation("X-Next-Page-Url", "/tas/api/incidents?pageStart=2&pageSize=2");
            return partial;
        });

        var items = await ctx.Client.ListAsync(Get("/tas/api/incidents?pageSize=2"));

        Assert.Equal([1, 2, 3], items.Select(i => (int)i!["id"]!));
        Assert.Equal("https://api.test/tas/api/incidents?pageStart=2&pageSize=2", http.Requests[1].Url);
    }

    [Fact]
    public async Task Partial_content_without_a_link_pages_by_the_operations_offset_parameter()
    {
        // TOPdesk operator groups: a bare array, 206 while there is more, and no next link - the caller raises start.
        var (http, ctx) = await Connected(Engine(e => e with { ItemsPaths = ["results"], NextLinkHeaderName = "X-Next-Page-Url" }), r =>
            !r.Url.Contains("start=")
                ? FakeHttp.Json("""[{"id":1},{"id":2}]""", HttpStatusCode.PartialContent)
                : r.Query("start") == "2" ? FakeHttp.Json("""[{"id":3}]""", HttpStatusCode.PartialContent)
                : FakeHttp.Json("[]"));

        var items = await ctx.Client.ListAsync(new FosRestRequest { Engine = "Test", Resource = "/tas/api/operatorgroups?page_size=2", OffsetParameter = "start" });

        Assert.Equal([1, 2, 3], items.Select(i => (int)i!["id"]!));
        Assert.Equal(["https://api.test/tas/api/operatorgroups?page_size=2", "https://api.test/tas/api/operatorgroups?page_size=2&start=2", "https://api.test/tas/api/operatorgroups?page_size=2&start=3"],
            http.Requests.Select(r => r.Url));

        var host = new RecordingHost();
        Assert.Equal(2, (await ctx.Client.ListAsync(Get("/tas/api/operatorgroups"), host)).Count);
        Assert.Contains(host.Warnings, w => w.Contains("206 Partial Content"));
    }

    [Fact]
    public async Task Relative_body_next_link_resolves_against_the_current_page()
    {
        // TOPdesk changes: { results, next } with a host-relative next link.
        var (http, ctx) = await Connected(Engine(e => e with { ItemsPaths = ["results"], NextLinkPath = ["next"] }), r => r.Url.Contains("cursor")
            ? FakeHttp.Json("""{"results":[{"id":2}]}""")
            : FakeHttp.Json("""{"results":[{"id":1}],"next":"/tas/api/operatorChanges?cursor=abc"}""", HttpStatusCode.PartialContent));

        Assert.Equal(2, (await ctx.Client.ListAsync(Get("tas/api/operatorChanges"))).Count);
        Assert.Equal("https://api.test/tas/api/operatorChanges?cursor=abc", http.Requests[1].Url);
    }

    [Fact]
    public async Task Session_base_url_replaces_the_engines()
    {
        var http = new FakeHttp(_ => FakeHttp.Json("[]"));
        var ctx = FakeHttp.Context(http);
        ctx.Engines.Register(new EngineConfig { Name = "Tenant", BaseUrl = "https://{host}", AuthScheme = AuthScheme.Basic, AuthHeaderValueTemplate = "Basic {0}" });

        var noHost = await Assert.ThrowsAsync<FosRestException>(() => ctx.Client.SendAsync(new FosRestRequest { Engine = "Tenant", Resource = "x", AccessToken = "t" }));
        Assert.Contains("connect with a base URL", noHost.Message);

        var session = await ctx.Sessions.ConnectAsync("Tenant", new ConnectOptions { Username = "u", Password = "p", BaseUrl = "https://acme.topdesk.net/" });
        await ctx.Client.SendAsync(new FosRestRequest { Engine = "Tenant", Resource = "/tas/api/incidents" });

        Assert.Equal("https://acme.topdesk.net", session.BaseUrl);
        Assert.Equal("https://acme.topdesk.net/tas/api/incidents", http.Requests[0].Url);
        await Assert.ThrowsAsync<ArgumentException>(() => ctx.Sessions.ConnectAsync("Tenant", new ConnectOptions { Username = "u", Password = "p", BaseUrl = "acme.topdesk.net" }));
    }

    [Fact]
    public async Task Computed_paging_stops_at_total_count()
    {
        var (http, ctx) = await Connected(Engine(e => e with { ItemsPaths = ["result"], PageParamName = "page", TotalCountPath = ["result_info", "total_count"] }), r =>
        {
            var page = int.Parse(r.Query("page"));
            return FakeHttp.Json($$$"""{"result":[{"p":{{{page}}}},{"p":{{{page}}}}],"result_info":{"total_count":5}}""");
        });

        var items = await ctx.Client.ListAsync(Get("zones?per_page=2"));

        // 2 + 2 + 2 >= 5 after page 3: exactly three requests, every one keeping the caller's own parameter.
        Assert.Equal(6, items.Count);
        Assert.Equal(["1", "2", "3"], http.Requests.Select(r => r.Query("page")));
        Assert.All(http.Requests, r => Assert.Equal("2", r.Query("per_page")));
    }

    [Fact]
    public async Task Computed_paging_without_total_stops_at_first_empty_page()
    {
        var (http, ctx) = await Connected(Engine(e => e with { ItemsPaths = ["data"], PageParamName = "page", PageStartValue = 0 }),
            r => FakeHttp.Json(r.Query("page") == "2" ? """{"data":[]}""" : """{"data":[{}]}"""));

        var items = await ctx.Client.ListAsync(Get("x"));

        Assert.Equal(2, items.Count);
        Assert.Equal(["0", "1", "2"], http.Requests.Select(r => r.Query("page")));
    }

    [Fact]
    public async Task Cursor_paging_reads_next_value_from_response()
    {
        var (http, ctx) = await Connected(Engine(e => e with { ItemsPaths = ["data"], PageParamName = "nextToken", PageValuePath = ["nextToken"] }),
            r => FakeHttp.Json(r.QueryOrNull("nextToken") switch
            {
                null => """{"data":[{}],"nextToken":"abc"}""",
                _ => """{"data":[{}],"nextToken":null}""",
            }));

        var items = await ctx.Client.ListAsync(Get("x"));

        Assert.Equal(2, items.Count);
        // No cursor to start from: the first request has none.
        Assert.Equal([null, "abc"], http.Requests.Select(r => r.QueryOrNull("nextToken")));
    }

    [Fact]
    public async Task Offset_paging_raises_the_offset_until_the_total_has_arrived()
    {
        var (http, ctx) = await Connected(Engine(e => e with { ItemsPaths = ["data"], TotalCountPath = ["totalCount"] }),
            r => FakeHttp.Json((r.QueryOrNull("offset") ?? "0") switch
            {
                "0" => """{"offset":0,"limit":2,"count":2,"totalCount":5,"data":[{"i":1},{"i":2}]}""",
                "2" => """{"offset":2,"limit":2,"count":2,"totalCount":5,"data":[{"i":3},{"i":4}]}""",
                _ => """{"offset":4,"limit":2,"count":1,"totalCount":5,"data":[{"i":5}]}""",
            }));

        var items = await ctx.Client.ListAsync(new FosRestRequest { Engine = "Test", Resource = "/v1/sites", OffsetParameter = "offset" });

        Assert.Equal([1, 2, 3, 4, 5], items.Select(i => (int)i!["i"]!));
        Assert.Equal([null, "2", "4"], http.Requests.Select(r => r.QueryOrNull("offset")));
    }

    [Fact]
    public async Task A_result_path_unwraps_single_responses_and_leaves_lists_alone()
    {
        var (_, ctx) = await Connected(Engine(e => e with { ItemsPaths = ["result"], ResultPath = ["result"] }),
            r => FakeHttp.Json(r.Uri.AbsolutePath.EndsWith("/zones")
                ? """{"success":true,"errors":[],"result":[{"id":"a"},{"id":"b"}],"result_info":{"total_count":2}}"""
                : """{"success":true,"errors":[],"result":{"id":"a","name":"example.com"}}"""));

        var zone = await ctx.Client.SendAsync(Get("/zones/a"));
        Assert.Equal("example.com", (string)zone!["name"]!);
        Assert.Equal(["a", "b"], (await ctx.Client.ListAsync(Get("/zones"))).Select(z => (string)z!["id"]!));
        // A singleton read as a list: the resource, not the envelope.
        Assert.Equal("example.com", (string)Assert.Single(await ctx.Client.ListAsync(Get("/zones/a/settings")))!["name"]!);
    }

    [Fact]
    public async Task A_get_by_id_answered_with_a_list_of_one_returns_the_item()
    {
        // FortiOS: { results: [ {...} ] } for a get by id, and a write's answer as it comes.
        var (_, ctx) = await Connected(Engine(e => e with { ItemsPaths = ["results"], ResultPath = ["results"], SingleResultInArray = true }),
            r => FakeHttp.Json(r.Method == HttpMethod.Get
                ? """{"http_method":"GET","results":[{"name":"web"}],"status":"success"}"""
                : """{"http_method":"POST","results":[{"a":1},{"a":2}],"status":"success"}"""));

        Assert.Equal("web", (string)(await ctx.Client.SendAsync(Get("/api/v2/cmdb/firewall/address/web")))!["name"]!);
        Assert.Equal(2, ((System.Text.Json.Nodes.JsonArray)(await ctx.Client.SendAsync(new FosRestRequest { Engine = "Test", Resource = "/x", Method = HttpMethod.Post }))!).Count);
        Assert.Equal(["web"], (await ctx.Client.ListAsync(Get("/api/v2/cmdb/firewall/address"))).Select(a => (string)a!["name"]!));
    }

    [Fact]
    public async Task Single_item_page_stays_a_list_item()
    {
        var (_, ctx) = await Connected(Engine(), _ => FakeHttp.Json("""{"value":[{"id":1}]}"""));
        var items = await ctx.Client.ListAsync(Get("x"));
        Assert.Single(items);
        Assert.Equal(1, (int)items[0]!["id"]!);
    }

    [Fact]
    public async Task Empty_list_yields_nothing_not_the_envelope()
    {
        var (_, ctx) = await Connected(Engine(), _ => FakeHttp.Json("""{"@odata.context":"x","value":[]}"""));
        Assert.Empty(await ctx.Client.ListAsync(Get("x")));
    }

    [Fact]
    public async Task Single_resource_yields_the_body()
    {
        var (_, ctx) = await Connected(Engine(), _ => FakeHttp.Json("""{"id":"u1","displayName":"A"}"""));
        var item = Assert.Single(await ctx.Client.ListAsync(Get("users/u1")));
        Assert.Equal("A", (string)item!["displayName"]!);
    }

    [Fact]
    public async Task Empty_count_means_empty_result()
    {
        var (_, ctx) = await Connected(Engine(e => e with { ItemsPaths = ["items"], EmptyCountPath = ["totalCount"] }), _ => FakeHttp.Json("""{"totalCount":0}"""));
        Assert.Empty(await ctx.Client.ListAsync(Get("x")));
    }

    [Fact]
    public async Task Empty_body_yields_nothing()
    {
        var (_, ctx) = await Connected(Engine(), _ => new HttpResponseMessage(HttpStatusCode.NoContent));
        Assert.Empty(await ctx.Client.ListAsync(new FosRestRequest { Engine = "Test", Method = HttpMethod.Delete, Resource = "x/1" }));
    }

    [Theory]
    [InlineData("""{"error":{"code":"Bad","message":"Nope"}}""", new[] { "error", "message" }, "Nope")]
    [InlineData("""{"errors":[{"code":1,"message":"one"},{"code":2,"message":"two"}]}""", new[] { "errors", "message" }, "one; two")]
    [InlineData("""{"errors":["thing one broke","thing two broke"]}""", new[] { "errors" }, "thing one broke; thing two broke")]
    public async Task Error_details_tolerate_arrays(string body, string[] messagePath, string expected)
    {
        var (_, ctx) = await Connected(Engine(e => e with { ErrorMessagePath = messagePath }), _ => FakeHttp.Json(body, HttpStatusCode.BadRequest));

        var ex = await Assert.ThrowsAsync<FosRestApiException>(() => ctx.Client.ListAsync(Get("x")));

        Assert.Equal(HttpStatusCode.BadRequest, ex.StatusCode);
        Assert.Equal(expected, ex.ErrorMessage);
    }

    [Fact]
    public async Task Error_without_configured_paths_keeps_raw_body()
    {
        var (_, ctx) = await Connected(Engine(), _ => FakeHttp.Json("plain failure", HttpStatusCode.InternalServerError));
        var ex = await Assert.ThrowsAsync<FosRestApiException>(() => ctx.Client.SendAsync(Get("x")));
        Assert.Equal("plain failure", ex.ErrorMessage);
    }

    [Theory]
    [InlineData(NotFoundBehavior.EmptyResult, 0)]
    [InlineData(NotFoundBehavior.EmptyResultWithWarning, 1)]
    public async Task Not_found_can_be_an_empty_result(NotFoundBehavior behavior, int warnings)
    {
        var (_, ctx) = await Connected(Engine(e => e with { NotFoundBehavior = behavior, NotFoundMessage = "no licence" }), _ => FakeHttp.Json("{}", HttpStatusCode.NotFound));
        var host = new RecordingHost();

        Assert.Empty(await ctx.Client.ListAsync(Get("x"), host));
        Assert.Equal(warnings, host.Warnings.Count);
    }

    [Fact]
    public async Task Not_found_by_default_throws()
    {
        var (_, ctx) = await Connected(Engine(), _ => FakeHttp.Json("{}", HttpStatusCode.NotFound));
        var ex = await Assert.ThrowsAsync<FosRestApiException>(() => ctx.Client.ListAsync(Get("x")));
        Assert.Equal(HttpStatusCode.NotFound, ex.StatusCode);
    }

    [Fact]
    public async Task Retries_throttled_requests()
    {
        var calls = 0;
        var (http, ctx) = await Connected(Engine(), _ => ++calls < 3
            ? new HttpResponseMessage(HttpStatusCode.TooManyRequests) { Headers = { RetryAfter = new(TimeSpan.Zero) } }
            : FakeHttp.Json("""{"id":1}"""));

        Assert.Single(await ctx.Client.ListAsync(Get("x")));
        Assert.Equal(3, http.Requests.Count);
    }

    [Fact]
    public async Task Gives_up_after_max_retries()
    {
        var (http, ctx) = await Connected(Engine(), _ => new HttpResponseMessage(HttpStatusCode.GatewayTimeout));
        var ex = await Assert.ThrowsAsync<FosRestApiException>(() => ctx.Client.ListAsync(Get("x")));
        Assert.Equal(HttpStatusCode.GatewayTimeout, ex.StatusCode);
        Assert.Equal(4, http.Requests.Count); // the first try plus MaxRetries = 3
    }

    [Fact]
    public async Task Query_auth_goes_on_every_page_but_not_in_errors()
    {
        var (http, ctx) = await Connected(Engine(e => e with { AuthLocation = AuthLocation.Query, NextLinkPath = ["next"] }), r => r.Url.Contains("p=2")
            ? FakeHttp.Json("""{"message":"denied"}""", HttpStatusCode.Forbidden)
            : FakeHttp.Json("""{"value":[{}],"next":"https://api.test/x?p=2"}"""));

        var ex = await Assert.ThrowsAsync<FosRestApiException>(() => ctx.Client.ListAsync(Get("x")));

        Assert.All(http.Requests, r => Assert.Equal("secret", r.Query("access_token")));
        Assert.All(http.Requests, r => Assert.False(r.Headers.ContainsKey("X-Key")));
        Assert.DoesNotContain("secret", ex.RequestUri);
        Assert.DoesNotContain("secret", ex.Message);
    }

    [Theory]
    [InlineData(ApiVersionMode.PathSegment, "v1.0", "https://api.test/v1.0/users")]
    [InlineData(ApiVersionMode.QueryParam, "2024-01-01", "https://api.test/users?api-version=2024-01-01")]
    [InlineData(ApiVersionMode.None, "ignored", "https://api.test/users")]
    public void Builds_versioned_urls(ApiVersionMode mode, string version, string expected) =>
        Assert.Equal(expected, FosRestClient.BuildRequestUri(Engine(e => e with { ApiVersionMode = mode }), "/users", version));

    [Fact]
    public void Absolute_resource_bypasses_base_url() =>
        Assert.Equal("https://other.test/x?y=1", FosRestClient.BuildRequestUri(Engine(e => e with { ApiVersionMode = ApiVersionMode.PathSegment }), "https://other.test/x?y=1", "v1"));

    [Fact]
    public async Task Required_api_version_is_enforced()
    {
        var (_, ctx) = await Connected(Engine(e => e with { ApiVersionMode = ApiVersionMode.QueryParam, ApiVersionRequired = true }), _ => FakeHttp.Json("{}"));
        await Assert.ThrowsAsync<ArgumentException>(() => ctx.Client.SendAsync(Get("x")));
    }

    [Fact]
    public async Task Sends_json_body_and_consistency_level()
    {
        var (http, ctx) = await Connected(Engine(e => e with { AddConsistencyLevel = true }), _ => FakeHttp.Json("""{"id":"new"}"""));

        var result = await ctx.Client.SendAsync(new FosRestRequest
        {
            Engine = "Test", Method = HttpMethod.Post, Resource = "users?$count=true", Body = new JsonObject { ["name"] = "A" },
        });

        Assert.Equal("new", (string)result!["id"]!);
        Assert.Equal("""{"name":"A"}""", http.Requests[0].Body);
        Assert.Equal("application/json", http.Requests[0].ContentType);
        Assert.Equal("eventual", http.Requests[0].Headers["ConsistencyLevel"]);
    }

    [Fact]
    public async Task Sends_multipart_files_and_fields_with_their_boundary()
    {
        var (http, ctx) = await Connected(Engine(), _ => FakeHttp.Json("""{"id":"a1"}"""));
        var path = Path.Combine(Directory.CreateTempSubdirectory("fosrest-upload-").FullName, "notes.txt");
        await File.WriteAllTextAsync(path, "file text");
        try
        {
            var body = new FosRestMultipartBody()
                .Add("file", FosRestFile.FromPath(path))
                .Add("description", "seen by all")
                .Add("image", new FosRestFile("pixel.png", [1, 2, 3]));
            await ctx.Client.SendAsync(new FosRestRequest { Engine = "Test", Method = HttpMethod.Post, Resource = "incidents/id/1/attachments", Body = body });

            var sent = http.Requests.Single();
            Assert.StartsWith("multipart/form-data; boundary=", sent.ContentType);
            var boundary = sent.ContentType!.Split("boundary=")[1].Trim('"');
            Assert.Contains("--" + boundary, sent.Body);
            Assert.Contains("name=file; filename=notes.txt", sent.Body);
            Assert.Contains("Content-Type: text/plain", sent.Body);
            Assert.Contains("file text", sent.Body);
            Assert.Contains("name=description", sent.Body);
            Assert.Contains("seen by all", sent.Body);
            Assert.Contains("filename=pixel.png", sent.Body);
            Assert.Contains("Content-Type: image/png", sent.Body);
        }
        finally { Directory.Delete(Path.GetDirectoryName(path)!, recursive: true); }
    }

    [Fact]
    public void A_missing_upload_file_fails_before_anything_is_sent() =>
        Assert.Throws<FileNotFoundException>(() => FosRestFile.FromPath(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"), "nope.txt")));

    [Fact]
    public async Task Connection_failure_reports_no_status()
    {
        var (_, ctx) = await Connected(Engine(), _ => throw new HttpRequestException("No such host is known."));
        var ex = await Assert.ThrowsAsync<FosRestApiException>(() => ctx.Client.ListAsync(Get("x")));
        Assert.True(ex.IsConnectionFailure);
        Assert.Contains("No such host", ex.Message);
    }

    [Fact]
    public async Task No_session_for_auth_none_engine_sends_no_auth()
    {
        var http = new FakeHttp(_ => FakeHttp.Json("""{"id":1}"""));
        var ctx = FakeHttp.Context(http);
        ctx.Engines.Register(new EngineConfig { Name = "Open", BaseUrl = "https://open.test" });

        Assert.Single(await ctx.Client.ListAsync(new FosRestRequest { Engine = "Open", Resource = "x" }));
        Assert.False(http.Requests[0].Headers.ContainsKey("Authorization"));
    }

    [Fact]
    public async Task No_session_for_authenticated_engine_throws()
    {
        var ctx = FakeHttp.Context(new FakeHttp(_ => FakeHttp.Json("{}")));
        ctx.Engines.Register(Engine());
        var ex = await Assert.ThrowsAsync<FosRestException>(() => ctx.Client.SendAsync(Get("x")));
        Assert.Contains("No active session", ex.Message);
    }
}
