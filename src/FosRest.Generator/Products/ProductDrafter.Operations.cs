using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using FosRest.Generator.Drafting;
using FosRest.Generator.Model;
using FosRest.Generator.Specs;

namespace FosRest.Generator.Products;

/// <summary>A spec file a source with <see cref="SourceDefinition.OperationCmdlets"/> read, kept for drafting its operations.</summary>
internal sealed record SpecFile(SourceDefinition Source, JsonObject Document, string Label, string RawService, string Service, string? ApiVersion);

public static partial class ProductDrafter
{
    private static readonly string[] WriteMethods = ["post", "put", "patch", "delete"];

    /// <summary>
    /// The last segment as an action, by its first word: <c>archive</c>, <c>giveFeedback</c> → Invoke-{Noun}{Action};
    /// one that is a PowerShell verb (or near one) → that verb, the rest of the segment joining the noun.
    /// </summary>
    private static readonly Dictionary<string, string> ActionVerbs = new(StringComparer.OrdinalIgnoreCase)
    {
        ["archive"] = "Invoke", ["unarchive"] = "Invoke", ["cancel"] = "Invoke", ["escalate"] = "Invoke", ["deescalate"] = "Invoke",
        ["reschedule"] = "Invoke", ["link"] = "Invoke", ["unlink"] = "Invoke", ["give"] = "Invoke", ["trigger"] = "Invoke",
        ["reopen"] = "Invoke", ["assign"] = "Invoke", ["unassign"] = "Invoke", ["execute"] = "Invoke", ["run"] = "Invoke",
        ["approve"] = "Approve", ["reject"] = "Deny", ["decline"] = "Deny", ["deny"] = "Deny",
        ["copy"] = "Copy", ["move"] = "Move", ["add"] = "Add", ["remove"] = "Remove", ["delete"] = "Remove",
        ["send"] = "Send", ["upload"] = "New", ["filter"] = "Search", ["search"] = "Search",
        ["merge"] = "Merge", ["split"] = "Split", ["lock"] = "Lock", ["unlock"] = "Unlock", ["restore"] = "Restore", ["reset"] = "Reset",
        ["close"] = "Close", ["complete"] = "Complete", ["start"] = "Start", ["stop"] = "Stop", ["submit"] = "Submit",
        ["import"] = "Import", ["export"] = "Export", ["convert"] = "Convert", ["publish"] = "Publish", ["unpublish"] = "Unpublish",
        ["enable"] = "Enable", ["disable"] = "Disable", ["resolve"] = "Resolve", ["rename"] = "Rename", ["sync"] = "Sync",
        ["confirm"] = "Confirm", ["register"] = "Register", ["unregister"] = "Unregister", ["suspend"] = "Suspend", ["resume"] = "Resume",
        ["restart"] = "Restart", ["block"] = "Block", ["unblock"] = "Unblock", ["grant"] = "Grant", ["revoke"] = "Revoke",
        ["create"] = "New", ["validate"] = "Test", ["verify"] = "Test", ["test"] = "Test", ["purge"] = "Clear",
        ["preview"] = "Invoke", ["rotate"] = "Invoke", ["evaluate"] = "Invoke", ["scan"] = "Invoke", ["upsert"] = "Invoke",
        ["unrevoke"] = "Invoke", ["invalidate"] = "Invoke", ["resubmit"] = "Invoke", ["ack"] = "Invoke", ["extend"] = "Invoke",
        ["rollback"] = "Invoke", ["dismiss"] = "Invoke", ["undismiss"] = "Invoke", ["retry"] = "Invoke", ["kick"] = "Invoke",
        ["mute"] = "Invoke", ["unmute"] = "Invoke", ["play"] = "Start", ["activate"] = "Enable", ["deactivate"] = "Disable",
        ["arm"] = "Invoke", ["disarm"] = "Invoke",
        // FortiOS's monitor actions: /system/os/reboot, /system/firmware/upgrade, /firewall/session/clear_all, ...
        ["reboot"] = "Restart", ["shutdown"] = "Stop", ["kill"] = "Stop", ["abort"] = "Stop", ["bounce"] = "Restart",
        ["upgrade"] = "Update", ["update"] = "Update", ["refresh"] = "Update", ["set"] = "Set", ["change"] = "Set",
        ["download"] = "Save", ["save"] = "Save", ["backup"] = "Backup", ["dump"] = "Export", ["format"] = "Format",
        ["clear"] = "Clear", ["flush"] = "Clear", ["login"] = "Connect", ["connect"] = "Connect",
        ["logout"] = "Disconnect", ["disconnect"] = "Disconnect", ["deauth"] = "Disconnect", ["disassociate"] = "Disconnect",
        ["generate"] = "New", ["deregister"] = "Unregister", ["eject"] = "Dismount", ["migrate"] = "Move", ["transfer"] = "Move",
        ["email"] = "Send", ["sms"] = "Send", ["select"] = "Search", ["push"] = "Invoke", ["provision"] = "Invoke",
        ["commit"] = "Invoke", ["diagnose"] = "Invoke", ["unverify"] = "Invoke",
        // FortiCloud's asset management: everything a POST - /products/list, /products/decommission.
        ["list"] = "Search", ["decommission"] = "Invoke",
        // FortiManager's JSON-RPC methods beyond get, add, set, update and delete (see JsonRpcSpec).
        ["clone"] = "Copy", ["unset"] = "Reset",
    };

    /// <summary>What an operation says it does - its operationId's first word, else its summary's - as a verb.</summary>
    private static readonly Dictionary<string, string> IntentVerbs = new(StringComparer.OrdinalIgnoreCase)
    {
        ["create"] = "New", ["add"] = "New", ["new"] = "New", ["register"] = "New", ["upload"] = "New", ["insert"] = "New", ["link"] = "New", ["order"] = "New",
        ["update"] = "Set", ["edit"] = "Set", ["modify"] = "Set", ["change"] = "Set", ["set"] = "Set", ["replace"] = "Set", ["assign"] = "Set",
        ["delete"] = "Remove", ["remove"] = "Remove", ["unlink"] = "Remove",
        ["get"] = "Search", ["search"] = "Search", ["find"] = "Search", ["filter"] = "Search", ["retrieve"] = "Search", ["return"] = "Search", ["query"] = "Search", ["list"] = "Search",
        ["send"] = "Send", ["trigger"] = "Invoke", ["invoke"] = "Invoke", ["run"] = "Invoke", ["execute"] = "Invoke",
    };

    /// <summary>
    /// For <see cref="SourceDefinition.NounFromOperationId"/>: an operationId's first word as a verb - <c>rebootDevice</c>
    /// is Restart-{Engine}Device. A word not here makes Invoke-{Engine}{Rest}{Word}: <c>claimIntoOrganization</c> is
    /// Invoke-{Engine}IntoOrganizationClaim.
    /// </summary>
    private static readonly Dictionary<string, string> OperationIdVerbs = new(StringComparer.OrdinalIgnoreCase)
    {
        ["create"] = "New", ["generate"] = "New", ["update"] = "Set", ["modify"] = "Set", ["set"] = "Set", ["refresh"] = "Update",
        ["delete"] = "Remove", ["remove"] = "Remove", ["add"] = "Add", ["move"] = "Move", ["clone"] = "Copy", ["copy"] = "Copy",
        ["combine"] = "Join", ["split"] = "Split", ["reboot"] = "Restart", ["restart"] = "Restart", ["shutdown"] = "Stop", ["stop"] = "Stop",
        ["start"] = "Start", ["connect"] = "Connect", ["disconnect"] = "Disconnect", ["install"] = "Install", ["uninstall"] = "Uninstall",
        ["lock"] = "Lock", ["unlock"] = "Unlock", ["enable"] = "Enable", ["disable"] = "Disable", ["publish"] = "Publish",
        ["restore"] = "Restore", ["revoke"] = "Revoke", ["grant"] = "Grant", ["validate"] = "Test", ["wipe"] = "Clear",
        ["approve"] = "Approve", ["reject"] = "Deny", ["deny"] = "Deny", ["send"] = "Send", ["reset"] = "Reset", ["import"] = "Import",
        ["export"] = "Export", ["register"] = "Register", ["unregister"] = "Unregister", ["resume"] = "Resume", ["suspend"] = "Suspend",
    };

    /// <summary>The verb and noun an operationId names (see <see cref="OperationIdVerbs"/>), or null without one.</summary>
    private static (string Verb, string Noun)? OperationIdName(JsonNode op, string engine)
    {
        if (op.Str("operationId") is not { Length: > 0 } id) return null;
        var word = FirstWord(id);
        var rest = id[word.Length..];
        if (word.Length == 0 || rest.Length == 0 || !char.IsAsciiLetterUpper(rest[0])) return null;
        // bulkUpdateOrganizationDevicesDetails: the verb after it, the batch word joining the noun (Set-...DevicesDetailsBulk).
        var batch = "";
        if (word is "bulk" or "batch" && FirstWord(rest) is { Length: > 0 } next && next.Length < rest.Length && OperationIdVerbs.ContainsKey(next))
            (batch, word, rest) = (Naming.PascalCase(word), next, rest[next.Length..]);
        // claimIntoOrganization, releaseFromOrganizationInventory: the noun without the preposition.
        rest = Regex.Replace(rest, "^(Into|From|To|On|For)(?=[A-Z])", "");
        return OperationIdVerbs.TryGetValue(word, out var verb) ? (verb, engine + rest + batch) : ("Invoke", engine + rest + Naming.PascalCase(word) + batch);
    }

    private static readonly string[] KeyWords = ["id", "number", "identifier"];

    /// <summary>
    /// A path with its placeholders unnamed and <c>id/{id}</c>-style keys folded into them: <c>/incidents/id/{id}</c>
    /// and <c>/incidents/number/{number}</c> are both <c>/incidents/{}</c> - the same thing by another key.
    /// </summary>
    internal static string KeyShape(string path)
    {
        var segments = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        var shape = new List<string>();
        for (var i = 0; i < segments.Length; i++)
        {
            if (PathShape.IsPlaceholder(segments[i])) shape.Add("{}");
            else if (i + 1 < segments.Length && PathShape.IsPlaceholder(segments[i + 1]) && KeyWords.Contains(segments[i], StringComparer.OrdinalIgnoreCase)) continue;
            else shape.Add(segments[i]);
        }
        return "/" + string.Join("/", shape);
    }

    /// <summary>
    /// Operation cmdlets for every write of the sources that want them that no drafted resource's New/Set/Remove sends.
    /// Named Verb-{Noun}: the noun of the resource the path belongs to (or one drafted from its path as resources are),
    /// the verb from the action segment (<c>.../archive</c>), else from what the operation says it does, else from its
    /// method. A cmdlet name already taken by the same names by another key (<c>/incidents/number/{number}/...</c>
    /// beside <c>/incidents/id/{id}/...</c>) is the same operation and left out; one taken by something else tries
    /// Update for Set, then the source's collision noun and path noun.
    /// </summary>
    private static List<(ResourceConfig Config, SourceDefinition Source, string Path)> DraftOperations(ProductDefinition product, IReadOnlyList<SpecFile> specs, IReadOnlyDictionary<Candidate, ResourceConfig> drafted,
        DraftOptions options, DraftResult result, List<ModelSource> modelSources, CoverageNotes notes)
    {
        var log = options.Log;
        var configs = new List<(ResourceConfig Config, SourceDefinition Source, string Path)>();
        // Cmdlet name (module-qualified) → the name segments of the path behind it.
        var taken = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        static string Key(string module, string verb, string noun) => $"{module}|{verb}-{noun}";
        static string Names(string path) => string.Join("/", PathShape.NameSegments(path)).ToLowerInvariant();
        foreach (var (c, config) in drafted)
        {
            foreach (var verb in config.Verbs) taken[Key(c.Module, verb, config.Noun)] = Names(c.ItemPath ?? c.ListPath);
            taken[Key(c.Module, "Invoke", config.Engine + "Request")] = "";
        }

        // The same across spec files (Azure's virtual machines in two of Compute's): a write another file's resource
        // sends is that one's, and a path below another file's resource is that resource's - of the same source and
        // service, not another API version's (Graph's beta beside v1.0).
        string Scope(SourceDefinition s, string service) => $"{product.Sources.IndexOf(s)}|{service}|";
        var coveredAnywhere = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var ownersAnywhere = new Dictionary<string, List<Candidate>>(StringComparer.OrdinalIgnoreCase);
        void Own(string path, Candidate c) { if (ownersAnywhere.TryGetValue(KeyShape(path), out var list)) list.Add(c); else ownersAnywhere[KeyShape(path)] = [c]; }
        foreach (var (c, config) in drafted)
        {
            Own(c.ListPath, c);
            if (c.ItemPath is null) continue;
            Own(c.ItemPath, c);
            string Cmdlet(string verb) => $"{verb}-{product.Prefix}{config.Noun}";
            var scope = Scope(c.Source, c.Service);
            if (config.Verbs.Contains("New"))
                coveredAnywhere.TryAdd(scope + (string.Equals(config.CreateVerb, "Put", StringComparison.OrdinalIgnoreCase) ? "put " + KeyShape(c.ItemPath) : "post " + KeyShape(c.ListPath)), Cmdlet("New"));
            if (config.Verbs.Contains("Set")) coveredAnywhere.TryAdd(scope + (config.UpdateVerb ?? "patch").ToLowerInvariant() + " " + KeyShape(c.ItemPath), Cmdlet("Set"));
            if (config.Verbs.Contains("Remove")) coveredAnywhere.TryAdd(scope + "delete " + KeyShape(c.ItemPath), Cmdlet("Remove"));
        }

        foreach (var spec in specs.OrderBy(s => s.Label, StringComparer.Ordinal))
        {
            var (source, document) = (spec.Source, spec.Document);
            var paths = document.Obj("paths");
            if (paths is null) continue;
            var resources = drafted.Where(kv => ReferenceEquals(kv.Key.Document, document)).ToList();

            // What the drafted resources send already, and whose each path is.
            var covered = new HashSet<string>(StringComparer.Ordinal);
            var owners = new Dictionary<string, Candidate>(StringComparer.Ordinal);
            foreach (var (c, config) in resources)
            {
                owners.TryAdd(KeyShape(c.ListPath), c);
                if (c.ItemPath is null) continue;
                owners.TryAdd(KeyShape(c.ItemPath), c);
                if (config.Verbs.Contains("New")) covered.Add(string.Equals(config.CreateVerb, "Put", StringComparison.OrdinalIgnoreCase) ? "put " + KeyShape(c.ItemPath) : "post " + KeyShape(c.ListPath));
                if (config.Verbs.Contains("Set")) covered.Add((config.UpdateVerb ?? "patch").ToLowerInvariant() + " " + KeyShape(c.ItemPath));
                if (config.Verbs.Contains("Remove")) covered.Add("delete " + KeyShape(c.ItemPath));
            }

            // Every other write, and every read of a file (an image, a PDF) - no resource reads those; the same one by
            // another key once - the fewest placeholders, then the shortest path.
            var writes = new List<(string Path, string Method, int Order)>();
            foreach (var (path, ops) in paths!)
            {
                if (!PathFilter.Keep(source, null, path)) continue;
                foreach (var method in WriteMethods)
                {
                    if (!ops.Has(method) || covered.Contains(method + " " + KeyShape(path))) continue;
                    if (coveredAnywhere.TryGetValue(Scope(source, spec.RawService) + method + " " + KeyShape(path), out var elsewhere))
                        notes.Note(document, method, path, CoverageStatus.OtherSpecFile, elsewhere);
                    else writes.Add((path, method, writes.Count));
                }
                if (ops.Has("get") && !SwaggerTopLevel.ReturnsJson(document, ops.Prop("get")))
                    writes.Add((path, "get", writes.Count));
            }
            var kept = writes.GroupBy(w => w.Method + " " + KeyShape(w.Path))
                .Select(g => g.OrderBy(w => w.Path.Count(ch => ch == '{')).ThenBy(w => w.Path.Length).ThenBy(w => w.Order).First())
                // Names go to the plainest paths first: /assets/{assetId}/archive before /assets/templateId/{templateId}/{assetId}/archive.
                // Azure's resource group scope first, its names plain (see ArmScope).
                .OrderBy(w => source.Convention == CrudConvention.Arm ? ArmScope(w.Path).Rank : 0)
                .ThenBy(w => w.Path.Count(ch => ch == '{')).ThenBy(w => w.Order).ToList();

            foreach (var (path, method, _) in kept)
            {
                var op = paths.Prop(path).Prop(method)!;
                var label = $"{method.ToUpperInvariant()} {path}";
                var segments = path.Split('/', StringSplitOptions.RemoveEmptyEntries).ToList();
                if (segments.Count == 0) continue;

                // An action at the end - /incidents/id/{id}/archive, /reservations/{id}/participants/add - unless it can be read.
                string? verb = method == "get" ? "Get" : null, suffix = "", action = null;
                var last = PathShape.Word(segments[^1]);
                var word = FirstWord(last);
                // An OData action (Graph's .../microsoft.graph.permanentDelete) is one whatever its word: Invoke if no other.
                var actionVerb = ActionVerbs.GetValueOrDefault(word) ?? (last != segments[^1] ? "Invoke" : null);
                if (segments.Count >= 2 && !PathShape.IsPlaceholder(segments[^1]) && !paths.Prop(path).Has("get") && actionVerb is not null)
                {
                    verb = actionVerb;
                    suffix = actionVerb == "Invoke" ? Naming.PascalCase(last) : Naming.PascalCase(last[word.Length..]);
                    action = last;
                    segments.RemoveAt(segments.Count - 1);
                }
                var isItem = PathShape.IsPlaceholder(segments[^1]);
                // The item an action acts on keeps the resource's own parameter name: Invoke-FosTOPdeskIncidentArchive -Id, as Get-FosTOPdeskIncident -Id.
                var subject = isItem ? segments[^1][1..^1] : null;
                // A JSON-RPC exec is a command (/securityconsole/install/package), not a create.
                verb ??= Intent(op) ?? (op.Str(JsonRpcSpec.RpcMethodExtension) == "exec" ? "Invoke" : null)
                    ?? method switch { "delete" => "Remove", "post" => isItem ? "Set" : "New", _ => "Set" };

                // Whose: the resource at this path or above it, else a noun drafted from the path's names as for resources.
                // Up the path a placeholder (and its key segment, the id of id/{id}) at a time, to the collection's name.
                Candidate? owner = null;
                var collection = segments.ToList();
                while (collection.Count > 0)
                {
                    if (owner is null && !owners.TryGetValue(KeyShape("/" + string.Join("/", collection)), out owner))
                        owner = ownersAnywhere.GetValueOrDefault(KeyShape("/" + string.Join("/", collection)))?.FirstOrDefault(o => o.Source == source && o.Service == spec.RawService);
                    if (!PathShape.IsPlaceholder(collection[^1])) break;
                    var placeholder = collection[^1][1..^1];
                    collection.RemoveAt(collection.Count - 1);
                    // A collection named after its entries (FortiManager's local-in-policy/{local-in-policy}) stays.
                    if (collection.Count > 0 && (KeyWords.Contains(collection[^1], StringComparer.OrdinalIgnoreCase)
                        || (collection[^1].Equals(placeholder, StringComparison.OrdinalIgnoreCase) && KeyWords.Any(k => placeholder.EndsWith(k, StringComparison.OrdinalIgnoreCase)))))
                        collection.RemoveAt(collection.Count - 1);
                }
                // The action the only name (Cloudflare's /v1/verify): it names the cmdlet, Invoke-FosCloudflareVerify.
                if (action is not null && suffix.Length == 0 && PathShape.NameSegments("/" + string.Join("/", collection)).Count == 0)
                    (collection, verb, action) = ([.. segments, action], "Invoke", null);
                // A path that is only an id (Azure's PUT /{resourceId}): the operationIds' group names it, ...ById
                // (Resources_CreateOrUpdateById is New-AzureResourceById) - as its resource, if it has one, is named already.
                if (segments.Count == 1 && isItem && action is null && IdOnlyGroup(document, path) is { } group)
                    (collection, suffix) = ([group], owner is null ? "ById" : "");
                if (collection.Count == 0 || PathShape.NameSegments("/" + string.Join("/", collection)).Count == 0)
                {
                    log.Warn($"{label}: nothing in the path to name a cmdlet after - no cmdlet.");
                    notes.Note(document, method, path, CoverageStatus.Missing, null, "nothing in the path to name a cmdlet after");
                    continue;
                }

                Candidate made;
                try
                {
                    var tag = op.Arr("tags") is { Count: > 0 } tags && tags[0].AsString() is { Length: > 0 } t ? Naming.PascalCase(t) : null;
                    made = Make(source, document, spec.Label, product.EngineOf(source).Name, spec.RawService, spec.Service, tag, null, "/" + string.Join("/", collection), null, spec.ApiVersion);
                }
                catch (ArgumentException ex)
                {
                    result.DiscoveryFailures.Add(new DraftFailure("", "", path, $"{spec.Label}: {ex.Message}"));
                    notes.Note(document, method, path, CoverageStatus.Missing, null, ex.Message);
                    continue;
                }
                var module = owner?.Module ?? made.Module;
                var nouns = new[] { owner?.FinalNoun ?? made.DefaultNoun, made.CollisionNoun, made.PathNoun }
                    .OfType<string>().Select(n => n + suffix).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                // Azure's same operation at several scopes (whatIf of a resource group's deployment and of a
                // subscription's): the resource group's plain, as for resources, the others with their scope after the engine.
                if (source.Convention == CrudConvention.Arm && ArmScope(path).Word is { Length: > 0 } scopeWord)
                    nouns.Insert(1, WithArmScope(nouns[0], product.EngineOf(source).Name, scopeWord));
                nouns = nouns.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                // No resource of its own to be named after: the operationId names it, verb and all (checkinNetworkSmDevices).
                if (owner is null && source.NounFromOperationId && OperationIdName(op, product.EngineOf(source).Name) is { } named)
                    (verb, nouns) = (named.Verb, [named.Noun]);
                string[] verbs = verb == "Set" ? ["Set", "Update"] : [verb];
                // A file read beside a resource's JSON one of the same name (Get-FosTOPdeskIncidentImage lists the
                // images): the file's is ...File, and never the same as the resource's.
                if (method == "get")
                    nouns = nouns.SelectMany(n => taken.TryGetValue(Key(module, "Get", n), out var by) && !by.StartsWith("file:", StringComparison.Ordinal) ? new[] { n, n + "File" } : [n])
                        .Distinct(StringComparer.OrdinalIgnoreCase).ToList();

                var names = (method == "get" ? "file:" : "") + Names(path);
                // The names to try, in order. An action the verb alone named, its name taken by another (/user/guest/sms
                // beside /user/guest/email, both Send), names the action too before any other noun - the same resource's:
                // Send-...UserGuestSms; Invoke-...SwitchStackRemove beside the stack's own Remove.
                var tries = new List<(string[] Verbs, string Noun)> { (verbs, nouns[0]) };
                if (action is not null && suffix.Length == 0 && !nouns[0].EndsWith(Naming.PascalCase(action), StringComparison.OrdinalIgnoreCase))
                {
                    var actionName = Naming.PascalCase(action);
                    tries.Add(([string.Equals(actionName, verb, StringComparison.OrdinalIgnoreCase) ? "Invoke" : verb], nouns[0] + actionName));
                }
                tries.AddRange(nouns.Skip(1).Select(n => (verbs, n)));
                // Update as the last resort, noun by noun, when no noun names it apart with Set.
                if (verb == "Set") tries.AddRange(nouns.Select(n => (new[] { "Update" }, n)));
                string? noun = null;
                var same = false;
                foreach (var (vs, n) in tries)
                {
                    // Update beside the same path's Set (a PATCH beside its PUT); beside another path's, only once no other noun is free.
                    var free = vs.Where((v, i) => i == 0 || taken.GetValueOrDefault(Key(module, vs[0], n)) == names).FirstOrDefault(v => !taken.ContainsKey(Key(module, v, n)));
                    if (free is not null) { (noun, verb) = (n, free); break; }
                    if (vs.Any(v => taken.GetValueOrDefault(Key(module, v, n)) == names)) { same = true; break; }
                }
                if (noun is null)
                {
                    if (same) log.Info($"{label}: the same as {verbs[0]}-{product.Prefix}{nouns[0]} by another key or method - no cmdlet of its own.");
                    else log.Warn($"{label}: {verbs[0]}-{product.Prefix}{nouns[0]} and its alternatives are taken - no cmdlet.");
                    notes.Note(document, method, path, same ? CoverageStatus.SameByAnotherKey : CoverageStatus.Missing, $"{verbs[0]}-{product.Prefix}{nouns[0]}",
                        same ? null : $"{verbs[0]}-{product.Prefix}{nouns[0]} and its alternatives are taken");
                    continue;
                }

                try
                {
                    var config = SwaggerTopLevel.DraftOperation(document, new SwaggerTopLevel.OperationRequest
                    {
                        Path = path, Method = method, Module = module, Engine = product.EngineOf(source).Name, Area = owner?.Area ?? made.Area, Noun = noun, Verb = verb,
                        ApiVersion = spec.ApiVersion, ServerVariableParams = source.ServerVariableParams, Server = source.Server, ServerPathOnly = source.ServerUrl == ServerUrlMode.PathOnly,
                        Prefix = product.Prefix, QueryStyle = source.QueryParameters, HiddenQueryParameters = source.HiddenQueryParameters.Concat(source.OffsetParameters).ToList(),
                        Nested = source.NestedResources, SubjectParam = subject,
                    }, log);
                    if (config is null)
                    {
                        notes.Note(document, method, path, CoverageStatus.Missing, null, "drafting the operation gave no cmdlet (see the log)");
                        continue;
                    }
                    notes.Note(document, method, path, CoverageStatus.Covered, $"{verb}-{product.Prefix}{noun}");
                    config.DocsUrl ??= source.DocsUrl?.Replace("{Service}", Uri.EscapeDataString(spec.RawService), StringComparison.Ordinal);
                    taken[Key(module, verb, noun)] = names;
                    configs.Add((config, source, path));
                    if (source.Models && config.Operation?.AnswersFile != true) modelSources.Add(new ModelSource(config, document, spec.Label, spec.Service, [("Operation", op, false)]));
                }
                catch (Exception ex) when (ex is InvalidDataException or ArgumentException or InvalidOperationException)
                {
                    result.DraftFailures.Add(new DraftFailure(module, noun, path, ex.Message));
                    notes.Note(document, method, path, CoverageStatus.Missing, null, "drafting failed: " + ex.Message);
                }
            }
        }
        return configs;
    }

    /// <summary><c>archive</c>, <c>give</c> of <c>giveFeedback</c>, <c>delete</c> of <c>delete-items</c>.</summary>
    private static string FirstWord(string segment) => Regex.Match(segment, "^[A-Za-z][a-z]*").Value;

    /// <summary>The verb the operationId's first word names, else the summary's (<c>Creates</c> → create).</summary>
    private static string? Intent(JsonNode op)
    {
        // Azure's Group_Action: the action's (Resources_CreateOrUpdateById is a create).
        if (op.Str("operationId") is { Length: > 0 } id && IntentVerbs.TryGetValue(FirstWord(Regex.Replace(id, "^[A-Z][A-Za-z]*_(?=[A-Z])", "")), out var verb)) return verb;
        var summary = FirstWord(op.Str("summary")?.Trim() ?? "");
        if (IntentVerbs.TryGetValue(summary, out verb)) return verb;
        return summary.Length > 2 && summary.EndsWith('s') && IntentVerbs.TryGetValue(summary[..^1], out verb) ? verb : null;
    }
}
