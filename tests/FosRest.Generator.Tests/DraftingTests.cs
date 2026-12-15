using System.Text.Json.Nodes;
using FosRest.Generator.Drafting;
using FosRest.Generator.Model;
using FosRest.Generator.Products;
using FosRest.Generator.Specs;

namespace FosRest.Generator.Tests;

public class NamingTests
{
    [Theory]
    [InlineData("resource-groups", "ResourceGroups")]
    [InlineData("vmName", "VmName")]
    [InlineData("@odata.type", "OdataType")]
    [InlineData("---", "---")]
    public void PascalCase(string input, string expected) => Assert.Equal(expected, Naming.PascalCase(input));

    [Theory]
    [InlineData("policies", "policy")]
    [InlineData("Policies", "Policy")]
    [InlineData("users", "user")]
    [InlineData("access", "access")]
    [InlineData("diskAccesses", "diskAccesse")] // naive on purpose: the old generator's nouns depend on it
    [InlineData("data", "data")]
    public void Singular(string input, string expected) => Assert.Equal(expected, Naming.Singular(input));

    [Theory]
    [InlineData("user-id", "UserId")]
    [InlineData("oAuth2PermissionGrant-id", "OAuth2PermissionGrantId")]
    [InlineData("id", "IdId")] // the old rule, kept
    public void GraphIdParam(string input, string expected) => Assert.Equal(expected, Naming.GraphIdParam(input));

    [Fact]
    public void Path_params_are_word_placeholders_only() =>
        Assert.Equal(["SubscriptionId", "Name"], Naming.PathParams("/subscriptions/{SubscriptionId}/x/{Name}/y/{not-a-word}/{Name}"));

    [Theory]
    [InlineData("UserId", "userId")]
    [InlineData("Namespace", "@namespace")]
    [InlineData("ID", "id")]
    [InlineData("2fa", "_2fa")]
    public void Camel_identifiers(string input, string expected) => Assert.Equal(expected, Naming.CamelIdentifier(input));
}

public class SpecLoaderTests
{
    [Fact]
    public void Yaml_scalars_follow_the_core_schema_and_quotes_keep_strings()
    {
        var node = SpecLoader.ParseYaml("""
            a: true
            b: 'true'
            c: 12
            d: 1.5
            e: ~
            f: '#/components/schemas/x'
            g:
              - one
              - 2
            """)!;
        Assert.True(node["a"]!.GetValue<bool>());
        Assert.Equal("true", node["b"]!.GetValue<string>());
        Assert.Equal(12, node["c"]!.GetValue<long>());
        Assert.Equal(1.5, node["d"]!.GetValue<double>());
        Assert.Null(node["e"]);
        Assert.True(((JsonObject)node).ContainsKey("e"));
        Assert.Equal("#/components/schemas/x", node["f"]!.GetValue<string>());
        Assert.Equal(2, node["g"]!.AsArray().Count);
    }

    [Fact]
    public void Yaml_keeps_key_order_and_resolves_aliases()
    {
        var node = SpecLoader.ParseYaml("""
            z: 1
            base: &b { x: 1 }
            copy: *b
            m: 2
            """)!.AsObject();
        Assert.Equal(["z", "base", "copy", "m"], node.Select(kv => kv.Key));
        Assert.Equal(1, node["copy"]!["x"]!.GetValue<long>());
    }

    [Fact]
    public void Lookups_are_case_insensitive_after_exact()
    {
        var node = JsonNode.Parse("""{"Get":1,"post":{},"x":"","y":[]}""");
        Assert.True(node.Has("get"));
        Assert.True(node.Has("POST"));
        Assert.False(node.Has("x"));
        Assert.False(node.Has("y"));
        Assert.False(node.Has("missing"));
    }
}

public class OpenApiTopLevelTests
{
    private const string Spec = """
        openapi: 3.0.4
        paths:
          /users:
            get: {}
            post:
              requestBody:
                content:
                  application/json:
                    schema:
                      $ref: '#/components/schemas/microsoft.graph.user'
          '/users/{user-id}':
            get: {}
            patch:
              requestBody:
                description: New values
                content:
                  application/json:
                    schema:
                      $ref: '#/components/schemas/microsoft.graph.user'
            delete: {}
          '/users/{user-id}/manager': { get: {} }
          /me: { get: {} }
          /reports/x: { get: {} }
        components:
          schemas:
            microsoft.graph.entity:
              type: object
              properties:
                id: { type: string }
            microsoft.graph.passwordProfile:
              type: object
              properties:
                password: { type: string }
            microsoft.graph.user:
              allOf:
                - $ref: '#/components/schemas/microsoft.graph.entity'
                - title: user
                  type: object
                  properties:
                    accountEnabled: { type: boolean }
                    businessPhones: { type: array, items: { type: string } }
                    displayName: { type: string }
                    passwordProfile:
                      anyOf:
                        - $ref: '#/components/schemas/microsoft.graph.passwordProfile'
                        - type: object
                          nullable: true
                    ttl: { type: number, format: int32 }
                    quota: { type: integer, format: int64 }
                    '@odata.type': { type: string }
        """;

    private static JsonObject Doc => (JsonObject)SpecLoader.ParseYaml(Spec)!;

    [Fact]
    public void Discovers_one_segment_collections_and_their_item_paths()
    {
        var found = OpenApiTopLevel.Discover(Doc);
        Assert.Equal(["/users", "/me"], found.Select(f => f.Path));
        Assert.Equal("user-id", found[0].ItemIdParam);
        Assert.True(found[0].HasPost);
        Assert.False(found[1].HasItemPath);
    }

    [Fact]
    public void Drafts_own_properties_with_real_types()
    {
        var config = OpenApiTopLevel.Draft(Doc, "/users/{user-id}", "/users", "PS.Graph", "Graph", "API/Users", "GraphUser", "user-id", "v1.0", "PS", new CollectingDraftLog());

        Assert.Equal("/users/{UserId}", config.ResourcePathTemplate);
        Assert.Equal("UserId", config.IdParam);
        Assert.Equal(["Get", "New", "Set", "Remove"], config.Verbs);
        Assert.Equal(("Post", "Patch"), (config.CreateVerb, config.UpdateVerb));

        var types = config.Properties.ToDictionary(p => p.JsonName, p => p.Type);
        Assert.Equal(new Dictionary<string, string>
        {
            ["accountEnabled"] = "bool", ["businessPhones"] = "array", ["displayName"] = "string",
            ["passwordProfile"] = "hashtable", ["ttl"] = "int", ["quota"] = "long",
        }, types);
        Assert.True(config.Properties.Single(p => p.JsonName == "displayName").RequiredForNew);
    }
}

public class SwaggerTopLevelTests
{
    private const string Spec = """
        {
          "swagger": "2.0",
          "paths": {
            "/subscriptions/{subscriptionId}/resourceGroups/{resourceGroupName}/providers/Microsoft.X/widgets/{widgetName}": {
              "get": {}, "put": { "parameters": [ { "$ref": "#/parameters/Sub" }, { "in": "body", "name": "w", "schema": { "$ref": "#/definitions/Widget" } } ] },
              "delete": {}
            },
            "/subscriptions/{subscriptionId}/resourceGroups/{resourceGroupName}/providers/Microsoft.X/widgets": { "get": {} },
            "/subscriptions/{subscriptionId}/resourceGroups/{resourceGroupName}/providers/Microsoft.X/widgets/{widgetName}/parts/{partName}": { "get": {} },
            "/subscriptions/{subscriptionId}/resourceGroups/{resourceGroupName}/providers/Microsoft.X/widgets/{widgetName}/parts": { "get": {} },
            "/providers/Microsoft.X/operations": { "get": {} }
          },
          "definitions": {
            "Widget": {
              "allOf": [ { "$ref": "../common.json#/definitions/Resource" } ],
              "properties": {
                "properties": { "$ref": "#/definitions/WidgetProperties" },
                "kind": { "$ref": "#/definitions/Kind" },
                "external": { "$ref": "other.json#/definitions/X" },
                "provisioningState": { "type": "string", "readOnly": true },
                "count": { "type": "integer" },
                "filter": { "type": "string" },
                "Tags": { "type": "object" },
                "tags": { "type": "object" },
                "widgetName": { "type": "string" }
              }
            },
            "WidgetProperties": { "properties": { "a": { "type": "string" } } },
            "Kind": { "type": "string", "enum": [ "a", "b" ] }
          }
        }
        """;

    private static JsonObject Doc => (JsonObject)SpecLoader.ParseJson(Spec)!;

    [Fact]
    public void Finds_top_level_resources_and_unclaimed_list_paths()
    {
        var found = SwaggerTopLevel.Discover(Doc);
        Assert.Equal(2, found.Count); // parts are nested: {widgetName} is not a scope token
        Assert.Equal("widgetName", found[0].IdParam);
        Assert.True(found[0].HasPut);
        Assert.Null(found[1].ItemPath);
        Assert.Equal("/providers/Microsoft.X/operations", found[1].ListPath);
    }

    [Fact]
    public void Drafts_arm_resources()
    {
        var log = new CollectingDraftLog();
        var c = SwaggerTopLevel.Discover(Doc)[0];
        var config = SwaggerTopLevel.Draft(Doc, new SwaggerTopLevel.DraftRequest
        {
            ItemPath = c.ItemPath, ListPath = c.ListPath, IdParam = c.IdParam, Module = "PS.Azure.X", Engine = "Azure", Area = "API/Widget",
            Noun = "AzureWidget", ApiVersion = "2024-01-01",
        }, log);

        Assert.Equal("/subscriptions/{SubscriptionId}/resourceGroups/{ResourceGroupName}/providers/Microsoft.X/widgets/{WidgetName}", config.ResourcePathTemplate);
        Assert.Equal(["Get", "New", "Remove"], config.Verbs);
        Assert.Equal(("Put", "Patch"), (config.CreateVerb, config.UpdateVerb));
        // readOnly dropped, external $ref skipped, reserved 'filter' and the second 'tags' deduped, the path parameter removed.
        Assert.Equal(["properties:hashtable", "kind:string", "count:int", "Tags:hashtable"], config.Properties.Select(p => $"{p.JsonName}:{p.Type}"));
        Assert.Contains(log.Warnings, w => w.Contains("external"));
    }

    [Fact]
    public void Rest_convention_posts_to_the_collection_and_makes_the_id_property_required()
    {
        var doc = (JsonObject)SpecLoader.ParseJson("""
            { "openapi": "3.0.1", "servers": [ { "url": "https://{host}/api/{v}", "variables": { "host": { "default": "x.test" }, "v": { "default": "v1" } } } ],
              "paths": {
                "/things/{thingId}": { "get": {}, "put": { "requestBody": { "content": { "application/json": { "schema": { "$ref": "#/components/schemas/Thing" } } } } } },
                "/things": { "get": {}, "post": {} } },
              "components": { "schemas": { "Thing": { "type": "object", "properties": { "thingId": { "type": "string" }, "name": { "type": "string" } } } } } }
            """)!;
        var config = SwaggerTopLevel.Draft(doc, new SwaggerTopLevel.DraftRequest
        {
            ItemPath = "/things/{thingId}", ListPath = "/things", IdParam = "thingId", Module = "M", Engine = "E", Area = "A", Noun = "N",
            Convention = CrudConvention.Rest, ServerVariableParams = ["host"],
        }, new CollectingDraftLog());

        // Kept server variables become path parameters, PascalCased like every other placeholder.
        Assert.Equal("https://{Host}/api/v1/things/{ThingId}", config.ResourcePathTemplate);
        Assert.Equal(["Get", "New", "Set"], config.Verbs);
        Assert.Equal(("Post", "Put"), (config.CreateVerb, config.UpdateVerb));
        var id = config.Properties.Single(p => p.JsonName == "thingId");
        Assert.True(id.RequiredForNew);
        Assert.True(id.ExcludeFromSet);
    }
}

public class NounResolutionTests
{
    private static Candidate C(string service, string noun, string version = "2024-01-01", string module = "", string listPath = "/x") => new()
    {
        Service = service, Module = module.Length > 0 ? module : $"PS.Azure.{service}", Document = [], SpecLabel = "", ListPath = listPath,
        Source = new SourceDefinition { Kind = SourceKind.AzureCatalog }, DefaultNoun = noun, Area = "", ApiVersion = version,
        CollisionNoun = noun.Replace("Azure", "Azure" + service),
    };

    [Fact]
    public void Nouns_from_several_services_get_the_service_folded_in()
    {
        var candidates = new List<Candidate> { C("Storage", "AzureAccount"), C("Batch", "AzureAccount"), C("Compute", "AzureDisk") };
        var collisions = ProductDrafter.ResolveNouns(candidates);
        Assert.Equal(["AzureStorageAccount", "AzureBatchAccount", "AzureDisk"], candidates.Select(c => c.FinalNoun));
        Assert.Equal("AzureAccount", Assert.Single(collisions).Noun);
    }

    [Fact]
    public void A_noun_qualifying_created_is_qualified_too()
    {
        // Storage's AzureAccount becomes AzureStorageAccount - which Other already produced unqualified.
        var candidates = new List<Candidate> { C("Storage", "AzureAccount"), C("Batch", "AzureAccount"), C("Other", "AzureStorageAccount") };
        ProductDrafter.ResolveNouns(candidates);
        Assert.Equal(["AzureStorageAccount", "AzureBatchAccount", "AzureOtherStorageAccount"], candidates.Select(c => c.FinalNoun));
    }

    [Fact]
    public void Duplicates_keep_the_latest_stable_version_or_the_first()
    {
        var candidates = new List<Candidate> { C("Compute", "AzureDisk", "2021-01-01"), C("Compute", "AzureDisk", "2025-01-01-preview"), C("Compute", "AzureDisk", "2024-01-01") };
        Assert.Equal("2024-01-01", Assert.Single(ProductDrafter.Deduplicate(candidates)).ApiVersion);
        Assert.Equal("2021-01-01", Assert.Single(ProductDrafter.Deduplicate(candidates, DuplicateNounRule.First)).ApiVersion);
    }

    [Fact]
    public void A_resource_on_another_path_left_out_for_its_noun_is_reported()
    {
        // Another version of the same path is no loss; another path with the same noun is a resource gone.
        var losses = new List<SameNounLoss>();
        var candidates = new List<Candidate>
        {
            C("Meraki", "MerakiPort", "2024-01-01", "Fos.Meraki", "/devices/{serial}/switch/ports"),
            C("Meraki", "MerakiPort", "2023-01-01", "Fos.Meraki", "/devices/{id}/switch/ports/"),
            C("Meraki", "MerakiPort", "2024-01-01", "Fos.Meraki", "/networks/{networkId}/appliance/ports"),
        };
        Assert.Single(ProductDrafter.Deduplicate(candidates, DuplicateNounRule.First, losses));
        var loss = Assert.Single(losses);
        Assert.Equal(("/networks/{networkId}/appliance/ports", "/devices/{serial}/switch/ports", "MerakiPort"), (loss.Path, loss.KeptPath, loss.Noun));
    }

    [Fact]
    public void Azure_scopes_and_providers_of_one_noun_are_named_apart()
    {
        // As Azure PowerShell names them: the resource group's plain, the other scopes', the other providers' with theirs.
        var product = new ProductDefinition { Name = "Azure", Engine = new EngineReference("Azure", null), Sources = [] };
        Candidate R(string noun, string path) => C("Resources", noun, module: "Fos.Azure.Resources", listPath: path);
        var deployments = new[]
        {
            "/providers/Microsoft.Resources/deployments",
            "/subscriptions/{subscriptionId}/providers/Microsoft.Resources/deployments",
            "/subscriptions/{subscriptionId}/resourcegroups/{resourceGroupName}/providers/Microsoft.Resources/deployments",
            "/providers/Microsoft.Management/managementGroups/{groupId}/providers/Microsoft.Resources/deployments",
        }.Select(p => R("AzureDeployment", p)).ToList();
        var operations = new[] { "Microsoft.Authorization", "Microsoft.Resources" }.Select(ns => R("AzureOperation", $"/providers/{ns}/operations")).ToList();
        var providers = new[] { "/providers", "/subscriptions/{subscriptionId}/providers" }.Select(p => R("AzureProvider", p)).ToList();
        var lone = R("AzureTag", "/subscriptions/{subscriptionId}/providers/Microsoft.Resources/tags");

        ProductDrafter.QualifyArmScopes([.. deployments, .. operations, .. providers, lone], product);

        Assert.Equal(["AzureTenantDeployment", "AzureSubscriptionDeployment", "AzureDeployment", "AzureManagementGroupDeployment"], deployments.Select(c => c.DefaultNoun));
        Assert.Equal("AzureResourcesSubscriptionDeployment", deployments[1].CollisionNoun);
        Assert.Equal(["AzureAuthorizationOperation", "AzureOperation"], operations.Select(c => c.DefaultNoun));
        Assert.Equal(["AzureTenantProvider", "AzureProvider"], providers.Select(c => c.DefaultNoun));
        Assert.Equal("AzureTag", lone.DefaultNoun);
    }

    [Theory]
    [InlineData("/subscriptions/{s}/resourceGroups/{g}/providers/Microsoft.Authorization/locks", "")]
    [InlineData("/subscriptions/{s}/providers/Microsoft.Authorization/locks", "Subscription")]
    [InlineData("/providers/Microsoft.Management/managementGroups/{m}/providers/Microsoft.Resources/deployments", "ManagementGroup")]
    [InlineData("/providers/Microsoft.Resources/deployments", "Tenant")]
    [InlineData("/{scope}/providers/Microsoft.Authorization/locks", "Scope")]
    [InlineData("/subscriptions/{s}/resourceGroups/{g}/providers/{ns}/{parentResourcePath}/{resourceType}/{resourceName}/providers/Microsoft.Authorization/locks", "Resource")]
    [InlineData("/subscriptions/{s}/resourcegroups/{g}/providers/{ns}/{parentType}/{parentName}/{resourceType}/{resourceName}/providers/Microsoft.Maintenance/updates", "ChildResource")]
    // A provider namespace a placeholder stands for, with a resource after it: the scope before it.
    [InlineData("/subscriptions/{s}/providers/{authorizationNamespace}/policyAssignments/{p}/providers/Microsoft.PolicyInsights/policyStates", "Subscription")]
    public void Azure_scopes_are_told_by_their_path(string path, string word) => Assert.Equal(word, ProductDrafter.ArmScope(path).Word);

    [Theory]
    [InlineData("/subscriptions/{s}/resourceGroups/{g}/providers/Microsoft.Compute/virtualMachines/{vm}/extensions", "/virtualMachines/{vm}/extensions")]
    [InlineData("/subscriptions/{s}/resourceGroups/{g}/providers/Microsoft.Sql/servers/{sv}/providers/Microsoft.DataMigration/databaseMigrations", "/servers/{sv}/databaseMigrations")]
    [InlineData("/subscriptions/{s}/providers/Microsoft.Billing/billingPeriods/{b}/providers/Microsoft.Consumption/balances", "/billingPeriods/{b}/balances")]
    // Scopes and any resource say where, not what.
    [InlineData("/providers/Microsoft.Management/managementGroups/{m}/providers/Microsoft.Consumption/balances", "/balances")]
    [InlineData("/subscriptions/{s}/resourceGroups/{g}/providers/{ns}/{parentResourcePath}/{resourceType}/{resourceName}/providers/Microsoft.Authorization/locks", "/locks")]
    [InlineData("/subscriptions/{s}/resourceGroups/{g}/resources", "/resources")]
    public void Azure_resources_are_named_after_the_last_provider_and_the_resource_they_extend(string path, string named) =>
        Assert.Equal(named, ProductDrafter.ArmNamedPath(path));
}
