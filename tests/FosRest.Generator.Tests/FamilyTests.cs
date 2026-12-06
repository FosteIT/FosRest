using FosRest.Engine;
using FosRest.Generator.Drafting;
using FosRest.Generator.Emit;
using FosRest.Generator.Model;
using FosRest.Generator.Products;

namespace FosRest.Generator.Tests;

/// <summary>What the UniFi, Meraki and Cloudflare families need of a product: an engine per source, a server per spec, and names from operationIds.</summary>
public class FamilyTests
{
    private static async Task<DraftResult> Draft(ProductDefinition product, params (string File, string Spec)[] specs)
    {
        var dir = Directory.CreateTempSubdirectory("fosrest-test-").FullName;
        try
        {
            Directory.CreateDirectory(Path.Combine(dir, "specs"));
            foreach (var (file, spec) in specs) await File.WriteAllTextAsync(Path.Combine(dir, "specs", file), spec);
            return await ProductDrafter.DraftAsync(product, new DraftOptions { ProductDirectory = dir, Log = new CollectingDraftLog() });
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public async Task A_source_with_its_own_engine_and_server_calls_that_engine_on_that_servers_path()
    {
        const string cloud = """
            openapi: 3.0.0
            servers: [ { url: "https://api.test" } ]
            paths:
              /v1/hosts: { get: {} }
              /v1/hosts/{id}: { get: {} }
            """;
        const string console = """
            openapi: 3.0.0
            servers:
              - { url: "https://api.test/v1/connector/consoles/{consoleId}/proxy/network/integration", variables: { consoleId: { default: abc } } }
              - { url: "https://{consoleIP}/proxy/network/integration", variables: { consoleIP: { default: 192.168.1.1 } } }
            paths:
              /v1/sites: { get: {} }
              /v1/sites/{siteId}: { get: {} }
            """;
        var product = new ProductDefinition
        {
            Name = "UniFi",
            Engine = new EngineReference("UniFi", new EngineConfig { Name = "UniFi", BaseUrl = "https://api.test" }),
            Sources =
            [
                new SourceDefinition { Kind = SourceKind.SwaggerTopLevel, Spec = "specs/cloud.yaml", Convention = CrudConvention.Rest, ScopeTokens = [], ServerUrl = ServerUrlMode.PathOnly, Module = "Fos.UniFi", Noun = "UniFi{Singular}" },
                new SourceDefinition
                {
                    Kind = SourceKind.SwaggerTopLevel, Spec = "specs/console.yaml", Convention = CrudConvention.Rest, ScopeTokens = [], ServerUrl = ServerUrlMode.PathOnly, Server = 1,
                    Engine = new EngineReference("UniFiConsole", new EngineConfig { Name = "UniFiConsole", BaseUrl = "https://{console}", ItemsPaths = ["data"] }),
                    Module = "Fos.UniFi", Noun = "UniFi{Singular}",
                },
                // The same engine by name: the definition above is the one registered.
                new SourceDefinition
                {
                    Kind = SourceKind.SwaggerTopLevel, Spec = "specs/protect.yaml", Convention = CrudConvention.Rest, ScopeTokens = [], ServerUrl = ServerUrlMode.PathOnly, Server = 1,
                    Engine = new EngineReference("UniFiConsole", null), Module = "Fos.UniFi", Noun = "UniFi{Singular}",
                },
            ],
        };
        var protect = console.Replace("network", "protect").Replace("/v1/sites/{siteId}", "/v1/cameras/{id}").Replace("/v1/sites", "/v1/cameras");

        var result = await Draft(product, ("cloud.yaml", cloud), ("console.yaml", console), ("protect.yaml", protect));
        var configs = result.Modules["Fos.UniFi"];

        var host = Assert.Single(configs, c => c.Noun == "UniFiHost");
        Assert.Equal("UniFi", host.Engine);
        Assert.Equal("/v1/hosts/{Id}", host.ResourcePathTemplate);
        var site = Assert.Single(configs, c => c.Noun == "UniFiSite");
        Assert.Equal("UniFiConsole", site.Engine);
        // The second server's path, which a console's own address and the cloud connector's both end in.
        Assert.Equal("/proxy/network/integration/v1/sites/{SiteId}", site.ResourcePathTemplate);

        Assert.Equal("/proxy/protect/integration/v1/cameras/{Id}", Assert.Single(configs, c => c.Noun == "UniFiCamera").ResourcePathTemplate);

        var module = ModuleModel.Create(product, "Fos.UniFi", configs);
        Assert.Equal(["UniFi", "UniFiConsole"], module.Engines);
        Assert.Equal(["data"], module.EngineDefinitions.Single(d => d.Name == "UniFiConsole").ItemsPaths);
        Assert.Equal(["UniFi", "UniFiConsole"], module.EngineDefinitions.Select(d => d.Name));
        Assert.Contains("Connect-FosUniFiConsole", module.CmdletNames);
        // client.Site and client.Camera, not client.UniFiSite: without the product's name where the engine's isn't a prefix.
        // (Host is the client's own member, so that one keeps its noun.)
        Assert.Equal(["Camera", "Site", "UniFiHost"], module.Resources.Select(r => r.OperationsProperty).Order());
    }

    [Fact]
    public async Task A_server_the_spec_does_not_have_is_an_error()
    {
        const string spec = """
            openapi: 3.0.0
            servers: [ { url: "https://api.test" } ]
            paths:
              /things/{id}: { get: {} }
              /things: { get: {} }
            """;
        var product = new ProductDefinition
        {
            Name = "X",
            Engine = new EngineReference("X", new EngineConfig { Name = "X", BaseUrl = "https://api.test" }),
            Sources = [new SourceDefinition { Kind = SourceKind.SwaggerTopLevel, Spec = "specs/x.yaml", Convention = CrudConvention.Rest, ScopeTokens = [], Server = 2, Module = "Fos.X" }],
        };

        var result = await Draft(product, ("x.yaml", spec));

        Assert.Contains(result.DraftFailures, f => f.Error.Contains("no server 2"));
    }

    [Fact]
    public async Task Models_of_an_enveloped_api_are_the_resource_inside_the_envelope()
    {
        // Cloudflare: every answer is allOf the common envelope and a result.
        const string spec = """
            openapi: 3.0.0
            servers: [ { url: "https://api.test/client/v4" } ]
            components:
              schemas:
                common: { type: object, properties: { success: { type: boolean }, errors: { type: array, items: { type: object } } } }
                zone: { type: object, properties: { id: { type: string }, name: { type: string } } }
                zone-one: { allOf: [ { $ref: "#/components/schemas/common" }, { type: object, properties: { result: { $ref: "#/components/schemas/zone" } } } ] }
                zone-list: { allOf: [ { $ref: "#/components/schemas/common" }, { type: object, properties: { result: { type: array, items: { $ref: "#/components/schemas/zone" } } } } ] }
            paths:
              /zones: { get: { responses: { "200": { content: { application/json: { schema: { $ref: "#/components/schemas/zone-list" } } } } } } }
              /zones/{zone_id}: { get: { responses: { "200": { content: { application/json: { schema: { $ref: "#/components/schemas/zone-one" } } } } } } }
            """;
        var product = new ProductDefinition
        {
            Name = "Cloudflare",
            Engine = new EngineReference("Cloudflare", new EngineConfig { Name = "Cloudflare", BaseUrl = "https://api.test", ItemsPaths = ["result"], ResultPath = ["result"] }),
            Sources = [new SourceDefinition { Kind = SourceKind.SwaggerTopLevel, Spec = "specs/cf.yaml", Convention = CrudConvention.Rest, ScopeTokens = [], ServerUrl = ServerUrlMode.PathOnly, Models = true, Module = "Fos.Cloudflare", Noun = "Cloudflare{Singular}" }],
        };

        var result = await Draft(product, ("cf.yaml", spec));

        var zone = Assert.Single(result.Modules["Fos.Cloudflare"]);
        Assert.Equal("model:Zone", zone.Models!["Get"]);
        Assert.Equal("model:Zone", zone.Models!["List"]);
        Assert.Equal(["id", "name"], Assert.Single(result.Models["Fos.Cloudflare"]).Properties.Select(p => p.JsonName));
    }

    [Fact]
    public async Task Operation_ids_name_writes_that_have_no_resource_of_their_own()
    {
        const string spec = """
            openapi: 3.0.0
            servers: [ { url: "https://api.test/api/v1" } ]
            paths:
              /organizations/{organizationId}/statuses: { get: { operationId: getOrganizationStatuses } }
              /networks/{networkId}/sm/devices/checkin: { post: { operationId: checkinNetworkSmDevices } }
              /devices/{serial}/reboot: { post: { operationId: rebootDevice } }
              /organizations/{organizationId}/claim: { post: { operationId: claimIntoOrganization } }
              /organizations/{organizationId}/devices/details/bulkUpdate: { post: { operationId: bulkUpdateOrganizationDevicesDetails } }
            """;
        var product = new ProductDefinition
        {
            Name = "Meraki",
            Engine = new EngineReference("Meraki", new EngineConfig { Name = "Meraki", BaseUrl = "https://api.test", ItemsPaths = [] }),
            Sources =
            [
                new SourceDefinition
                {
                    Kind = SourceKind.SwaggerTopLevel, Spec = "specs/meraki.yaml", Convention = CrudConvention.Rest, ScopeTokens = [], ServerUrl = ServerUrlMode.PathOnly,
                    NestedResources = true, OperationCmdlets = true, NounFromOperationId = true, Module = "Fos.Meraki",
                },
            ],
        };

        var result = await Draft(product, ("meraki.yaml", spec));
        var configs = result.Modules["Fos.Meraki"];
        var names = configs.Where(c => c.Operation is not null).Select(c => $"{c.Operation!.Verb}-{c.Noun}").Order().ToList();

        Assert.Equal(
        [
            "Invoke-MerakiNetworkSmDevicesCheckin",   // not a verb: Invoke, the word after the noun
            "Invoke-MerakiOrganizationClaim",         // claimIntoOrganization: without the preposition
            "Restart-MerakiDevice",                   // reboot is Restart
            "Set-MerakiOrganizationDevicesDetailsBulk", // bulkUpdate: the verb after bulk
        ], names);
        // English singulars: statuses is Status, not Statuse.
        Assert.Contains(configs, c => c.Noun == "MerakiOrganizationStatus");
    }

    [Fact]
    public async Task Monitor_actions_take_the_verb_their_last_segment_names_and_keep_their_names_unsingularized()
    {
        // FortiOS's monitor API: actions as POSTs to a last segment, read-outs that aren't collections, and a
        // parameter list written as a numbered object with a parameter listed twice.
        const string spec = """
            {
              "swagger": "2.0", "basePath": "/api/v2/monitor",
              "paths": {
                "/system/available-certificates": { "get": { "parameters": { "0": { "name": "scope", "in": "query", "type": "string" }, "1": { "name": "scope", "in": "query", "type": "string" } } } },
                "/system/os/reboot": { "post": { "summary": "Immediately reboot this device." } },
                "/firewall/policy/clear_counters": { "post": {} },
                "/sniffer/download/": { "post": { "summary": "Returns a PCAP file of the packet capture." } }
              }
            }
            """;
        var product = new ProductDefinition
        {
            Name = "Forti",
            Engine = new EngineReference("FortiOS", new EngineConfig { Name = "FortiOS", BaseUrl = "https://{fortigate}", ItemsPaths = ["results"] }),
            Sources =
            [
                new SourceDefinition
                {
                    Kind = SourceKind.SwaggerTopLevel, Spec = "specs/monitor.json", Convention = CrudConvention.Rest, ScopeTokens = [], ServerUrl = ServerUrlMode.PathOnly,
                    NestedResources = true, OperationCmdlets = true, QueryParameters = QueryStyles.Spec, Singular = SingularRule.None,
                    Module = "Fos.FortiOS", Noun = "FortiOSMonitor{Path}{Singular}",
                },
            ],
        };

        var result = await Draft(product, ("monitor.json", spec));
        var configs = result.Modules["Fos.FortiOS"];

        var certificates = Assert.Single(configs, c => c.Operation is null);
        Assert.Equal("FortiOSMonitorSystemAvailableCertificates", certificates.Noun);
        Assert.Equal("/api/v2/monitor/system/available-certificates", certificates.ListPathTemplate);
        Assert.Equal(["scope"], certificates.ListQueryParameters.Select(q => q.Name));
        Assert.Equal(
        [
            "Clear-FortiOSMonitorFirewallPolicyCounters",
            "Restart-FortiOSMonitorSystemOs",
            "Save-FortiOSMonitorSniffer",
        ], configs.Where(c => c.Operation is not null).Select(c => $"{c.Operation!.Verb}-{c.Noun}").Order());
    }
}
