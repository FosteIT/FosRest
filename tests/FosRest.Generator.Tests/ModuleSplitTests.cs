using FosRest.Engine;
using FosRest.Generator.Drafting;
using FosRest.Generator.Emit;
using FosRest.Generator.Model;
using FosRest.Generator.Products;

namespace FosRest.Generator.Tests;

/// <summary>A source split into modules by path, with one module holding the engine's Connect for them all.</summary>
public class ModuleSplitTests
{
    private const string Spec = """
        openapi: 3.0.0
        servers: [ { url: "https://x.test/api" } ]
        paths:
          /widgets:
            get: {}
          /widgets/{id}:
            get: {}
          /widgets/{id}/parts:
            get: {}
          /widgets/{id}/parts/{partId}:
            get: {}
          /widgets/{id}/archive:
            post: {}
          /gadgets:
            get: {}
          /gadgets/{id}:
            get: {}
          /gadgets/{id}/parts:
            get: {}
          /gadgets/{id}/parts/{partId}:
            get: {}
          /status:
            get: {}
        """;

    private static async Task<(DraftResult Result, ProductDefinition Product)> Draft(bool beta = false)
    {
        var dir = Directory.CreateTempSubdirectory("fosrest-test-").FullName;
        try
        {
            Directory.CreateDirectory(Path.Combine(dir, "specs"));
            await File.WriteAllTextAsync(Path.Combine(dir, "specs", "things.yaml"), Spec);
            var product = new ProductDefinition
            {
                Name = "Thing",
                Engine = new EngineReference("Thing", new EngineConfig { Name = "Thing", BaseUrl = "https://x.test" }),
                Sources =
                [
                    new SourceDefinition
                    {
                        Kind = SourceKind.SwaggerTopLevel, Spec = "specs/*", Convention = CrudConvention.Rest, ScopeTokens = [], ServerUrl = ServerUrlMode.PathOnly,
                        NestedResources = true, OperationCmdlets = true, QueryParameters = QueryStyles.Spec,
                        // {Singular} alone: both parts are ThingPart - one noun in one module, before the split, so one cmdlet.
                        Module = "Fos.Thing", Noun = "Thing{Singular}", CollisionNoun = "Thing{Path}{Singular}", ConnectModule = "Fos.{Engine}",
                        Modules = new(StringComparer.OrdinalIgnoreCase) { ["Fos.Thing.Widgets"] = ["/widgets/**"], ["Fos.Thing.Gadgets"] = ["/gadgets/**"] },
                    },
                    .. (beta ? new[] { new SourceDefinition
                    {
                        Kind = SourceKind.SwaggerTopLevel, Spec = "specs/*", Convention = CrudConvention.Rest, ScopeTokens = [], ServerUrl = ServerUrlMode.PathOnly,
                        NestedResources = true, OperationCmdlets = true, QueryParameters = QueryStyles.Spec,
                        Engine = new EngineReference("ThingBeta", new EngineConfig { Name = "ThingBeta", BaseUrl = "https://x.test" }),
                        Module = "Fos.Thing.Beta", Noun = "{Engine}{Singular}", CollisionNoun = "{Engine}{Path}{Singular}", ConnectModule = "Fos.Thing.Beta",
                        // The gadgets its own way; the rest as Fos.Thing splits.
                        Modules = new(StringComparer.OrdinalIgnoreCase) { ["Fos.Thing.Beta.Gizmos"] = ["/gadgets/**"] },
                        ModulesLike = "Fos.Thing",
                    } } : []),
                ],
            };
            return (await ProductDrafter.DraftAsync(product, new DraftOptions { ProductDirectory = dir, Log = new CollectingDraftLog() }), product);
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    private static List<string> Names(IEnumerable<ResourceConfig> configs) =>
        configs.Select(c => c.Operation is { } o ? $"{o.Verb}-{c.Noun}" : c.Noun).Order(StringComparer.Ordinal).ToList();

    [Fact]
    public async Task A_source_splits_by_path_after_naming_so_a_noun_is_one_cmdlet_across_the_modules()
    {
        var (result, _) = await Draft();

        Assert.Equal(["Fos.Thing", "Fos.Thing.Gadgets", "Fos.Thing.Widgets"], result.Modules.Keys);
        // /widgets/** takes /widgets itself. ThingPart is the widgets' alone: the gadgets' is left out (and warned of) as it
        // is in one module - not Get-FosThingPart in two modules, the last imported hiding the other.
        Assert.Equal(["Invoke-ThingWidgetArchive", "ThingPart", "ThingWidget"], Names(result.Modules["Fos.Thing.Widgets"]));
        Assert.Equal(["ThingGadget"], Names(result.Modules["Fos.Thing.Gadgets"]));
        Assert.Contains(result.SameNounLosses, l => l.Path == "/gadgets/{id}/parts");
        // What no glob takes stays in the source's module.
        Assert.Equal(["ThingStatus"], Names(result.Modules["Fos.Thing"]));
        Assert.All(result.Modules.Values.SelectMany(c => c), c => Assert.Equal("Fos.Thing", c.ConnectModule));
        Assert.All(result.Modules, kv => Assert.All(kv.Value, c => Assert.Equal(kv.Key, c.Module)));
    }

    [Fact]
    public async Task The_connect_module_has_the_session_cmdlets_and_every_other_module_requires_it()
    {
        var (result, product) = await Draft();
        var outDir = Directory.CreateTempSubdirectory("fosrest-test-").FullName;
        try
        {
            // One service module asked for (fosrest build --only Fos.Thing.Widgets): its Connect module comes with it.
            var only = new SortedDictionary<string, List<ResourceConfig>>(StringComparer.OrdinalIgnoreCase) { ["Fos.Thing.Widgets"] = result.Modules["Fos.Thing.Widgets"] };
            var generated = ModuleGenerator.Generate(product, only, outDir, EngineReferenceMode.FromPackages("0.3.1"));

            var connect = generated.Modules.Single(m => m.ModuleName == "Fos.Thing");
            Assert.Equal(["Connect-FosThing", "Disconnect-FosThing", "Invoke-FosThingRequest"], connect.CmdletNames);
            Assert.Empty(connect.RequiredModules);
            Assert.Contains("every cmdlet of Fos.Thing and every module requiring it", CmdletEmitter.Engines(connect));

            var widgets = generated.Modules.Single(m => m.ModuleName == "Fos.Thing.Widgets");
            Assert.Equal(["Get-FosThingPart", "Get-FosThingWidget", "Invoke-FosThingWidgetArchive"], widgets.CmdletNames);
            Assert.DoesNotContain("Connect", CmdletEmitter.Engines(widgets).Split('\n').Where(l => l.Contains("[Cmdlet(", StringComparison.Ordinal)));
            var manifest = ProjectEmitter.Manifest(widgets, "0.3.1");
            Assert.Contains("RequiredModules      = @(@{ ModuleName = 'FosRest.Engine'; ModuleVersion = '0.3.1' }, @{ ModuleName = 'Fos.Thing'; ModuleVersion = '0.1.0' })", manifest);
            Assert.True(File.Exists(Path.Combine(outDir, "src", "Fos.Thing", "Fos.Thing.PowerShell", "Fos.Thing.psd1")));
        }
        finally { Directory.Delete(outDir, recursive: true); }
    }

    [Fact]
    public async Task Without_a_connect_module_every_module_has_its_own()
    {
        var (result, product) = await Draft();
        foreach (var c in result.Modules.Values.SelectMany(c => c)) c.ConnectModule = null;
        var m = ModuleModel.Create(product, "Fos.Thing.Gadgets", result.Modules["Fos.Thing.Gadgets"]);
        Assert.Contains("Connect-FosThing", m.CmdletNames);
        Assert.Empty(m.RequiredModules);
    }

    [Fact]
    public async Task A_source_splits_like_another_under_its_own_module_name()
    {
        var (result, _) = await Draft(beta: true);

        Assert.Equal(["Fos.Thing", "Fos.Thing.Beta", "Fos.Thing.Beta.Gizmos", "Fos.Thing.Beta.Widgets", "Fos.Thing.Gadgets", "Fos.Thing.Widgets"], result.Modules.Keys);
        Assert.Contains(result.Modules["Fos.Thing.Beta.Widgets"], c => c.Noun == "ThingBetaWidget");
        Assert.Contains(result.Modules["Fos.Thing.Beta.Gizmos"], c => c.Noun == "ThingBetaGadget");
        Assert.Equal(["ThingBetaStatus"], Names(result.Modules["Fos.Thing.Beta"]));
        Assert.All(result.Modules.Where(kv => kv.Key.StartsWith("Fos.Thing.Beta", StringComparison.Ordinal)).SelectMany(kv => kv.Value), c => Assert.Equal("Fos.Thing.Beta", c.ConnectModule));
    }
}
