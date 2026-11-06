using System.Text.Json.Nodes;

namespace FosRest.Engine.Tests;

public class HelperTests
{
    [Theory]
    [InlineData("https://x/a", "page", "2", "https://x/a?page=2")]
    [InlineData("https://x/a?per_page=5", "page", "2", "https://x/a?per_page=5&page=2")]
    [InlineData("https://x/a?page=1&per_page=5#frag", "page", "2", "https://x/a?page=2&per_page=5#frag")]
    [InlineData("/a?b%20c=1", "b c", "x y", "/a?b%20c=x%20y")]
    public void Sets_query_params(string uri, string name, string value, string expected) =>
        Assert.Equal(expected, UriTools.SetQueryParam(uri, name, value));

    [Theory]
    [InlineData("""<https://x/a?p=2>; rel="next", <https://x/a?p=1>; rel="prev" """, "https://x/a?p=2")]
    [InlineData("""<https://x/a?ids=1,2>; rel="first", <https://x/a?ids=3,4>; rel="next" """, "https://x/a?ids=3,4")]
    [InlineData("""<https://x/a?p=1>; rel="prev" """, null)]
    [InlineData("", null)]
    public void Reads_link_header_next(string header, string? expected) =>
        Assert.Equal(expected, UriTools.GetLinkHeaderNext(header));

    [Fact]
    public void Builds_odata_uri()
    {
        Assert.Equal("users", UriTools.BuildODataUri("users"));
        Assert.Equal("users?$select=id,displayName&$filter=a eq 'b'&$top=5&$count=true",
            UriTools.BuildODataUri("users", select: ["id", "displayName"], filter: "a eq 'b'", top: 5, count: true));
        Assert.Equal("x?y=1&$filter=a+eq+%27b%27", UriTools.BuildODataUri("x?y=1", filter: "a eq 'b'", encodeFilter: true));
    }

    [Fact]
    public void Expands_path_templates()
    {
        Assert.Equal("orgs/a%2Fb/networks", UriTools.ExpandPath("orgs/{organizationId}/networks", new Dictionary<string, string?> { ["organizationId"] = "a/b" }));
        Assert.Throws<ArgumentException>(() => UriTools.ExpandPath("orgs/{id}", new Dictionary<string, string?>()));
    }

    [Fact]
    public void Property_paths_are_literal_segments_and_case_insensitive()
    {
        var node = JsonNode.Parse("""{"@odata.nextLink":"n","Links":{"next":{"uri":"u"}}}""");
        Assert.Equal("n", JsonPaths.ToScalarString(JsonPaths.Get(node, ["@odata.nextLink"])));
        Assert.Equal("u", JsonPaths.ToScalarString(JsonPaths.Get(node, ["links", "next", "uri"])));
        Assert.Null(JsonPaths.Get(node, []));
        Assert.Null(JsonPaths.Get(node, ["missing", "x"]));
    }

    [Fact]
    public void Engine_config_round_trips_as_json()
    {
        var json = BuiltInEngines.PartnerCenter.ToJson();
        Assert.Contains("\"notFoundBehavior\": \"EmptyResult\"", json);
        var back = EngineConfig.FromJson(json);
        Assert.Equal(BuiltInEngines.PartnerCenter.NextLinkPath, back.NextLinkPath);
        Assert.Equal(NotFoundBehavior.EmptyResult, back.NotFoundBehavior);
        Assert.Equal(BuiltInEngines.PartnerCenter.ToJson(), back.ToJson());
    }

    [Fact]
    public void Registry_is_seeded_and_case_insensitive()
    {
        var registry = new EngineRegistry();
        Assert.True(registry.Contains("graph"));
        Assert.False(registry.TryRegister(BuiltInEngines.Graph with { BaseUrl = "https://elsewhere" }));
        Assert.Equal("https://graph.microsoft.com", registry.Get("GRAPH").BaseUrl);
        Assert.Throws<FosRestException>(() => registry.Get("Nope"));
    }
}
