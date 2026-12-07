using System.Text.Json.Nodes;
using FosRest.Engine;
using FosRest.Generator.Drafting;
using FosRest.Generator.Emit;
using FosRest.Generator.Model;
using FosRest.Generator.Products;
using FosRest.Generator.Specs;

namespace FosRest.Generator.Tests;

/// <summary>What TOPdesk-shaped specs need: item paths under /id/, server paths, declared query parameters.</summary>
public class SpecQueryTests
{
    private const string Spec = """
        openapi: 3.0.1
        servers:
          - url: https://{topdesk_host}/tas/api
            variables:
              topdesk_host: { default: customer.topdesk.net }
        paths:
          /incidents:
            get:
              parameters:
                - { name: pageStart, in: query, schema: { type: integer } }
                - { name: pageSize, in: query, schema: { type: integer } }
                - { name: query, in: query, schema: { type: string } }
                - { name: all, in: query, schema: { type: boolean } }
                - { name: fields, in: query, explode: false, schema: { type: array, items: { type: string } } }
                - { name: tags, in: query, schema: { type: array, items: { type: string } } }
                - { name: verbose, in: query, schema: { type: boolean } }
                - $ref: '#/components/parameters/Sort'
          /incidents/id/{id}:
            get:
              parameters:
                - { name: id, in: path, required: true, schema: { type: string } }
          /incidents/number/{number}:
            get: {}
          /incidents/statuses:
            get: {}
          /login/operator:
            get: {}
        components:
          parameters:
            Sort: { name: sort, in: query, schema: { type: string } }
        """;

    private static JsonObject Doc => (JsonObject)SpecLoader.ParseYaml(Spec)!;

    [Fact]
    public void Item_path_patterns_find_the_collection_further_up()
    {
        var plain = SwaggerTopLevel.Discover(Doc, []);
        Assert.DoesNotContain(plain, c => c.ItemPath is not null);

        var found = SwaggerTopLevel.Discover(Doc, [], ["{list}/id/{id}", "{list}/number/{id}"]);
        var incident = Assert.Single(found, c => c.ListPath == "/incidents");
        Assert.Equal("/incidents/id/{id}", incident.ItemPath); // the first of two item paths for one collection
        Assert.Contains(found, c => c.ListPath == "/incidents/statuses" && c.ItemPath is null);
    }

    [Fact]
    public void Drafts_declared_query_parameters_and_keeps_only_the_server_path()
    {
        var log = new CollectingDraftLog();
        var config = SwaggerTopLevel.Draft(Doc, new SwaggerTopLevel.DraftRequest
        {
            ItemPath = "/incidents/id/{id}", ListPath = "/incidents", IdParam = "id", Module = "Fos.TOPdesk", Engine = "TOPdesk", Area = "API", Noun = "TOPdeskIncident",
            Convention = CrudConvention.Rest, ServerPathOnly = true, QueryStyle = QueryStyles.Spec, HiddenQueryParameters = ["pageStart"],
        }, log);

        Assert.Equal("/tas/api/incidents/id/{Id}", config.ResourcePathTemplate);
        Assert.Equal("/tas/api/incidents", config.ListPathTemplate);
        Assert.Equal(QueryStyles.Spec, config.QueryStyle);
        // pageStart hidden; -Verbose is a common parameter; sort comes through its $ref.
        Assert.Equal(["pageSize:int", "query:string", "all:bool", "fields:array", "tags:array", "sort:string"],
            config.ListQueryParameters.Select(q => $"{q.Name}:{q.Type}"));
        Assert.False(config.ListQueryParameters.Single(q => q.Name == "fields").Explode);
        Assert.True(config.ListQueryParameters.Single(q => q.Name == "tags").Explode);
        Assert.Contains(log.Warnings, w => w.Contains("'verbose'"));
    }

    [Theory]
    [InlineData("https://{host}/tas/api", "/tas/api")]
    [InlineData("https://demo.topdesk.net/tas/api/", "/tas/api")]
    [InlineData("https://api.example.com", "")]
    [InlineData("/tas/api", "/tas/api")]
    public void Path_only_server_urls(string url, string expected) => Assert.Equal(expected, SwaggerTopLevel.PathOnly(url));

    [Theory]
    [InlineData("**/lookup", "/incidents/callers/lookup", true)]
    [InlineData("**/lookup", "/incidents/lookups", false)]
    [InlineData("/incidents/*", "/incidents/statuses", true)]
    [InlineData("/incidents/*", "/incidents/slas/services", false)]
    [InlineData("/incidents/**", "/incidents/slas/services", true)]
    public void Path_globs(string glob, string path, bool expected) => Assert.Equal(expected, PathFilter.Matches(glob, path));

    [Fact]
    public async Task A_product_source_filters_paths_and_verbs_and_names_with_parent_and_overrides()
    {
        var dir = Directory.CreateTempSubdirectory("fosrest-test-").FullName;
        try
        {
            await File.WriteAllTextAsync(Path.Combine(dir, "spec.yaml"), Spec);
            var product = new ProductDefinition
            {
                Name = "TOPdesk",
                Engine = new EngineReference("TOPdesk", new EngineConfig { Name = "TOPdesk", BaseUrl = "https://{topdesk_host}" }),
                Sources =
                [
                    new SourceDefinition
                    {
                        Kind = SourceKind.SwaggerTopLevel, Spec = "spec.yaml", Convention = CrudConvention.Rest, ScopeTokens = [], ItemPathPatterns = ["{list}/id/{id}"],
                        ServerUrl = ServerUrlMode.PathOnly, Verbs = ["Get"], Exclude = ["/login/**"], Module = "Fos.TOPdesk", Noun = "TOPdesk{Parent}{Singular}",
                        Nouns = new() { ["/incidents/statuses"] = "TOPdeskIncidentStatus" },
                    },
                ],
            };
            var result = await ProductDrafter.DraftAsync(product, new DraftOptions { ProductDirectory = dir, Log = new CollectingDraftLog() });
            var configs = result.Modules["Fos.TOPdesk"];
            Assert.Equal(["TOPdeskIncident", "TOPdeskIncidentStatus"], configs.Select(c => c.Noun));
            Assert.All(configs, c => Assert.Equal(["Get"], c.Verbs));
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Theory]
    [InlineData("branches", "branch")]
    [InlineData("statuses", "status")]
    [InlineData("processingStatus", "processingStatus")]
    [InlineData("addresses", "address")]
    [InlineData("boxes", "box")]
    [InlineData("analysis", "analysis")]
    [InlineData("policies", "policy")]
    [InlineData("persons", "person")]
    [InlineData("diskAccesses", "diskAccess")]
    [InlineData("dns", "dns")]
    [InlineData("secondary_dns", "secondary_dns")]
    [InlineData("edns", "edns")]
    [InlineData("sys", "sys")]
    [InlineData("keys", "key")]
    [InlineData("ReverseDns", "ReverseDns")]
    public void English_singulars(string plural, string expected) => Assert.Equal(expected, Naming.Singular(plural, english: true));

    [Fact]
    public async Task Nested_resources_take_their_parents_as_parameters_and_their_names_from_the_path()
    {
        var dir = Directory.CreateTempSubdirectory("fosrest-test-").FullName;
        try
        {
            Directory.CreateDirectory(Path.Combine(dir, "specs"));
            await File.WriteAllTextAsync(Path.Combine(dir, "specs", "incident.yaml"), """
                openapi: 3.0.0
                servers: [ { url: "https://x.test/tas/api" } ]
                paths:
                  /incidents: { get: {} }
                  /incidents/id/{id}: { get: {} }
                  /incidents/number/{number}: { get: {} }
                  /incidents/number/{number}/actions: { get: {} }
                  /incidents/id/{id}/actions: { get: {} }
                  /incidents/id/{incidentid}/actions/{actionid}: { get: {} }
                  /incidents/id/{id}/progresstrail/count: { get: {} }
                  /requester/incidents/id/{id}/actions: { get: {} }
                  /incidents/call_types: { get: {} }
                  /requester/incidents/call_types: { get: {} }
                  /persons/{id}/contract: { get: {} }
                  /assets/{assetId}/history/currentItems: { get: {} }
                  /operators: { get: {} }
                  /operators/id/{id}/operatorgroups: { get: {} }
                  /logo: { get: { responses: { "200": { content: { "image/*": {} } } } } }
                """);
            var product = new ProductDefinition
            {
                Name = "TOPdesk",
                Engine = new EngineReference("TOPdesk", new EngineConfig { Name = "TOPdesk", BaseUrl = "https://{topdesk_host}" }),
                Sources =
                [
                    new SourceDefinition
                    {
                        Kind = SourceKind.SwaggerTopLevel, Spec = "specs/*", Convention = CrudConvention.Rest, ScopeTokens = [], ItemPathPatterns = ["{list}/id/{id}"],
                        ServerUrl = ServerUrlMode.PathOnly, NestedResources = true,
                        Module = "Fos.TOPdesk", Noun = "TOPdesk{Parent}{Singular}", CollisionNoun = "TOPdesk{Service}{Parent}{Singular}",
                    },
                ],
            };
            var result = await ProductDrafter.DraftAsync(product, new DraftOptions { ProductDirectory = dir, Log = new CollectingDraftLog() });
            var configs = result.Modules["Fos.TOPdesk"].ToDictionary(c => c.Noun, c => (c.ListPathTemplate, c.ResourcePathTemplate));

            Assert.Equal(new Dictionary<string, (string?, string?)>
            {
                // Top level, as before.
                ["TOPdeskIncident"] = ("/tas/api/incidents", "/tas/api/incidents/id/{Id}"),
                ["TOPdeskIncidentCallType"] = ("/tas/api/incidents/call_types", null),
                ["TOPdeskOperator"] = ("/tas/api/operators", null),
                // A parent's generic key takes its collection's name; the item's own spelling ({incidentid}) gives way to the list's.
                ["TOPdeskIncidentAction"] = ("/tas/api/incidents/id/{IncidentId}/actions", "/tas/api/incidents/id/{IncidentId}/actions/{ActionId}"),
                // The parent runs from the collection owning the id.
                ["TOPdeskIncidentProgresstrailCount"] = ("/tas/api/incidents/id/{IncidentId}/progresstrail/count", null),
                ["TOPdeskAssetHistoryCurrentItem"] = ("/tas/api/assets/{AssetId}/history/currentItems", null),
                ["TOPdeskPersonContract"] = ("/tas/api/persons/{PersonId}/contract", null),
                // Operatorgroup doesn't start with the word Operator, so the parent stays.
                ["TOPdeskOperatorOperatorgroup"] = ("/tas/api/operators/id/{OperatorId}/operatorgroups", null),
                // The same noun from another path of the API is qualified with the whole path, not dropped.
                ["TOPdeskRequesterIncidentAction"] = ("/tas/api/requester/incidents/id/{IncidentId}/actions", null),
                ["TOPdeskRequesterIncidentCallType"] = ("/tas/api/requester/incidents/call_types", null),
                // Left out: /incidents/number/... (the same things by another key) and /logo (an image, not JSON).
            }, configs);
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Theory]
    [InlineData("/incidents/id/{id}/actions/{actionid}", "actionid", "id=IncidentId,actionid=ActionId")]
    [InlineData("/requesterChanges/{entityId}/attachments", null, "entityId=RequesterChangeId")]
    [InlineData("/operationalActivities/{identifier}/emails/{emailId}", "emailId", "identifier=OperationalActivityIdentifier,emailId=EmailId")]
    [InlineData("/emails/id/{id}", "id", "id=Id")]
    [InlineData("/incidents/free_fields/{tab}/searchlists/{searchlist}", "searchlist", "tab=Tab,searchlist=Searchlist")]
    public void Nested_placeholders_are_named_after_their_collections(string path, string? trailing, string expected) =>
        Assert.Equal(expected, string.Join(",", PathShape.ParameterNames(path, trailing).Select(kv => $"{kv.Key}={kv.Value}")));

    [Fact]
    public void Parameter_lists_written_as_numbered_objects_are_read_as_arrays()
    {
        // FortiOS's specs: "parameters": { "0": {...}, "1": {...}, "3": {...} }.
        var doc = (System.Text.Json.Nodes.JsonObject)SpecLoader.ParseJson("""
            { "paths": { "/a": { "get": { "parameters": { "1": { "name": "count", "in": "query" }, "0": { "name": "start", "in": "query" }, "3": { "name": "vdom", "in": "query" },
                                                           "4": { "name": "count", "in": "query", "description": "again" } } },
                                 "parameters": [ { "name": "keep" } ] } } }
            """)!;
        SpecLoader.RepairParameterLists(doc);
        Assert.Equal(["start", "count", "vdom"], doc["paths"]!["/a"]!["get"]!["parameters"]!.AsArray().Select(p => (string)p!["name"]!));
        Assert.Equal("keep", (string)doc["paths"]!["/a"]!["parameters"]![0]!["name"]!);
    }

    [Fact]
    public void Punctuation_segments_name_nothing()
    {
        // Cloudflare's /dataset/-/groups: no "-" in the noun.
        const string path = "/accounts/{account_id}/cloudforce-one/events/dataset/-/groups";
        Assert.Equal(["accounts", "cloudforce-one", "events", "dataset", "groups"], PathShape.NameSegments(path));
        Assert.Equal(["accounts", "cloudforce-one", "events", "dataset"], PathShape.ParentNames(path));
    }

    [Fact]
    public async Task A_folder_of_specs_qualifies_nouns_two_apis_share()
    {
        var dir = Directory.CreateTempSubdirectory("fosrest-test-").FullName;
        try
        {
            Directory.CreateDirectory(Path.Combine(dir, "specs"));
            await File.WriteAllTextAsync(Path.Combine(dir, "specs", "supporting-files.yaml"), """
                openapi: 3.0.0
                paths:
                  /persons: { get: {} }
                  /persons/id/{id}:
                    get:
                      summary: Returns a person.
                      description: Returns a person by id. Needs read permission.
                """);
            await File.WriteAllTextAsync(Path.Combine(dir, "specs", "general.yaml"), """
                openapi: 3.0.0
                paths:
                  /persons: { get: {} }
                  /reporting/1.0.0/roles: { get: {} }
                  /serviceWindow/lookup/: { get: {} }
                """);
            var product = new ProductDefinition
            {
                Name = "TOPdesk",
                Engine = new EngineReference("TOPdesk", new EngineConfig { Name = "TOPdesk", BaseUrl = "https://{topdesk_host}" }),
                Sources =
                [
                    new SourceDefinition
                    {
                        Kind = SourceKind.SwaggerTopLevel, Spec = "specs/*", Convention = CrudConvention.Rest, ScopeTokens = [], ItemPathPatterns = ["{list}/id/{id}"],
                        Module = "Fos.TOPdesk", Noun = "TOPdesk{Parent}{Singular}", CollisionNoun = "TOPdesk{Service}{Parent}{Singular}",
                        DocsUrl = "https://developers.topdesk.com/explorer/?page={Service}",
                    },
                ],
            };
            var result = await ProductDrafter.DraftAsync(product, new DraftOptions { ProductDirectory = dir, Log = new CollectingDraftLog() });
            Assert.Empty(result.DiscoveryFailures);
            Assert.Equal(["TOPdeskGeneralPerson", "TOPdeskReportingRole", "TOPdeskServiceWindowLookup", "TOPdeskSupportingFilesPerson"],
                result.Modules["Fos.TOPdesk"].Select(c => c.Noun).Order());

            // The online docs are the spec file's page; a summary the description starts with is said once.
            var person = result.Modules["Fos.TOPdesk"].Single(c => c.Noun == "TOPdeskSupportingFilesPerson");
            Assert.Equal("https://developers.topdesk.com/explorer/?page=supporting-files", person.DocsUrl);
            Assert.Equal("Returns a person by id. Needs read permission.", person.Docs!["Get"]);
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public void Engine_definitions_are_emitted_as_initializers()
    {
        var code = ClientEmitter.EngineInitializer(new EngineConfig
        {
            Name = "TOPdesk", BaseUrl = "https://{topdesk_host}", AuthScheme = AuthScheme.Basic, ItemsPaths = ["results"], NextLinkHeaderName = "X-Next-Page-Url",
        });
        Assert.Equal("new global::FosRest.Engine.EngineConfig { Name = \"TOPdesk\", BaseUrl = \"https://{topdesk_host}\", NextLinkHeaderName = \"X-Next-Page-Url\", " +
                     "ItemsPaths = [\"results\"], AuthScheme = global::FosRest.Engine.AuthScheme.Basic }", code);

        // An app registration keeps its required names even when empty, and drops a default scope.
        var app = ClientEmitter.EngineInitializer(new EngineConfig
        {
            Name = "BC", BaseUrl = "https://bc.test", AppRegistration = new AppRegistrationConfig { DisplayName = "App", ResourceAppId = "r" },
        });
        Assert.Contains("AppRegistration = new global::FosRest.Engine.AppRegistrationConfig { DisplayName = \"App\", ResourceAppId = \"r\" }", app);
    }

    private sealed class Query : FosRestQuery
    {
        public int? PageSize { get => GetValue<int?>("pageSize"); set => SetValue("pageSize", value); }
        public string? Filter { get => GetValue<string>("query"); set => SetValue("query", value); }
        public bool? All { get => GetValue<bool?>("all"); set => SetValue("all", value); }
        public IReadOnlyList<string>? Fields { get => GetValue<IReadOnlyList<string>>("fields"); set => SetValue("fields", value); }
        public IReadOnlyList<string>? Tags { get => GetValue<IReadOnlyList<string>>("tags"); set => SetValue("tags", value, explode: true); }
    }

    [Fact]
    public void Queries_send_only_what_was_set_escaped_in_order()
    {
        var q = new Query { Filter = "status==firstLine;name=='a b'", PageSize = 50, All = true, Fields = ["id", "number"], Tags = ["x", "y"] };
        q.AdditionalParameters["dateFormat"] = "iso8601";
        Assert.Equal("/incidents?query=status%3D%3DfirstLine%3Bname%3D%3D%27a%20b%27&pageSize=50&all=true&fields=id%2Cnumber&tags=x&tags=y&dateFormat=iso8601",
            q.Apply("/incidents"));
        Assert.Equal(50, q.PageSize);
        q.PageSize = null;
        Assert.DoesNotContain("pageSize", q.Apply("/incidents"));
        Assert.Equal("/x", FosRestQuery.Apply(null, "/x"));
    }
}
