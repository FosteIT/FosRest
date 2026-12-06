using System.Text.Json.Nodes;
using FosRest.Generator.Drafting;
using FosRest.Generator.Model;
using FosRest.Generator.Specs;

namespace FosRest.Generator.Products;

/// <summary>A drafted config whose answers get typed models (<see cref="SourceDefinition.Models"/>), and the spec operations behind it.</summary>
internal sealed record ModelSource(ResourceConfig Config, JsonObject Document, string Label, string Service, IReadOnlyList<(string Key, JsonNode? Operation, bool ListItem)> Answers);

public static partial class ProductDrafter
{
    /// <summary>What each of a resource's client methods answers with, by <see cref="ResourceConfig.Models"/> key.</summary>
    private static ModelSource ResourceModelSource(Candidate c, ResourceConfig config)
    {
        var paths = c.Document.Obj("paths");
        var answers = new List<(string, JsonNode?, bool)>();
        if (config.Verbs.Contains("Get"))
        {
            answers.Add(("List", paths.Prop(c.ListPath).Prop("get"), true));
            if (c.ItemPath is not null) answers.Add(("Get", paths.Prop(c.ItemPath).Prop("get"), false));
        }
        if (config.Verbs.Contains("New"))
            answers.Add(("New", string.Equals(config.CreateVerb, "Put", StringComparison.OrdinalIgnoreCase) ? paths.Prop(c.ItemPath!).Prop("put") : paths.Prop(c.ListPath).Prop("post"), false));
        if (config.Verbs.Contains("Set") && c.ItemPath is not null)
            answers.Add(("Set", paths.Prop(c.ItemPath).Prop((config.UpdateVerb ?? "patch").ToLowerInvariant()), false));
        return new ModelSource(config, c.Document, c.SpecLabel, c.Service, answers);
    }

    /// <summary>
    /// Each module's models, one <see cref="ModelBuilder"/> a module, in the order its configs were drafted; the configs'
    /// <see cref="ResourceConfig.Models"/> filled in with the final names.
    /// </summary>
    private static void DraftModels(ProductDefinition product, IReadOnlyList<ModelSource> sources, DraftResult result)
    {
        foreach (var (module, configs) in result.Modules)
        {
            var mine = configs.Select(c => sources.FirstOrDefault(s => ReferenceEquals(s.Config, c))).OfType<ModelSource>().ToList();
            if (mine.Count == 0) continue;
            // Where the module's engine finds a list's items (a module's resources share one engine).
            var engine = mine[0].Config.Engine;
            var config = product.FindEngine(engine)?.Definition
                ?? FosRest.Engine.BuiltInEngines.All.FirstOrDefault(e => string.Equals(e.Name, engine, StringComparison.OrdinalIgnoreCase));
            var builder = new ModelBuilder(config?.ItemsPaths ?? ["value"], config?.ResultPath);
            foreach (var s in mine)
            {
                var name = ModelNameOf(s.Config);
                foreach (var (key, operation, listItem) in s.Answers)
                {
                    if (builder.ResponseType(s.Document, s.Label, s.Service, operation, name, listItem) is not { } type) continue;
                    (s.Config.Models ??= new Dictionary<string, string>(StringComparer.Ordinal))[key] = type;
                }
            }
            var (models, rename) = builder.Finish([JsonContextName(module)]);
            foreach (var s in mine.Where(s => s.Config.Models is not null))
                s.Config.Models = s.Config.Models!.ToDictionary(kv => kv.Key, kv => rename(kv.Value), StringComparer.Ordinal);
            if (models.Count > 0) result.Models[module] = models;
        }
    }

    /// <summary>An inline answer's model name: the noun without the engine, <c>Incident</c>; an operation's answer adds <c>Result</c>.</summary>
    private static string ModelNameOf(ResourceConfig config)
    {
        var noun = config.Noun.Length > config.Engine.Length && config.Noun.StartsWith(config.Engine, StringComparison.Ordinal) ? config.Noun[config.Engine.Length..] : config.Noun;
        return ModelBuilder.ModelName(config.Operation is null ? noun : noun + "Result");
    }

    /// <summary>The module's System.Text.Json context class, which no model may be named: <c>TOPdeskJsonContext</c> for Fos.TOPdesk.</summary>
    public static string JsonContextName(string module) =>
        Naming.Identifier(string.Concat(module.Split('.').Skip(module.Contains('.') ? 1 : 0).Select(Naming.PascalCase))) + "JsonContext";
}
