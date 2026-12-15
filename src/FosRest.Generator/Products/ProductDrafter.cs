using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using FosRest.Generator.Azure;
using FosRest.Generator.Drafting;
using FosRest.Generator.Model;
using FosRest.Generator.Specs;

namespace FosRest.Generator.Products;

/// <summary>A resource found during discovery, before drafting.</summary>
public sealed class Candidate
{
    public required string Service { get; init; }
    public required string Module { get; init; }
    public required JsonObject Document { get; init; }
    public required string SpecLabel { get; init; }
    public required SourceDefinition Source { get; init; }
    public string? ItemPath { get; init; }
    public required string ListPath { get; init; }
    public string? IdParam { get; init; }
    public string? ApiVersion { get; init; }
    public required string DefaultNoun { get; set; }
    /// <summary>
    /// The noun with the whole path folded in (<c>{Parent}</c> as <c>{Path}</c>): for a resource whose default noun
    /// another path in the same API already has, e.g. <c>/requester/incidents/call_types</c> beside <c>/incidents/call_types</c>.
    /// </summary>
    public string? PathNoun { get; init; }
    public required string Area { get; init; }
    public string? CollisionNoun { get; set; }
    public string FinalNoun { get; set; } = "";
}

public sealed record DraftFailure(string Module, string Noun, string Path, string Error);
public sealed record NounCollision(string Noun, IReadOnlyList<string> Services);
/// <summary>A resource left out because another path of its module has the same noun, and only one is kept.</summary>
public sealed record SameNounLoss(string Module, string Noun, string Path, string KeptPath);

/// <summary>What drafting a product produced: resource configs by module, and everything that went wrong on the way.</summary>
public sealed class DraftResult
{
    public SortedDictionary<string, List<ResourceConfig>> Modules { get; } = new(StringComparer.OrdinalIgnoreCase);
    public List<DraftFailure> DiscoveryFailures { get; } = [];
    public List<DraftFailure> DraftFailures { get; } = [];
    public List<NounCollision> Collisions { get; } = [];
    /// <summary>
    /// Resources left out for a noun a resource on another path has - not the same path in another spec file (an older API
    /// version), but a different resource: Meraki's <c>/organizations/{id}/networks</c> beside <c>/networks</c>.
    /// </summary>
    public List<SameNounLoss> SameNounLosses { get; } = [];
    /// <summary>Every operation of every spec read, and what became of it.</summary>
    public List<OperationCoverage> Coverage { get; } = [];
    public int CandidateCount { get; set; }
    /// <summary>How many of the configs are operation cmdlets (<see cref="ResourceConfig.Operation"/>).</summary>
    public int OperationCount { get; set; }
    /// <summary>Typed models by module, for sources with <see cref="SourceDefinition.Models"/>.</summary>
    public SortedDictionary<string, List<ModelConfig>> Models { get; } = new(StringComparer.OrdinalIgnoreCase);
}

public sealed class DraftOptions
{
    /// <summary>The product file's folder: relative spec paths and api-docs resolve against it.</summary>
    public required string ProductDirectory { get; init; }
    /// <summary>Where downloaded specs are cached. Default: api-docs beside the product file.</summary>
    public string? SpecCacheDirectory { get; init; }
    /// <summary>Where the Azure specs repository clone lives. Default: .cache beside the product file.</summary>
    public string? AzureRepositoryCache { get; init; }
    /// <summary>Download specs again.</summary>
    public bool Update { get; init; }
    /// <summary>Restrict an Azure catalog to these services (overrides the product's list).</summary>
    public IReadOnlyList<string>? Services { get; init; }
    /// <summary>Overrides every source's <see cref="SourceDefinition.DuplicateNouns"/>.</summary>
    public DuplicateNounRule? DuplicateNouns { get; init; }
    /// <summary>Draft every candidate, duplicate nouns included - for comparing against another generator, not for building.</summary>
    public bool KeepDuplicates { get; init; }
    /// <summary>
    /// Overrides every source's <see cref="SourceDefinition.Verbs"/>: <c>["*"]</c> for everything the spec supports, so a
    /// read-only product can still be built with its writes into another folder.
    /// </summary>
    public IReadOnlyList<string>? Verbs { get; init; }
    public int Parallelism { get; init; } = Environment.ProcessorCount;
    public IDraftLog Log { get; init; } = ConsoleDraftLog.Instance;
}

/// <summary>Turns a product definition into resource configs: discovery, nouns, cross-service collision resolution, drafting.</summary>
public static partial class ProductDrafter
{
    public static async Task<DraftResult> DraftAsync(ProductDefinition product, DraftOptions options, CancellationToken ct = default)
    {
        var result = new DraftResult();
        var candidates = new List<Candidate>();
        var specs = new List<SpecFile>();
        foreach (var source in product.Sources)
            candidates.AddRange(await DiscoverAsync(product, source, options, result, specs, ct));
        result.CandidateCount = candidates.Count;

        QualifyArmScopes(candidates, product);
        var deduped = Deduplicate(candidates, options.DuplicateNouns, options.KeepDuplicates ? null : result.SameNounLosses);
        WarnSameNounLosses(result.SameNounLosses, options.Log);
        result.Collisions.AddRange(ResolveNouns(deduped));
        if (options.KeepDuplicates)
        {
            // Every duplicate takes the noun its kept counterpart resolved to.
            var nouns = deduped.ToDictionary(c => (c.Module.ToLowerInvariant(), c.Service.ToLowerInvariant(), c.DefaultNoun.ToLowerInvariant()), c => c.FinalNoun);
            foreach (var c in candidates) c.FinalNoun = nouns[(c.Module.ToLowerInvariant(), c.Service.ToLowerInvariant(), c.DefaultNoun.ToLowerInvariant())];
            deduped = candidates.ToList();
        }

        var drafted = new System.Collections.Concurrent.ConcurrentDictionary<Candidate, ResourceConfig>();
        var failures = new System.Collections.Concurrent.ConcurrentBag<(int Order, DraftFailure Failure)>();
        var order = deduped.Select((c, i) => (c, i)).ToDictionary(x => x.c, x => x.i);
        await Parallel.ForEachAsync(deduped, new ParallelOptions { MaxDegreeOfParallelism = options.Parallelism, CancellationToken = ct }, (c, _) =>
        {
            try { drafted[c] = Draft(product, c, options); }
            catch (Exception ex) when (ex is InvalidDataException or ArgumentException or InvalidOperationException)
            {
                failures.Add((order[c], new DraftFailure(c.Module, c.FinalNoun, c.ItemPath ?? c.ListPath, ex.Message)));
            }
            return ValueTask.CompletedTask;
        });
        result.DraftFailures.AddRange(failures.OrderBy(f => f.Order).Select(f => f.Failure));

        var notes = new CoverageNotes();
        foreach (var c in candidates.Except(deduped))
        {
            var (status, cmdlet, reason) = Dropped(c, deduped, product.Prefix);
            notes.Note(c.Document, "get", c.ListPath, status, cmdlet, reason);
            if (c.ItemPath is not null) notes.Note(c.Document, "get", c.ItemPath, status, cmdlet, reason);
        }
        foreach (var (c, error) in deduped.Where(c => !drafted.ContainsKey(c)).Select(c => (c, failures.First(f => order[c] == f.Order).Failure.Error)))
            notes.Note(c.Document, "get", c.ListPath, CoverageStatus.Missing, null, "drafting failed: " + error);

        var modelSources = new List<ModelSource>();
        // Each config's source and spec paths, for the split.
        var sourceOf = new Dictionary<ResourceConfig, (SourceDefinition Source, string[] Paths)>(ReferenceEqualityComparer.Instance);
        foreach (var c in deduped)
        {
            if (!drafted.TryGetValue(c, out var config)) continue;
            NoteResource(notes, c, config);
            if (!result.Modules.TryGetValue(c.Module, out var list)) result.Modules[c.Module] = list = [];
            list.Add(config);
            sourceOf[config] = (c.Source, new[] { c.ListPath, c.ItemPath }.OfType<string>().ToArray());
            if (c.Source.Models && c.Source.Kind == SourceKind.SwaggerTopLevel) modelSources.Add(ResourceModelSource(c, config));
        }

        var withOperations = specs.Where(s => s.Source.OperationCmdlets && (VerbsOf(s.Source, options) is not { } verbs || verbs.Contains("Operations", StringComparer.OrdinalIgnoreCase))).ToList();
        if (withOperations.Count > 0)
        {
            // In drafting order, not the concurrent dictionary's: which resource owns a path shared by shape is the first.
            var inOrder = new Dictionary<Candidate, ResourceConfig>();
            foreach (var c in deduped) if (drafted.TryGetValue(c, out var config)) inOrder[c] = config;
            foreach (var (config, source, path) in DraftOperations(product, withOperations, inOrder, options, result, modelSources, notes))
            {
                if (!result.Modules.TryGetValue(config.Module, out var list)) result.Modules[config.Module] = list = [];
                list.Add(config);
                sourceOf[config] = (source, [path]);
                result.OperationCount++;
            }
        }
        if (modelSources.Count > 0) DraftModels(product, modelSources, result);
        WriteODataPaths(deduped, result);
        SplitModules(result, sourceOf, product.Sources);
        result.Coverage.AddRange(Coverage(specs, notes, options));
        return result;
    }

    /// <summary>
    /// Moves each config to the module its source's <see cref="SourceDefinition.Modules"/> gives its spec paths (matched
    /// as include and exclude are), once every name is settled so nouns stay unique across the split, and notes its
    /// <see cref="SourceDefinition.ConnectModule"/>. A split module gets its source module's models.
    /// </summary>
    internal static void SplitModules(DraftResult result, IReadOnlyDictionary<ResourceConfig, (SourceDefinition Source, string[] Paths)> sourceOf,
        IReadOnlyList<SourceDefinition> sources)
    {
        var maps = new Dictionary<SourceDefinition, List<KeyValuePair<string, List<string>>>>(ReferenceEqualityComparer.Instance);
        List<KeyValuePair<string, List<string>>> Map(SourceDefinition source)
        {
            if (maps.TryGetValue(source, out var map)) return map;
            map = [.. source.Modules];
            if (source.ModulesLike is { } like)
            {
                var other = sources.FirstOrDefault(s => !ReferenceEquals(s, source) && string.Equals(s.Module, like, StringComparison.OrdinalIgnoreCase))
                    ?? throw new InvalidOperationException($"modulesLike: no source has the module {like}.");
                map.AddRange(other.Modules.Select(kv => new KeyValuePair<string, List<string>>(
                    kv.Key.StartsWith(like, StringComparison.OrdinalIgnoreCase) ? source.Module + kv.Key[like.Length..] : kv.Key, kv.Value)));
            }
            return maps[source] = map;
        }

        foreach (var (module, configs) in result.Modules.ToList())
        {
            var moved = new List<ResourceConfig>();
            foreach (var config in configs)
            {
                if (!sourceOf.TryGetValue(config, out var of)) continue;
                var (source, paths) = of;
                if (source.ConnectModule is { } connect) config.ConnectModule = connect.Replace("{Engine}", config.Engine, StringComparison.Ordinal);
                // /users/** takes /users too: a module of everything under a path has the path itself.
                var target = Map(source).FirstOrDefault(kv => kv.Value.Any(g => paths.Any(p => PathFilter.Matches(g, p) || g.EndsWith("/**", StringComparison.Ordinal) && PathFilter.Matches(g, p + "/")))).Key;
                if (target is null || string.Equals(target, module, StringComparison.OrdinalIgnoreCase)) continue;
                config.Module = target;
                moved.Add(config);
            }
            if (moved.Count == 0) continue;
            var stay = configs.Except(moved).ToList();
            if (stay.Count > 0) result.Modules[module] = stay;
            else result.Modules.Remove(module);
            foreach (var group in moved.GroupBy(c => c.Module, StringComparer.OrdinalIgnoreCase))
            {
                if (result.Modules.TryGetValue(group.Key, out var list)) list.AddRange(group);
                else result.Modules[group.Key] = [.. group];
                if (result.Models.TryGetValue(module, out var models)) result.Models.TryAdd(group.Key, models);
            }
            if (stay.Count == 0) result.Models.Remove(module);
        }
    }

    /// <summary>
    /// One candidate per noun within a module. When several spec files define it (Azure services often keep older API
    /// versions in separate folders), the source's <see cref="DuplicateNounRule"/> picks. Discovery order is kept.
    /// A candidate on another path than the one kept is a different resource lost, not another version of it: added to
    /// <paramref name="losses"/>.
    /// </summary>
    internal static List<Candidate> Deduplicate(IReadOnlyList<Candidate> candidates, DuplicateNounRule? rule = null, List<SameNounLoss>? losses = null)
    {
        var sameByAnotherKey = QualifyByPath(candidates);
        return candidates
            .Select((c, i) => (c, i))
            .Where(x => !sameByAnotherKey.Contains(x.c))
            // Per service: the same noun from two APIs in one module is two resources, left to ResolveNouns to qualify.
            .GroupBy(x => (x.c.Module.ToLowerInvariant(), x.c.Service.ToLowerInvariant(), x.c.DefaultNoun.ToLowerInvariant()))
            .Select(g =>
            {
                var kept = (rule ?? g.First().c.Source.DuplicateNouns) == DuplicateNounRule.First
                    ? g.First()
                    : g.OrderByDescending(x => x.c.ApiVersion is { } v && !v.Contains("preview", StringComparison.OrdinalIgnoreCase))
                        .ThenByDescending(x => x.c.ApiVersion ?? "", StringComparer.Ordinal)
                        .ThenBy(x => x.i)
                        .First();
                // A list alone kept over the same list with its items from another spec file (Azure Storage's
                // .../blobServices beside .../blobServices/{name}): the one with the items, so they can be read.
                if (kept.c.ItemPath is null && g.FirstOrDefault(x => x.c.ItemPath is not null
                        && string.Equals(PathShape.Of(x.c.ListPath), PathShape.Of(kept.c.ListPath), StringComparison.OrdinalIgnoreCase)) is { c: not null } withItems)
                    kept = withItems;
                if (losses is not null)
                {
                    var keptShape = PathShape.Of(kept.c.ListPath);
                    foreach (var (c, _) in g.Where(x => x.c != kept.c && !string.Equals(PathShape.Of(x.c.ListPath), keptShape, StringComparison.OrdinalIgnoreCase)))
                        losses.Add(new SameNounLoss(c.Module, c.DefaultNoun, c.ListPath, kept.c.ListPath));
                }
                return kept;
            })
            .OrderBy(x => x.i)
            .Select(x => x.c)
            .ToList();
    }

    /// <summary>
    /// Azure's same resource at several scopes - locks of a resource group and of a subscription, deployments of a
    /// resource group, subscription, management group and the tenant - one noun each, as Azure PowerShell names them
    /// (New-AzSubscriptionDeployment): the resource group's plain, the others with their scope after the engine,
    /// AzureSubscriptionLock, AzureTenantDeployment. And the same at one scope from several providers (each provider's
    /// /providers/Microsoft.X/operations) with the provider, AzureAuthorizationOperation - but the module's own.
    /// </summary>
    /// <summary>
    /// The scope of an Azure path, the lowest rank named plain: a resource group's (0), a subscription's, a management
    /// group's, the tenant's, any scope a placeholder stands for, any resource of any provider (the locks and policy
    /// assignments of .../providers/{resourceProviderNamespace}/{parentResourcePath}/{resourceType}/{resourceName}), and
    /// any child of one.
    /// </summary>
    internal static (int Rank, string Word) ArmScope(string path)
    {
        // A child of any resource (Maintenance's .../{resourceParentType}/{resourceParentName}/{resourceType}/{resourceName}).
        if (Regex.IsMatch(path, @"/providers/\{[^}]+\}(/\{[^}]+\}){4}/", RegexOptions.IgnoreCase)) return (6, "ChildResource");
        if (Regex.IsMatch(path, @"/providers/\{[^}]+\}/\{", RegexOptions.IgnoreCase)) return (5, "Resource");
        if (Regex.IsMatch(path, @"^/subscriptions/\{[^}]+\}/resourcegroups/\{[^}]+\}/", RegexOptions.IgnoreCase)) return (0, "");
        if (Regex.IsMatch(path, @"^/subscriptions/\{[^}]+\}/", RegexOptions.IgnoreCase)) return (1, "Subscription");
        if (Regex.IsMatch(path, @"^/providers/Microsoft\.Management/managementGroups/\{[^}]+\}/", RegexOptions.IgnoreCase)) return (2, "ManagementGroup");
        // Any scope a placeholder stands for (/{scope}/providers/...); else the tenant's (/providers/..., /offers).
        if (path.StartsWith("/{", StringComparison.Ordinal)) return (4, "Scope");
        return (3, "Tenant");
    }

    /// <summary>A noun with an Azure scope word after the engine: AzureDeploymentWhatIf → AzureSubscriptionDeploymentWhatIf.</summary>
    internal static string WithArmScope(string noun, string engine, string word) =>
        word.Length == 0 || !noun.StartsWith(engine, StringComparison.Ordinal) || noun[engine.Length..].StartsWith(word, StringComparison.Ordinal)
            ? noun : engine + word + noun[engine.Length..];

    internal static void QualifyArmScopes(List<Candidate> candidates, ProductDefinition product)
    {
        // The last provider namespace, its company left out: Authorization of /providers/Microsoft.Authorization/operations,
        // UpdateAdmin of Microsoft.Update.Admin.
        static string? Provider(string path) => Regex.Matches(path, @"/providers/([^/{}]+)", RegexOptions.IgnoreCase).LastOrDefault() is { } m
            ? string.Concat(m.Groups[1].Value.Split('.').Skip(m.Groups[1].Value.Contains('.') ? 1 : 0).Select(Naming.PascalCase)) : null;
        void Qualify(Candidate c, string word)
        {
            if (word.Length == 0) return;
            var engine = product.EngineOf(c.Source).Name;
            var tail = c.DefaultNoun.StartsWith(engine, StringComparison.Ordinal) ? c.DefaultNoun[engine.Length..] : c.DefaultNoun;
            // Before the noun's own part: AzureSubscriptionDeployment, and its collision noun AzureResourcesSubscriptionDeployment.
            string With(string noun) => noun.EndsWith(tail, StringComparison.Ordinal) ? noun[..^tail.Length] + word + tail : noun + word;
            c.DefaultNoun = With(c.DefaultNoun);
            if (c.CollisionNoun is not null) c.CollisionNoun = With(c.CollisionNoun);
        }

        var arm = candidates.Where(c => c.Source.Convention == CrudConvention.Arm && !c.Source.Nouns.ContainsKey(c.ListPath) && (c.ItemPath is null || !c.Source.Nouns.ContainsKey(c.ItemPath)));
        foreach (var group in arm.GroupBy(c => (c.Module.ToLowerInvariant(), c.Service.ToLowerInvariant(), c.DefaultNoun.ToLowerInvariant())).Where(g => g.Count() > 1).ToList())
        {
            var byScope = group.GroupBy(c => ArmScope(c.ListPath)).OrderBy(g => g.Key.Rank).ToList();
            if (byScope.Count > 1)
                foreach (var scope in byScope.Skip(1))
                    foreach (var c in scope) Qualify(c, scope.Key.Word);
            // One scope, several providers: each by its provider, but the module's own (Microsoft.Resources in Resources).
            foreach (var scope in byScope)
            {
                var byProvider = scope.GroupBy(c => Provider(c.ListPath) ?? "", StringComparer.OrdinalIgnoreCase).ToList();
                if (byProvider.Count < 2) continue;
                foreach (var provider in byProvider.Where(p => !string.Equals(p.Key, p.First().Service, StringComparison.OrdinalIgnoreCase)))
                    foreach (var c in provider) Qualify(c, provider.Key);
            }
        }
    }

    /// <summary>
    /// One warning per module for the resources <see cref="Deduplicate"/> left out on a noun another path has - nothing
    /// else says they're gone - and each of them with --verbose.
    /// </summary>
    private static void WarnSameNounLosses(IReadOnlyList<SameNounLoss> losses, IDraftLog log)
    {
        foreach (var module in losses.GroupBy(l => l.Module, StringComparer.OrdinalIgnoreCase))
        {
            var first = module.First();
            log.Warn($"{module.Key}: {module.Count()} resource(s) left out because a resource on another path has the same noun, " +
                $"e.g. {first.Path} ({first.Noun}, kept for {first.KeptPath}). Name them apart: more of the path in the source's noun " +
                "(\"{Engine}{Parent}{Singular}\"), or nouns by path. --verbose lists them.");
            foreach (var loss in module) log.Info($"  left out: {loss.Path} ({loss.Noun}, kept for {loss.KeptPath})");
        }
    }

    /// <summary>
    /// Where path nouns are drafted, the same noun from different paths of one API:
    /// <list type="bullet">
    /// <item>Paths with the same names are the same things by another key (<c>/incidents/number/{number}/actions</c>
    /// beside <c>/incidents/id/{id}/actions</c>, <c>/reservations/number/{number}</c> beside <c>/reservations</c>): the
    /// one with the fewest placeholders, then the shortest, stays; the others are returned, to be left out.</item>
    /// <item>Paths with different names are different resources, not versions of one: each takes its
    /// <see cref="Candidate.PathNoun"/> (<c>/requester/incidents/call_types</c> → RequesterIncidentCallType).</item>
    /// </list>
    /// </summary>
    private static HashSet<Candidate> QualifyByPath(IReadOnlyList<Candidate> candidates)
    {
        var sameByAnotherKey = new HashSet<Candidate>();
        var groups = candidates.Where(c => c.PathNoun is not null)
            .GroupBy(c => (c.Module.ToLowerInvariant(), c.Service.ToLowerInvariant(), c.DefaultNoun.ToLowerInvariant())).ToList();
        foreach (var group in groups)
        {
            var byNames = group.GroupBy(c => c.PathNoun!, StringComparer.OrdinalIgnoreCase).ToList();
            foreach (var names in byNames)
            {
                var shapes = names.GroupBy(c => PathShape.Of(c.ListPath), StringComparer.Ordinal)
                    .OrderBy(g => g.Key.Split("{}").Length).ThenBy(g => g.Key.Length).ToList();
                foreach (var other in shapes.Skip(1)) sameByAnotherKey.UnionWith(other);
            }
            if (byNames.Count > 1)
                foreach (var c in group.Where(c => !sameByAnotherKey.Contains(c))) c.DefaultNoun = c.PathNoun!;
        }
        return sameByAnotherKey;
    }

    /// <summary>
    /// Sets each candidate's final noun: a default noun produced by more than one service takes the collision noun
    /// (the service folded in), and so does any noun that qualifying made collide with one nobody flagged.
    /// </summary>
    internal static List<NounCollision> ResolveNouns(IReadOnlyList<Candidate> candidates)
    {
        var colliding = candidates.GroupBy(c => c.DefaultNoun, StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Select(c => c.Service).Distinct(StringComparer.OrdinalIgnoreCase).Count() > 1)
            .ToList();
        var collidingNouns = colliding.Select(g => g.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var c in candidates)
            c.FinalNoun = collidingNouns.Contains(c.DefaultNoun) && c.CollisionNoun is not null ? c.CollisionNoun : c.DefaultNoun;
        foreach (var group in candidates.GroupBy(c => c.FinalNoun, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1))
        {
            foreach (var c in group) if (c.CollisionNoun is not null) c.FinalNoun = c.CollisionNoun;
        }
        return colliding.Select(g => new NounCollision(g.Key, g.Select(c => c.Service).Distinct(StringComparer.OrdinalIgnoreCase).ToList())).ToList();
    }

    /// <summary>The spec's summary and description of each operation the config generates, and its documentation link.</summary>
    internal static void AddDocs(ResourceConfig config, JsonObject document, string? itemPath, string listPath)
    {
        var paths = document.Obj("paths");
        var listOps = paths.Prop(listPath);
        var itemOps = itemPath is null ? null : paths.Prop(itemPath);
        var operations = new Dictionary<string, JsonNode?>
        {
            ["List"] = listOps.Prop("get"),
            ["Get"] = itemOps.Prop("get"),
            ["New"] = string.Equals(config.CreateVerb, "Put", StringComparison.OrdinalIgnoreCase) ? itemOps.Prop("put") : listOps.Prop("post"),
            ["Set"] = itemOps.Prop((config.UpdateVerb ?? "patch").ToLowerInvariant()),
            ["Remove"] = itemOps.Prop("delete"),
        };

        var docs = new Dictionary<string, string>();
        foreach (var (key, op) in operations)
        {
            if (op is null) continue;
            var summary = op.Str("summary")?.Trim();
            var description = op.Str("description")?.Trim();
            // Specs often repeat the summary as the description's first sentence; say it once.
            if (!string.IsNullOrEmpty(summary) && !string.IsNullOrEmpty(description) && description.StartsWith(summary.TrimEnd('.'), StringComparison.OrdinalIgnoreCase))
                summary = null;
            var text = string.Join("\n\n", new[] { summary, description }.Where(s => !string.IsNullOrEmpty(s)));
            if (text.Length > 0) docs[key] = text;
        }
        config.Docs = docs.Count > 0 ? docs : null;
        config.DocsUrl = operations.Values.Select(op => op.Obj("externalDocs").Str("url")).FirstOrDefault(u => !string.IsNullOrEmpty(u));
    }

    /// <summary>
    /// The paths of modules drafted from OData <c>$metadata</c> written OData's way (<see cref="ODataSpec.ToODataPath"/>),
    /// from the keys and actions of every OData document the module's resources came from.
    /// </summary>
    private static void WriteODataPaths(IEnumerable<Candidate> candidates, DraftResult result)
    {
        foreach (var module in candidates.GroupBy(c => c.Module, StringComparer.Ordinal))
        {
            var odata = new JsonObject { ["keys"] = new JsonObject(), ["actions"] = new JsonObject() };
            foreach (var document in module.Select(c => c.Document).Distinct())
            {
                if (document.Obj(ODataSpec.Extension) is not { } extension) continue;
                foreach (var part in new[] { "keys", "actions" })
                    foreach (var (name, value) in extension.Obj(part) ?? [])
                        if (!odata.Obj(part)!.ContainsKey(name)) odata.Obj(part)![name] = value?.DeepClone();
            }
            if (odata.Obj("keys")!.Count == 0 && odata.Obj("actions")!.Count == 0) continue;
            if (!result.Modules.TryGetValue(module.Key, out var configs)) continue;
            foreach (var config in configs)
            {
                if (config.Operation is { } operation) { operation.PathTemplate = ODataSpec.ToODataPath(operation.PathTemplate, odata); continue; }
                if (!config.IsListOnly) config.ListPathTemplate ??= config.EffectiveListPath;
                if (config.ResourcePathTemplate is { } item) config.ResourcePathTemplate = ODataSpec.ToODataPath(item, odata);
                if (config.ListPathTemplate is { } list) config.ListPathTemplate = ODataSpec.ToODataPath(list, odata);
                if (config.OptionalPrefix is { } prefix)
                {
                    prefix.Prefix = ODataSpec.ToODataPath(prefix.Prefix, odata);
                    prefix.Without = ODataSpec.ToODataPath(prefix.Without, odata);
                }
            }
        }
    }

    /// <summary>The verbs a source's cmdlets are limited to: the override's, else its own. Null: all.</summary>
    internal static IReadOnlyList<string>? VerbsOf(SourceDefinition source, DraftOptions options) =>
        options.Verbs is { } o ? (o.Contains("*") ? null : o) : source.Verbs;

    private static ResourceConfig Draft(ProductDefinition product, Candidate c, DraftOptions options)
    {
        var log = options.Log;
        ResourceConfig config;
        if (c.Source.Kind == SourceKind.OpenApiTopLevel)
        {
            config = OpenApiTopLevel.Draft(c.Document, c.ItemPath!, c.ListPath, c.Module, product.EngineOf(c.Source).Name, c.Area, c.FinalNoun, c.IdParam!,
                c.ApiVersion ?? "v1.0", product.Prefix, log);
        }
        else
        {
            config = SwaggerTopLevel.Draft(c.Document, new SwaggerTopLevel.DraftRequest
            {
                ItemPath = c.ItemPath, ListPath = c.ListPath, Module = c.Module, Engine = product.EngineOf(c.Source).Name, Area = c.Area, Noun = c.FinalNoun,
                IdParam = c.IdParam, ApiVersion = c.ApiVersion, Convention = c.Source.Convention, ServerVariableParams = c.Source.ServerVariableParams, Server = c.Source.Server,
                ServerPathOnly = c.Source.ServerUrl == ServerUrlMode.PathOnly, QueryStyle = c.Source.QueryParameters, HiddenQueryParameters = c.Source.HiddenQueryParameters,
                OffsetParameters = c.Source.OffsetParameters,
                Prefix = product.Prefix,
                Nested = c.Source.NestedResources,
            }, log);
        }

        if (VerbsOf(c.Source, options) is { } verbs) config.Verbs = config.Verbs.Where(v => verbs.Contains(v, StringComparer.OrdinalIgnoreCase)).ToList();
        AddDocs(config, c.Document, c.ItemPath, c.ListPath);
        config.DocsUrl ??= c.Source.DocsUrl?.Replace("{Service}", Uri.EscapeDataString(c.Service), StringComparison.Ordinal);
        foreach (var p in config.Properties.Where(p => c.Source.RequiredForNew.Contains(p.JsonName, StringComparer.OrdinalIgnoreCase)))
            p.RequiredForNew = true;
        return config;
    }

    private static async Task<List<Candidate>> DiscoverAsync(ProductDefinition product, SourceDefinition source, DraftOptions options, DraftResult result, List<SpecFile> specs, CancellationToken ct)
    {
        var cacheDir = options.SpecCacheDirectory ?? Path.Combine(options.ProductDirectory, "api-docs");
        var engine = product.EngineOf(source).Name;

        if (source.Kind == SourceKind.AzureCatalog)
        {
            var repo = AzureSpecCatalog.EnsureRepository(options.AzureRepositoryCache ?? Path.Combine(options.ProductDirectory, ".cache"), options.Update, options.Log.Info);
            var files = AzureSpecCatalog.List(repo, options.Services ?? source.Services);
            options.Log.Info($"Catalog: {files.Count} spec file(s).");

            var perFile = new List<Candidate>?[files.Count];
            await Parallel.ForEachAsync(Enumerable.Range(0, files.Count), new ParallelOptions { MaxDegreeOfParallelism = options.Parallelism, CancellationToken = ct }, async (i, token) =>
            {
                var file = files[i];
                try
                {
                    var local = await SpecSource.ResolveAsync(file.RawUrl, cacheDir, file.CacheFileName, options.Update, options.Log.Info, token);
                    var service = Naming.PascalCase(file.Service);
                    perFile[i] = FromSwagger(SpecLoader.Load(local), file.Path, source, engine, file.Service, service, file.Version, result, specs);
                }
                catch (Exception ex) when (ex is IOException or HttpRequestException or System.Text.Json.JsonException or InvalidDataException)
                {
                    lock (result) result.DiscoveryFailures.Add(new DraftFailure("", "", file.Path, ex.Message));
                }
            });
            return perFile.Where(c => c is not null).SelectMany(c => c!).ToList();
        }

        var spec = source.Spec ?? throw new InvalidDataException($"Source of kind {source.Kind} needs a spec.");
        if (!SpecSource.IsUrl(spec)) spec = Path.GetFullPath(spec, options.ProductDirectory);

        // A folder of specs (api-docs/specs/*, or api-docs/specs/**/*.json for its subfolders too): each file is its own spec,
        // its name (up to the first '_') its {Service}, so a noun two APIs share can be qualified per API.
        if (!SpecSource.IsUrl(spec) && (spec.Contains('*') || spec.Contains('?')))
        {
            if (source.Kind != SourceKind.SwaggerTopLevel) throw new InvalidDataException("Only SwaggerTopLevel sources take a folder of specs.");
            var files = SpecFolderFiles(spec);
            if (files.Count == 0) throw new InvalidDataException($"No spec files match '{source.Spec}'.");
            var loaded = new List<(string File, JsonObject Document)>();
            foreach (var file in files)
            {
                try
                {
                    loaded.Add((file, LoadSpec(file, source, fold: false)));
                }
                catch (Exception ex) when (ex is IOException or System.Text.Json.JsonException or InvalidDataException or YamlDotNet.Core.YamlException)
                {
                    result.DiscoveryFailures.Add(new DraftFailure("", "", file, ex.Message));
                }
            }
            // A path and its twin may be in different files (FortiManager's /dvmdb/global/workspace/lock and its ADOM's).
            if (source.OptionalPathPrefixes.Count > 0) JsonRpcSpec.Fold([.. loaded.Select(l => l.Document)], source.OptionalPathPrefixes);
            var all = new List<Candidate>();
            foreach (var (file, doc) in loaded)
            {
                var rawService = source.Service ?? Path.GetFileNameWithoutExtension(file).Split('_')[0];
                all.AddRange(FromSwagger(doc, file, source, engine, rawService, Naming.PascalCase(rawService), source.ApiVersion, result, specs));
            }
            return all;
        }
        var path = await SpecSource.ResolveAsync(spec, cacheDir, source.CacheFile, options.Update, options.Log.Info, ct);
        var document = LoadSpec(path, source);

        if (source.Kind == SourceKind.SwaggerTopLevel)
            return FromSwagger(document, path, source, engine, source.Service ?? product.Name, Naming.PascalCase(source.Service ?? product.Name), source.ApiVersion, result, specs);

        specs.Add(new SpecFile(source, document, path, product.Name, product.Name, source.ApiVersion ?? "v1.0"));
        var found = new List<Candidate>();
        foreach (var p in OpenApiTopLevel.Discover(document).Where(p => p.HasItemPath && (!source.RequirePost || p.HasPost) && PathFilter.Keep(source, $"{p.Path}/{{{p.ItemIdParam}}}", p.Path)))
        {
            try
            {
                found.Add(Make(source, document, path, engine, product.Name, product.Name, null, p.Path + "/{" + p.ItemIdParam + "}", p.Path, p.ItemIdParam, source.ApiVersion ?? "v1.0"));
            }
            catch (ArgumentException ex)
            {
                result.DiscoveryFailures.Add(new DraftFailure("", "", p.Path, ex.Message));
            }
        }
        return found;
    }

    /// <summary>
    /// The files a folder spec (<c>api-docs/specs/*</c>, or <c>api-docs/specs/**/*.json</c> for subfolders too) names, in
    /// a fixed order; none when the folder doesn't exist.
    /// </summary>
    internal static List<string> SpecFolderFiles(string spec)
    {
        var folder = Path.GetDirectoryName(spec)!;
        var depth = SearchOption.TopDirectoryOnly;
        if (Path.GetFileName(folder) == "**") (folder, depth) = (Path.GetDirectoryName(folder)!, SearchOption.AllDirectories);
        return Directory.Exists(folder)
            ? Directory.GetFiles(folder, Path.GetFileName(spec), depth).OrderBy(f => Path.GetRelativePath(folder, f).Replace(Path.DirectorySeparatorChar, '/'), StringComparer.Ordinal).ToList()
            : [];
    }

    /// <summary>A spec as the drafter reads it: a JSON-RPC one (FortiManager's) as the REST API it amounts to.</summary>
    private static JsonObject LoadSpec(string path, SourceDefinition source, bool fold = true)
    {
        var document = SpecLoader.Load(path);
        if (source.BasePath is { } basePath) document["basePath"] = basePath;
        if (JsonRpcSpec.IsJsonRpc(document)) return JsonRpcSpec.ToRest(document, fold ? source.OptionalPathPrefixes : null);
        MarkFileAnswers(document, source.FileAnswers);
        if (source.FoldSingletons) SingletonFold.Fold(document, name => Singular(name, source));
        return document;
    }

    /// <summary>The GETs <see cref="SourceDefinition.FileAnswers"/> names answer with bytes, as the spec should have said.</summary>
    private static void MarkFileAnswers(JsonObject document, IReadOnlyList<string> globs)
    {
        if (globs.Count == 0 || document.Obj("paths") is not { } paths) return;
        foreach (var (path, ops) in paths)
        {
            if (ops.Prop("get") is not JsonObject get || !globs.Any(g => PathFilter.Matches(g, path))) continue;
            get["produces"] = new JsonArray("application/octet-stream");
            if (get.Obj("responses") is not { } responses) continue;
            foreach (var (code, response) in responses.ToList())
                if (code.StartsWith('2') && response is JsonObject r && r.ContainsKey("content"))
                    r["content"] = new JsonObject { ["application/octet-stream"] = new JsonObject { ["schema"] = new JsonObject { ["type"] = "string", ["format"] = "binary" } } };
        }
    }

    private static List<Candidate> FromSwagger(JsonObject document, string label, SourceDefinition source, string engine, string rawService, string service, string? apiVersion,
        DraftResult result, List<SpecFile> specs)
    {
        lock (specs) specs.Add(new SpecFile(source, document, label, rawService, service, apiVersion));
        var found = new List<Candidate>();
        foreach (var discovered in SwaggerTopLevel.Discover(document, source.ScopeTokens, source.ItemPathPatterns, source.NestedResources))
        {
            var c = discovered;
            if (!PathFilter.Keep(source, c.ItemPath, c.ListPath))
            {
                // Only the item left out: the list is still one, without it.
                if (c.ItemPath is null || !PathFilter.Keep(source, null, c.ListPath)) continue;
                c = new SwaggerCandidate(null, c.ListPath, null, false, false, false, c.HasListPost);
            }
            try
            {
                var tag = new[] { source.Module, source.Noun, source.CollisionNoun, source.Area }.Any(t => t?.Contains("{Tag}", StringComparison.Ordinal) == true) ? Tag(document, c) : null;
                found.Add(Make(source, document, label, engine, rawService, service, tag, c.ItemPath, c.ListPath, c.IdParam, apiVersion));
            }
            catch (ArgumentException ex)
            {
                // One bad path costs only that resource, not the rest of the file.
                lock (result) result.DiscoveryFailures.Add(new DraftFailure("", "", c.ItemPath ?? c.ListPath, $"{label}: {ex.Message}"));
            }
        }
        return found;
    }

    private static Candidate Make(SourceDefinition source, JsonObject document, string label, string engine, string rawService, string service, string? tag,
        string? itemPath, string listPath, string? idParam, string? apiVersion)
    {
        var nested = source.NestedResources;
        // A path that is only an id (Azure's /{resourceId}): named by its operationIds' group, ...ById.
        var byId = IdOnlyGroup(document, listPath);
        var named = byId is not null ? "/" + byId
            : source.Convention == CrudConvention.Arm ? ArmNamedPath(listPath)
            : NamedPath(listPath, [.. source.LocationPrefixes, .. source.OptionalPathPrefixes.SelectMany(p => new[] { p.Prefix, p.Without })]);
        var byIdSuffix = byId is null ? "" : "ById";
        // Nested paths are named by their literal segments: /incidents/id/{id}/actions is Incident + Action.
        var names = nested ? PathShape.NameSegments(named) : null;
        var resource = names is { Count: > 0 } ? names[^1] : named.TrimEnd('/').Split('/')[^1];
        // A spec may name the singular itself (an OData entity set's entity type: countriesRegions is countryRegion).
        var singular = Naming.PascalCase(document.Obj("paths").Obj(listPath).Obj("get").Str(ODataSpec.SingularExtension) is { Length: > 0 } named0 && (names is null || names.Count > 0)
            ? named0 : Singular(resource, source));
        // Below an item of its own kind: /children/{term-id}/children.
        var segments = named.TrimEnd('/').Split('/', StringSplitOptions.RemoveEmptyEntries);
        var recursive = segments.Length >= 3 && PathShape.IsPlaceholder(segments[^2]) && !PathShape.IsPlaceholder(segments[^1])
            && string.Equals(Singular(segments[^3], source), Singular(segments[^1], source), StringComparison.OrdinalIgnoreCase);
        string Expand(string template) => ExpandOnce(template) + byIdSuffix;
        string ExpandOnce(string template) => template
            .Replace("{Engine}", engine).Replace("{Service}", service).Replace("{Tag}", tag ?? "Misc")
            .Replace("{Parent}", names is null ? ParentToken(named, singular, source) : Parents([.. PathShape.ParentNames(named), resource], singular, source, recursive))
            .Replace("{Path}", names is null ? "" : Parents(names, singular, source, recursive))
            .Replace("{Singular}", singular).Replace("{Resource}", Naming.PascalCase(resource));

        var isFixed = source.Nouns.TryGetValue(listPath, out var fixedNoun) || (itemPath is not null && source.Nouns.TryGetValue(itemPath, out fixedNoun));
        var noun = isFixed ? fixedNoun!
            : source.NounFromOperationId ? OperationIdNoun(document, engine, itemPath, listPath, source) ?? Expand(source.Noun) : Expand(source.Noun);
        var pathNoun = nested && !isFixed && source.Noun.Contains("{Parent}", StringComparison.Ordinal) ? Expand(source.Noun.Replace("{Parent}", "{Path}")) : null;
        return new Candidate
        {
            Service = rawService,
            Module = ExpandOnce(source.Module),
            Document = document,
            SpecLabel = label,
            Source = source,
            ItemPath = itemPath,
            ListPath = listPath,
            IdParam = idParam,
            ApiVersion = apiVersion,
            DefaultNoun = noun,
            PathNoun = pathNoun,
            CollisionNoun = source.CollisionNoun is null ? null : Expand(source.CollisionNoun),
            Area = ExpandOnce(source.Area),
        };
    }

    /// <summary>
    /// The group of the operationIds (<c>Group_Action</c>) of a path that is only an id - <c>/{resourceId}</c>, its
    /// operations Resources_GetById, Resources_DeleteById - or null.
    /// </summary>
    internal static string? IdOnlyGroup(JsonObject document, string path)
    {
        if (!Regex.IsMatch(path, @"^/\{[^}/]+\}$")) return null;
        foreach (var (_, op) in document.Obj("paths").Obj(path) ?? [])
            if (op is JsonObject o && o.Str("operationId") is { } id && Regex.Match(id, "^([A-Za-z]+)_") is { Success: true } m)
                return m.Groups[1].Value;
        return null;
    }

    /// <summary>
    /// The part of a path that names its resource: after the first of <paramref name="prefixes"/> it starts with (a
    /// <see cref="SourceDefinition.LocationPrefixes"/> or <see cref="SourceDefinition.OptionalPathPrefixes"/> one), which
    /// says where the resource lives rather than what it is - FortiManager's <c>/pm/config/adom/{adom}/obj/firewall/address</c>
    /// is named by <c>/firewall/address</c>. A <c>*</c> in a prefix is any one segment, and stays: FortiAnalyzer's
    /// <c>/*/adom/{adom}</c> names <c>/logview/adom/{adom}/logsearch</c> by <c>/logview/logsearch</c>.
    /// </summary>
    internal static string NamedPath(string path, IEnumerable<string> prefixes)
    {
        var segments = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        var shape = PathShape.Of(path).Split('/', StringSplitOptions.RemoveEmptyEntries);
        foreach (var prefix in prefixes)
        {
            var start = PathShape.Of(prefix).Split('/', StringSplitOptions.RemoveEmptyEntries);
            // The prefix's collection is a location too (an action on /report/adom/{adom} is named from /report/adom).
            if (start.Contains("*") && start.Length == shape.Length + 1 && start[^1] == "{}") start = start[..^1];
            // Something must be left to name it by: more of the path, or the prefix's own * segments.
            if (start.Length > shape.Length || start.Length == shape.Length && !start.Contains("*")
                || start.Where((s, i) => s != "*" && s != shape[i]).Any()) continue;
            return "/" + string.Join('/', segments.Where((_, i) => i >= start.Length || start[i] == "*"));
        }
        return path;
    }

    /// <summary>
    /// The part of an Azure Resource Manager path that names its resource: after the last provider namespace
    /// (<c>/subscriptions/{s}/resourceGroups/{g}/providers/Microsoft.Compute/virtualMachines/{vm}/extensions</c> is
    /// <c>/virtualMachines/{vm}/extensions</c>), else after the subscription and resource group, which say where it is.
    /// An extension resource keeps the resource it extends: <c>.../Microsoft.Sql/servers/{s}/providers/Microsoft.DataMigration/databaseMigrations</c>
    /// is <c>/servers/{s}/databaseMigrations</c>, apart from the same of a managed instance - but not a scope
    /// (subscription, resource group, management group) nor any resource (<c>/{resourceType}/{resourceName}</c>).
    /// </summary>
    internal static string ArmNamedPath(string path)
    {
        var provider = Regex.Matches(path, @"/providers/[^/{}]+(?=/)", RegexOptions.IgnoreCase).LastOrDefault();
        if (provider is not null)
        {
            var named = path[(provider.Index + provider.Length)..];
            var extended = path[..provider.Index].Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (extended.Length >= 2 && PathShape.IsPlaceholder(extended[^1]) && !PathShape.IsPlaceholder(extended[^2])
                && !Regex.IsMatch(extended[^2], "^(providers|subscriptions|resourceGroups|managementGroups)$", RegexOptions.IgnoreCase))
                named = $"/{extended[^2]}/{extended[^1]}{named}";
            return named;
        }
        var scope = Regex.Match(path, @"^/subscriptions/\{[^}]+\}(/resourcegroups/\{[^}]+\})?(?=/)", RegexOptions.IgnoreCase);
        return scope.Success ? path[scope.Length..] : path;
    }

    /// <summary>
    /// <c>{Parent}</c>: the collection's parent segment, singular and PascalCase (<c>/incidents/call_types</c> gives
    /// <c>Incident</c>), or nothing for a top-level collection or when the noun already starts with it
    /// (<c>/changes/changeStatuses</c>).
    /// </summary>
    /// <summary>
    /// Every name segment before the last, singular and PascalCase - <c>{Path}</c> (all of them) and nested
    /// <c>{Parent}</c> (the one before) - leaving out a segment the noun already starts with.
    /// </summary>
    private static string Singular(string name, SourceDefinition source) =>
        source.Singular == SingularRule.None || source.NotPlural.Contains(name, StringComparer.OrdinalIgnoreCase) ? name
            : Naming.Singular(name, source.Singular == SingularRule.English);

    private static string Parents(IReadOnlyList<string> names, string singular, SourceDefinition source, bool recursive = false)
    {
        var parents = names.Take(names.Count - 1).Select(n => Naming.PascalCase(Singular(n, source))).ToList();
        // A whole word only: ChangeStatus under changes drops Change, Operatorgroup under operators keeps Operator. The
        // same name (/builds/builds) is dropped too, but not under an item of its own kind: Graph's term
        // children/{term-id}/children are not the children above them.
        if (parents.Count > 0 && singular.StartsWith(parents[^1], StringComparison.OrdinalIgnoreCase)
            && (singular.Length == parents[^1].Length ? !recursive : char.IsUpper(singular[parents[^1].Length])))
            parents.RemoveAt(parents.Count - 1);
        return string.Concat(parents);
    }

    private static string ParentToken(string listPath, string singular, SourceDefinition source)
    {
        // Placeholders, version segments (/reporting/1.0.0/roles) and punctuation (/dataset/-/groups) aren't names.
        var segments = listPath.Split('/', StringSplitOptions.RemoveEmptyEntries)
            .Where(s => !s.StartsWith('{') && !System.Text.RegularExpressions.Regex.IsMatch(s, @"^v?\d+([._-]\d+)*$") && s.Any(char.IsLetterOrDigit)).ToList();
        if (segments.Count < 2) return "";
        var parent = Naming.PascalCase(Singular(segments[^2], source));
        return singular.StartsWith(parent, StringComparison.OrdinalIgnoreCase) ? "" : parent;
    }

    /// <summary>The first tag of the item (or list) path's first operation that has one, PascalCase.</summary>
    private static string Tag(JsonObject document, SwaggerCandidate c)
    {
        var ops = document.Obj("paths").Prop(c.ItemPath ?? c.ListPath);
        foreach (var verb in new[] { "get", "patch", "put", "post", "delete" })
        {
            if (ops.Prop(verb).Arr("tags") is { Count: > 0 } tags && tags[0].AsString() is { } t) return Naming.PascalCase(t);
        }
        return "Misc";
    }

    /// <summary>
    /// A noun from the spec's own operationIds, unique by construction: the item path's get/put/delete operationId
    /// without its verb, or the list path's get/post operationId singularized.
    /// </summary>
    private static string? OperationIdNoun(JsonObject document, string engine, string? itemPath, string listPath, SourceDefinition source)
    {
        var paths = document.Obj("paths");
        static string Strip(string id, string verbs) => System.Text.RegularExpressions.Regex.Replace(id, $"^({verbs})", "", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        if (itemPath is not null)
        {
            foreach (var verb in new[] { "get", "put", "delete" })
            {
                if (paths.Prop(itemPath).Prop(verb).Str("operationId") is { Length: > 0 } id) return engine + Strip(id, "get|update|delete|create");
            }
        }
        foreach (var verb in new[] { "get", "post" })
        {
            if (paths.Prop(listPath).Prop(verb).Str("operationId") is { Length: > 0 } id) return engine + Singular(Strip(id, "get|create"), source);
        }
        return null;
    }
}
