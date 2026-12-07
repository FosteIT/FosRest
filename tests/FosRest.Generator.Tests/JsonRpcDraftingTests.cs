using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using FosRest.Engine;
using FosRest.Generator.Drafting;
using FosRest.Generator.Model;
using FosRest.Generator.Products;
using FosRest.Generator.Specs;

namespace FosRest.Generator.Tests;

/// <summary>FortiManager's JSON-RPC specs, drafted as the REST API they amount to.</summary>
public class JsonRpcDraftingTests
{
    /// <summary>
    /// A spec as Fortinet writes them: each path a URL and a JSON-RPC method, every one a POST of an envelope whose
    /// <c>params[0]</c> has the url, the data and the other fields.
    /// </summary>
    private static string Spec(params string[] keys)
    {
        var paths = new JsonObject();
        foreach (var key in keys)
        {
            var method = Regex.Match(key, @"\((\w+)\)$").Groups[1].Value;
            var url = key[..key.LastIndexOf(" (", StringComparison.Ordinal)];
            var parameters = new JsonArray();
            foreach (Match m in Regex.Matches(url, @"\{(\w+)\}"))
                parameters.Add(new JsonObject { ["name"] = m.Groups[1].Value, ["in"] = "path", ["required"] = true, ["type"] = "string" });
            var fields = new JsonObject { ["url"] = new JsonObject { ["type"] = "string" } };
            if (method == "get")
            {
                fields["fields"] = new JsonObject { ["type"] = "array", ["items"] = new JsonObject { ["type"] = "string" } };
                fields["option"] = new JsonObject { ["type"] = "string", ["enum"] = new JsonArray("count", "chksum") };
            }
            var address = new JsonObject { ["$ref"] = "#/definitions/pm.config.firewall.address" };
            if (method == "add") fields["data"] = new JsonObject { ["type"] = "array", ["items"] = address };
            else if (method is "set" or "update") fields["data"] = address;
            parameters.Add(new JsonObject
            {
                ["name"] = "body", ["in"] = "body",
                ["schema"] = new JsonObject { ["properties"] = new JsonObject { ["method"] = new JsonObject { ["type"] = "string" }, ["params"] = new JsonObject { ["type"] = "array", ["items"] = new JsonObject { ["properties"] = fields } } } },
            });
            paths[key] = new JsonObject
            {
                ["post"] = new JsonObject
                {
                    ["summary"] = $"{method} {url}",
                    ["parameters"] = parameters,
                    ["responses"] = new JsonObject { ["200"] = new JsonObject { ["schema"] = new JsonObject { ["properties"] = new JsonObject { ["result"] = new JsonObject { ["type"] = "array", ["items"] = new JsonObject { ["properties"] = new JsonObject { ["data"] = address.DeepClone() } } } } } } },
                },
            };
        }
        // The entry, and its key as Fortinet names it: mkey.<definition>.
        var definitions = new JsonObject
        {
            ["pm.config.firewall.address"] = new JsonObject { ["type"] = "object", ["properties"] = new JsonObject { ["name"] = new JsonObject { ["type"] = "string" }, ["subnet"] = new JsonObject { ["type"] = "string" } } },
            ["mkey.pm.config.firewall.address"] = new JsonObject { ["type"] = "object", ["properties"] = new JsonObject { ["name"] = new JsonObject { ["type"] = "string", ["format"] = "string" } } },
        };
        return new JsonObject { ["swagger"] = "2.0", ["x-service-type"] = "json-rpc", ["basePath"] = "/jsonrpc", ["paths"] = paths, ["definitions"] = definitions }.ToJsonString();
    }

    private static string[] Table(string table, string entry) =>
        [$"{table} (get)", $"{table} (add)", $"{table} (set)", $"{entry} (get)", $"{entry} (set)", $"{entry} (update)", $"{entry} (delete)", $"{entry} (clone)"];

    private static async Task<DraftResult> Draft(SourceDefinition source, params (string File, string Spec)[] specs)
    {
        var dir = Directory.CreateTempSubdirectory("fosrest-test-").FullName;
        try
        {
            Directory.CreateDirectory(Path.Combine(dir, "specs"));
            foreach (var (file, spec) in specs) await File.WriteAllTextAsync(Path.Combine(dir, "specs", file), spec);
            var product = new ProductDefinition
            {
                Name = "Forti",
                Engine = new EngineReference("FortiManager", new EngineConfig { Name = "FortiManager", BaseUrl = "https://{fortimanager}", ItemsPaths = [], JsonRpc = new JsonRpcConfig() }),
                Sources = [source],
            };
            return await ProductDrafter.DraftAsync(product, new DraftOptions { ProductDirectory = dir, Log = new CollectingDraftLog() });
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    private static SourceDefinition Source(string noun = "FortiManager{Parent}{Singular}", string collisionNoun = "FortiManager{Path}{Singular}") => new()
    {
        Kind = SourceKind.SwaggerTopLevel, Spec = "specs/*.json", Convention = CrudConvention.Rest, ScopeTokens = [], ServerUrl = ServerUrlMode.PathOnly,
        NestedResources = true, OperationCmdlets = true, QueryParameters = QueryStyles.Spec,
        Module = "Fos.FortiManager", Noun = noun, CollisionNoun = collisionNoun,
        OptionalPathPrefixes =
        [
            new OptionalPathPrefix { Prefix = "/pm/config/adom/{adom}", Without = "/pm/config/global" },
            new OptionalPathPrefix { Prefix = "/dvmdb/adom/{adom}", Without = "/dvmdb/global" },
        ],
        LocationPrefixes = ["/pm/config/adom/{adom}/obj", "/pm/config/global/obj"],
    };

    [Fact]
    public async Task An_adom_table_and_its_global_twin_are_one_resource_with_an_optional_adom_named_after_what_follows_obj()
    {
        var spec = Spec([
            .. Table("/pm/config/adom/{adom}/obj/firewall/address", "/pm/config/adom/{adom}/obj/firewall/address/{address}"),
            .. Table("/pm/config/global/obj/firewall/address", "/pm/config/global/obj/firewall/address/{address}"),
        ]);

        var result = await Draft(Source(), ("pm_config_firewall.json", spec));
        var configs = result.Modules["Fos.FortiManager"];

        var address = Assert.Single(configs, c => c.Operation is null);
        Assert.Equal("FortiManagerFirewallAddress", address.Noun);
        // The paths are the URLs: no /jsonrpc base path.
        Assert.Equal("/pm/config/adom/{Adom}/obj/firewall/address", address.ListPathTemplate);
        Assert.Equal("/pm/config/adom/{Adom}/obj/firewall/address/{Address}", address.ResourcePathTemplate);
        Assert.Equal(["Get", "New", "Set", "Remove"], address.Verbs);
        Assert.Equal("Adom", address.OptionalPrefix?.Param);
        Assert.Equal("/pm/config/adom/{Adom}", address.OptionalPrefix?.Prefix);
        Assert.Equal("/pm/config/global/obj/firewall/address", address.OptionalPrefix?.PathWithout(address.ListPathTemplate!));
        // An add's array of objects is a New of one.
        Assert.Equal(["name", "subnet"], address.Properties.Select(p => p.JsonName).Order());
        // The mkey is what New needs.
        Assert.Equal(["name"], address.Properties.Where(p => p.RequiredForNew).Select(p => p.JsonName));
        // params fields are query parameters: an array as JSON, a string as itself.
        Assert.Equal(PropertyTypes.Json, Assert.Single(address.ListQueryParameters, q => q.Name == "fields").Type);
        Assert.Equal("string", Assert.Single(address.ListQueryParameters, q => q.Name == "option").Type);

        // Set is the full replace (set), the other update the patch; clone an action on the entry, its method carried.
        var operations = configs.Where(c => c.Operation is not null).ToDictionary(c => $"{c.Operation!.Verb}-{c.Noun}");
        Assert.Equal(["Copy-FortiManagerFirewallAddress", "Update-FortiManagerFirewallAddress"], operations.Keys.Order());
        var copy = operations["Copy-FortiManagerFirewallAddress"].Operation!;
        Assert.Equal("POST", copy.Method);
        Assert.Equal("clone", copy.RpcMethod);
        Assert.Equal("/pm/config/adom/{Adom}/obj/firewall/address/{Address}", copy.PathTemplate);
        Assert.Equal("PATCH", operations["Update-FortiManagerFirewallAddress"].Operation!.Method);
        Assert.All(operations.Values, o => Assert.Equal("Adom", o.OptionalPrefix?.Param));
        // Nothing of the global path is left: its twin stands for it.
        Assert.DoesNotContain(configs, c => (c.ListPathTemplate ?? c.Operation?.PathTemplate ?? "").Contains("/global/", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Twins_in_different_files_fold_and_a_table_without_one_keeps_its_adom_mandatory()
    {
        var global = Spec("/dvmdb/global/workspace/lock (exec)", "/pm/config/global/obj/firewall/vip (get)");
        var adom = Spec("/dvmdb/adom/{adom}/workspace/lock (exec)", "/pm/config/adom/{adom}/obj/firewall/address (get)",
            "/pm/config/adom/{adom}/obj/firewall/vip (get)");

        var result = await Draft(Source(), ("dvmdb_global.json", global), ("dvmdb_adom.json", adom));
        var configs = result.Modules["Fos.FortiManager"];

        var lockWorkspace = Assert.Single(configs, c => c.Operation is not null);
        Assert.Equal("Lock-FortiManagerWorkspace", $"{lockWorkspace.Operation!.Verb}-{lockWorkspace.Noun}");
        Assert.Equal("/dvmdb/adom/{Adom}/workspace/lock", lockWorkspace.Operation.PathTemplate);
        Assert.Equal("/dvmdb/global/workspace/lock", lockWorkspace.OptionalPrefix?.PathWithout(lockWorkspace.Operation.PathTemplate));
        Assert.Equal("exec", lockWorkspace.Operation.RpcMethod);

        Assert.NotNull(Assert.Single(configs, c => c.Noun == "FortiManagerFirewallVip").OptionalPrefix);
        Assert.Null(Assert.Single(configs, c => c.Noun == "FortiManagerFirewallAddress").OptionalPrefix);
    }

    [Fact]
    public void A_twin_folded_by_one_prefix_keeps_it_and_the_path_a_later_one_would_fold_stays()
    {
        var document = SpecLoader.Load(Write(Spec("/dvmdb/global/revision (get)", "/dvmdb/revision (get)", "/dvmdb/adom/{adom}/revision (get)")));
        var rest = JsonRpcSpec.ToRest(document,
        [
            new OptionalPathPrefix { Prefix = "/dvmdb/adom/{adom}", Without = "/dvmdb/global" },
            new OptionalPathPrefix { Prefix = "/dvmdb/adom/{adom}", Without = "/dvmdb" },
        ]);

        var paths = rest.Obj("paths")!;
        Assert.Equal(["/dvmdb/adom/{adom}/revision", "/dvmdb/revision"], paths.Select(p => p.Key).Order());
        Assert.Equal("/dvmdb/global", paths["/dvmdb/adom/{adom}/revision"]!["get"]![JsonRpcSpec.OptionalPrefixExtension]!["without"]!.GetValue<string>());
    }

    [Fact]
    public async Task Collections_named_after_their_entries_name_what_is_below_them()
    {
        // pkg/{pkg} and pblock/{pblock} are collections, not keys: a package's policies and a policy block's are two resources.
        var spec = Spec([
            .. Table("/pm/config/adom/{adom}/pkg/{pkg}/firewall/policy", "/pm/config/adom/{adom}/pkg/{pkg}/firewall/policy/{policy}"),
            .. Table("/pm/config/adom/{adom}/pblock/{pblock}/firewall/policy", "/pm/config/adom/{adom}/pblock/{pblock}/firewall/policy/{policy}"),
        ]);
        var source = Source();
        source.OptionalPathPrefixes.Clear();

        var result = await Draft(source, ("pm_config_pkg.json", spec));
        var resources = result.Modules["Fos.FortiManager"].Where(c => c.Operation is null).ToList();

        Assert.Equal(["FortiManagerPblockFirewallPolicy", "FortiManagerPkgFirewallPolicy"], resources.Select(r => r.Noun).Order());
        Assert.Contains(result.Modules["Fos.FortiManager"], c => c.Operation is { Verb: "Copy" } && c.Noun == "FortiManagerPblockFirewallPolicy");
    }

    [Fact]
    public async Task New_needs_the_key_the_spec_names_not_a_property_sharing_the_placeholder_and_not_a_number_the_server_gives()
    {
        // gtp/apn/{apn} is keyed by name; its apn property is a value.
        var named = JsonNode.Parse(Spec(Table("/pm/config/adom/{adom}/obj/gtp/apn", "/pm/config/adom/{adom}/obj/gtp/apn/{apn}")))!.AsObject();
        named["definitions"]!["pm.config.firewall.address"]!["properties"]!["apn"] = new JsonObject { ["type"] = "string" };
        // A policy's id is a sequence: the server numbers it.
        var numbered = JsonNode.Parse(Spec(Table("/pm/config/adom/{adom}/obj/firewall/policy", "/pm/config/adom/{adom}/obj/firewall/policy/{policy}")))!.AsObject();
        numbered["definitions"]!["mkey.pm.config.firewall.address"]!["properties"]!["name"]!["format"] = "sequence";

        var apn = Assert.Single((await Draft(Source(), ("gtp.json", named.ToJsonString()))).Modules["Fos.FortiManager"], c => c.Operation is null);
        Assert.Equal(["name"], apn.Properties.Where(p => p.RequiredForNew).Select(p => p.JsonName));
        Assert.Contains(apn.Properties, p => p.JsonName == "apn");
        var policy = Assert.Single((await Draft(Source(), ("policy.json", numbered.ToJsonString()))).Modules["Fos.FortiManager"], c => c.Operation is null);
        Assert.DoesNotContain(policy.Properties, p => p.RequiredForNew);
    }

    /// <summary>
    /// A spec as FortiAnalyzer's own modules are written: the path without the ADOM, the URL with it in its url field's enum
    /// (<c>/logview/adom/&lt;adom-name&gt;/logsearch</c>), and an apiver every call must send.
    /// </summary>
    private static string AnalyzerSpec(params (string Key, string Url)[] operations)
    {
        var paths = new JsonObject();
        foreach (var (key, url) in operations)
        {
            var parameters = new JsonArray();
            foreach (Match m in Regex.Matches(key, @"\{([\w-]+)\}"))
                parameters.Add(new JsonObject { ["name"] = m.Groups[1].Value, ["in"] = "path", ["required"] = true, ["type"] = "string" });
            var fields = new JsonObject
            {
                ["url"] = new JsonObject { ["type"] = "string", ["enum"] = new JsonArray(url) },
                ["apiver"] = new JsonObject { ["type"] = "number", ["enum"] = new JsonArray(3) },
                ["limit"] = new JsonObject { ["type"] = "integer" },
            };
            parameters.Add(new JsonObject
            {
                ["name"] = "body", ["in"] = "body",
                ["schema"] = new JsonObject { ["properties"] = new JsonObject { ["params"] = new JsonObject { ["type"] = "array", ["items"] = new JsonObject { ["required"] = new JsonArray("url", "apiver"), ["properties"] = fields } } } },
            });
            paths[key] = new JsonObject
            {
                ["post"] = new JsonObject
                {
                    ["parameters"] = parameters,
                    ["responses"] = new JsonObject { ["200"] = new JsonObject { ["schema"] = new JsonObject { ["properties"] = new JsonObject { ["result"] = new JsonObject { ["type"] = "array", ["items"] = new JsonObject { ["properties"] = new JsonObject { ["data"] = new JsonObject { ["type"] = "object" } } } } } } } },
                },
            };
        }
        return new JsonObject { ["swagger"] = "2.0", ["x-service-type"] = "json-rpc", ["basePath"] = "/jsonrpc", ["paths"] = paths }.ToJsonString();
    }

    [Fact]
    public async Task The_url_its_spec_allows_puts_the_adom_back_and_a_parameter_with_one_value_is_sent_not_asked_for()
    {
        var spec = AnalyzerSpec(
            ("/logview/logsearch(add)", "/logview/adom/<adom-name>/logsearch"),
            ("/logview/logsearch/{tid}(get)", "/logview/adom/<adom-name>/logsearch/<tid>"),
            ("/logview/logsearch/{tid}(delete)", "/logview/adom/<adom-name>/logsearch/<tid>"),
            ("/soar/indicator/block(execute)", "/soar/adom/<adom-name>/indicator/block/"),
            // The enum stops short of the path: the ADOM goes in, the rest follows.
            ("/eventmgmt/mitre-attack-matrix/technique/{techid}(add)", "/eventmgmt/adom/<adom-name>/mitre-attack-matrix"),
            // An enum that isn't the path with more to it is left alone.
            ("/ioc/license/state(get)", "/ioc/license/state"),
            ("/logview/pcapfile(get)", "/logview/logstats"));
        var source = Source("FortiAnalyzer{Path}{Singular}", "FortiAnalyzer{Path}{Singular}");
        source.OptionalPathPrefixes.Clear();
        source.LocationPrefixes.Clear();
        source.LocationPrefixes.Add("/*/adom/{adom}");
        var result = await Draft(source, ("logview.json", spec));
        var configs = result.Modules["Fos.FortiManager"];
        string Name(ResourceConfig c) => c.Operation is { } o ? $"{o.Verb}-{c.Noun}" : $"{string.Join('/', c.Verbs)} {c.Noun}";
        var byName = configs.ToDictionary(Name);

        var search = byName["New-FortiAnalyzerLogviewLogsearch"];
        Assert.Equal("/logview/adom/{Adom}/logsearch", search.Operation!.PathTemplate);
        Assert.Equal("""{"apiver":3}""", search.FixedParameters?.ToJsonString());
        Assert.Equal(["limit"], search.Operation.QueryParameters.Select(q => q.Name));
        var results = Assert.Single(configs, c => c.Operation is null && c.Noun == "FortiAnalyzerLogviewLogsearch");
        Assert.Equal("/logview/adom/{Adom}/logsearch/{Tid}", results.ResourcePathTemplate ?? results.ListPathTemplate);
        Assert.Equal("""{"apiver":3}""", results.FixedParameters?.ToJsonString());
        Assert.DoesNotContain(results.ListQueryParameters.Concat(results.GetQueryParameters), q => q.Name == "apiver");

        var block = byName["Block-FortiAnalyzerSoarIndicator"].Operation!;
        Assert.Equal(("/soar/adom/{Adom}/indicator/block", "execute"), (block.PathTemplate, block.RpcMethod));
        Assert.Contains(configs, c => c.Operation?.PathTemplate == "/eventmgmt/adom/{Adom}/mitre-attack-matrix/technique/{Techid}");
        Assert.Contains(configs, c => c.ListPathTemplate == "/ioc/license/state");
        Assert.Contains(configs, c => c.ListPathTemplate == "/logview/pcapfile");
    }

    [Theory]
    [InlineData("/logview/adom/{adom}/logsearch", "/logview/logsearch")]
    [InlineData("/report/adom/{adom}/config/chart/{chart_name}/table-columns", "/report/config/chart/{chart_name}/table-columns")]
    // An action on the ADOM itself is the module's.
    [InlineData("/report/adom", "/report")]
    [InlineData("/report/run", "/report/run")]
    [InlineData("/cli/global/system/dns", "/system/dns")]
    public void A_location_prefix_may_have_any_segment_where_it_says_star(string path, string named) =>
        Assert.Equal(named, ProductDrafter.NamedPath(path, ["/*/adom/{adom}", "/cli/global"]));

    private static string Write(string spec)
    {
        var path = Path.Combine(Directory.CreateTempSubdirectory("fosrest-test-").FullName, "spec.json");
        File.WriteAllText(path, spec);
        return path;
    }
}
