using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using FosRest.Generator.Model;
using FosRest.Generator.Specs;

namespace FosRest.Generator.Drafting;

/// <summary>A resource found in a parsed spec: an item path with its collection, or a list-only collection.</summary>
public sealed record SwaggerCandidate(string? ItemPath, string ListPath, string? IdParam, bool HasPut, bool HasPatch, bool HasDelete, bool HasListPost);

/// <summary>How a spec creates and updates resources.</summary>
public enum CrudConvention
{
    /// <summary>Azure Resource Manager: PUT to the item path creates (the caller names it), PATCH updates.</summary>
    Arm,
    /// <summary>POST to the collection creates, PUT (or PATCH) to the item path updates.</summary>
    Rest,
}

/// <summary>
/// Discovery and drafting on a parsed Swagger 2.0 / OpenAPI 3 document - the rules of the PowerShell generator's
/// Get-FosRestSwaggerTopLevelPaths and New-FosRestSwaggerConfigDraft, with their case-insensitive lookups.
/// </summary>
public static partial class SwaggerTopLevel
{
    public static readonly IReadOnlyList<string> ArmScopeTokens = ["subscriptionId", "resourceGroupName"];

    private static readonly string[] ReservedParamNames = ["APIVersion", "Select", "Expand", "Filter", "PageSize", "OrderBy"];

    /// <summary>
    /// Item paths ending in <c>{id}</c> whose collection also has a GET and whose other placeholders are all scope
    /// tokens - true top-level resources, not nested children - then every placeholder-free GET path no item
    /// path claimed, as a list-only resource.
    /// </summary>
    /// <param name="itemPathPatterns">
    /// How an item path relates to its collection, tried in order: <c>{list}/{id}</c> (the default and always first) and,
    /// e.g., <c>{list}/id/{id}</c> for TOPdesk's <c>/incidents/id/{id}</c>.
    /// </param>
    /// <param name="nested">
    /// Also resources under an item - <c>/incidents/id/{id}/actions</c>, its parent's placeholders as parameters - and
    /// every other GET path with placeholders as a list-only resource. Lists and items are then matched by shape, not
    /// placeholder name, and operations answering only with something other than JSON are left out. (The same
    /// children by another key, <c>/incidents/number/{number}/actions</c>, get the same noun; drafting keeps one.)
    /// </param>
    public static IReadOnlyList<SwaggerCandidate> Discover(JsonObject document, IReadOnlyList<string>? scopeTokens = null, IReadOnlyList<string>? itemPathPatterns = null, bool nested = false)
    {
        scopeTokens ??= ArmScopeTokens;
        var paths = document.Obj("paths");
        if (paths is null) return [];
        var extraPatterns = (itemPathPatterns ?? []).Where(p => p != "{list}/{id}").Select(PatternRegex).ToList();

        // Nested: paths with a JSON GET by shape, in any case (Azure's resourceGroups and resourcegroups), the first spelling kept.
        var byShape = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (nested)
            foreach (var (path, ops) in paths)
                if (ops.Has("get") && ReturnsJson(document, ops.Prop("get"))) byShape.TryAdd(PathShape.Of(path), path);
        string? ListWithGet(string path) => nested ? byShape.GetValueOrDefault(PathShape.Of(path)) : paths.Prop(path).Has("get") ? path : null;
        // An item by a key of several parts: the collection is above all of them, FortiManager's
        // /firewall/address/{address}/dynamic_mapping for .../dynamic_mapping/{dynamic_mapping_name}/{dynamic_mapping_vdom}.
        string? CompositeList(string path)
        {
            while (TrailingParamRegex().Match(path) is { Success: true } key)
            {
                path = path[..^key.Value.Length].TrimEnd('/');
                if (path.Length == 0) return null;
                if (ListWithGet(path) is { } list) return list;
            }
            return null;
        }

        var results = new List<SwaggerCandidate>();
        foreach (var (itemPath, ops) in paths)
        {
            var idMatch = TrailingParamRegex().Match(itemPath);
            if (!idMatch.Success || !ops.Has("get")) continue;
            if (nested && !ReturnsJson(document, ops.Prop("get"))) continue;

            var idParam = idMatch.Groups[1].Value;
            var listPath = itemPath[..^idMatch.Value.Length].TrimEnd('/');
            // A key of several placeholders in one segment - Cloudflare's /events/{event_t}.{event_n} - is the segment.
            if (!itemPath[..^idMatch.Value.Length].EndsWith('/') && listPath.LastIndexOf('/') is var cut and >= 0 && listPath[(cut + 1)..].Contains('{')) listPath = listPath[..cut];
            if (listPath.Length == 0) continue;
            if (ListWithGet(listPath) is { } found) listPath = found;
            else if (CompositeList(listPath) is { } composite) listPath = composite;
            else
            {
                // The collection may sit further up: /incidents for /incidents/id/{id}.
                var alternative = extraPatterns.Select(p => p.Match(itemPath)).FirstOrDefault(m => m.Success && ListWithGet(m.Groups["list"].Value) is not null);
                if (alternative is null) continue;
                listPath = ListWithGet(alternative.Groups["list"].Value)!;
            }
            if (listPath.Length == 0) continue;

            var others = ParamRegex().Matches(itemPath).Select(m => m.Groups[1].Value)
                .Where(t => !string.Equals(t, idParam, StringComparison.OrdinalIgnoreCase));
            if (!nested && others.Any(t => !scopeTokens.Contains(t, StringComparer.OrdinalIgnoreCase))) continue;

            results.Add(new SwaggerCandidate(itemPath, listPath, idParam, ops.Has("put"), ops.Has("patch"), ops.Has("delete"), paths.Prop(listPath).Has("post")));
        }

        // A collection with several item paths (/incidents/id/{id}, /incidents/number/{number}) keeps the first.
        var byList = results.GroupBy(r => nested ? PathShape.Of(r.ListPath) : r.ListPath, StringComparer.Ordinal).ToList();
        results = byList.Select(g => g.First()).ToList();
        var claimed = results.Select(r => r.ListPath).ToHashSet(StringComparer.Ordinal);
        if (nested)
        {
            // The other keys' item paths are the same resources, not lists of their own.
            claimed = byList.SelectMany(g => g.Select(r => r.ItemPath!).Append(g.Key)).Select(PathShape.Of).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var (shape, path) in byShape)
            {
                if (claimed.Contains(shape)) continue;
                claimed.Add(shape);
                results.Add(new SwaggerCandidate(null, path, null, false, false, false, paths.Prop(path).Has("post")));
            }
            return results;
        }

        foreach (var (path, ops) in paths)
        {
            if (ParamRegex().IsMatch(path) || !ops.Has("get") || claimed.Contains(path)) continue;
            results.Add(new SwaggerCandidate(null, path, null, false, false, false, ops.Has("post")));
        }
        return results;
    }

    /// <summary>
    /// Whether an operation's success answer can be JSON: false only when it declares content types and none is JSON
    /// (or <c>*/*</c>) - an image or a file download. Undeclared counts as JSON.
    /// </summary>
    internal static bool ReturnsJson(JsonObject document, JsonNode? operation)
    {
        if (operation is null) return false;
        static bool Json(string type) => type.Contains("json", StringComparison.OrdinalIgnoreCase) || type.StartsWith("*/*", StringComparison.Ordinal);
        if (operation.Obj("responses") is { } responses)
        {
            var success = responses.Where(r => r.Key.StartsWith('2')).Select(r => r.Value.Obj("content")).Where(c => c is { Count: > 0 }).ToList();
            if (success.Count > 0) return success.Any(c => c!.Select(kv => kv.Key).Any(Json));
        }
        var produces = operation.Arr("produces") ?? document.Arr("produces");
        if (produces is { Count: > 0 }) return produces.Any(p => p?.GetValue<string>() is { } t && Json(t));
        return true;
    }

    public sealed record DraftRequest
    {
        public string? ItemPath { get; init; }
        public string? ListPath { get; init; }
        public required string Module { get; init; }
        public required string Engine { get; init; }
        public required string Area { get; init; }
        public required string Noun { get; init; }
        public string? IdParam { get; init; }
        public string? IdParamOverride { get; init; }
        public string? ApiVersion { get; init; }
        public CrudConvention Convention { get; init; } = CrudConvention.Arm;
        /// <summary>Server URL variables left as path placeholders rather than filled with their defaults.</summary>
        public IReadOnlyList<string> ServerVariableParams { get; init; } = [];
        /// <summary>Which of the spec's servers to take.</summary>
        public int Server { get; init; }
        /// <summary>Keep only the path of the spec's server URL (<c>/tas/api</c>) - the host comes from the engine or the session.</summary>
        public bool ServerPathOnly { get; init; }
        public string Prefix { get; init; } = "Fos";
        /// <summary><see cref="QueryStyles.Spec"/>: draft the operations' declared query parameters.</summary>
        public string QueryStyle { get; init; } = QueryStyles.OData;
        /// <summary>Declared query parameters to leave out, e.g. the paging offset the engine sets itself.</summary>
        public IReadOnlyList<string> HiddenQueryParameters { get; init; } = [];
        /// <summary>Offset parameters, hidden too; the one the list operation declares becomes the config's <see cref="ResourceConfig.OffsetParameter"/>.</summary>
        public IReadOnlyList<string> OffsetParameters { get; init; } = [];
        /// <summary>A nested resource (see <see cref="Discover"/>): placeholders named after their collections, the list's spelling winning.</summary>
        public bool Nested { get; init; }
    }

    public static ResourceConfig Draft(JsonObject document, DraftRequest r, IDraftLog log)
    {
        var paths = document.Obj("paths");
        var basePath = BasePath(document, r.ServerVariableParams, r.Server);
        if (r.ServerPathOnly) basePath = PathOnly(basePath);
        var spec = r.QueryStyle == QueryStyles.Spec;
        var hidden = r.HiddenQueryParameters.Concat(r.OffsetParameters).ToList();

        if (string.IsNullOrEmpty(r.ItemPath))
        {
            if (string.IsNullOrEmpty(r.ListPath)) throw new ArgumentException("Either an item path or a list path is required.");
            if (paths.Prop(r.ListPath) is null) throw new InvalidDataException($"Path '{r.ListPath}' not found.");
            var listTemplate = basePath + (r.Nested ? Rename(r.ListPath, PathShape.ParameterNames(r.ListPath, TrailingParamRegex().Match(r.ListPath) is { Success: true } t ? t.Groups[1].Value : null)) : r.ListPath);
            return new ResourceConfig
            {
                Module = r.Module, Engine = r.Engine, Area = r.Area, Noun = r.Noun,
                ListPathTemplate = listTemplate, ApiVersion = r.ApiVersion, Verbs = ["Get"], Prefix = r.Prefix,
                OptionalPrefix = OptionalPrefix(paths.Prop(r.ListPath).Prop("get"), listTemplate, basePath),
                QueryStyle = r.QueryStyle,
                ListQueryParameters = spec ? QueryParameters(document, paths.Prop(r.ListPath).Prop("get"), [], hidden, r.Noun, log) : [],
                OffsetParameter = DeclaredParameter(document, paths.Prop(r.ListPath).Prop("get"), r.OffsetParameters),
                FixedParameters = FixedParameters(paths.Prop(r.ListPath).Prop("get")),
            };
        }

        if (string.IsNullOrEmpty(r.IdParam)) throw new ArgumentException("An id parameter is required with an item path.");
        var itemOps = paths.Prop(r.ItemPath) ?? throw new InvalidDataException($"Path '{r.ItemPath}' not found.");
        var listOps = string.IsNullOrEmpty(r.ListPath) ? null : paths.Prop(r.ListPath);

        var verbs = new List<string> { "Get" };
        string createVerb, updateVerb;
        JsonNode?[] bodyCandidates;
        if (r.Convention == CrudConvention.Rest)
        {
            if (listOps.Has("post")) verbs.Add("New");
            else if (!string.IsNullOrEmpty(r.ListPath)) log.Info($"'{r.ListPath}' has no POST - no New cmdlet for '{r.ItemPath}'.");
            else log.Warn($"The Rest convention needs a list path to detect a create operation (POST) - no New cmdlet will be generated for '{r.ItemPath}'.");

            if (itemOps.Has("put")) { verbs.Add("Set"); updateVerb = "Put"; }
            else if (itemOps.Has("patch")) { verbs.Add("Set"); updateVerb = "Patch"; }
            else updateVerb = "Put";
            createVerb = "Post";
            bodyCandidates = [itemOps.Prop("put"), listOps.Prop("post"), itemOps.Prop("patch")];
        }
        else
        {
            if (itemOps.Has("put")) verbs.Add("New");
            if (itemOps.Has("patch")) verbs.Add("Set");
            createVerb = "Put";
            updateVerb = "Patch";
            bodyCandidates = [itemOps.Prop("put"), itemOps.Prop("patch"), listOps.Prop("post")];
        }
        if (itemOps.Has("delete")) verbs.Add("Remove");

        var properties = new List<PropertyConfig>();
        var body = BodySchema(document, bodyCandidates);
        if (body is not null)
        {
            properties = Properties(document, body.Value.Schema, body.Value.RefName, log);
            if (body.Value.Schema.Has("allOf"))
                log.Info($"'{body.Value.RefName}' also inherits via allOf from a base schema - base fields aren't included; add them by hand if they need to be settable.");
        }
        else if (bodyCandidates.Any(c => c is not null))
        {
            log.Warn($"No resolvable body schema found for '{r.ItemPath}' (checked PUT/POST/PATCH per the {r.Convention} convention) - New/Set property list left empty; fill in manually.");
        }

        var idParamName = r.IdParamOverride ?? Naming.PascalCase(r.IdParam);
        var resourcePath = basePath + ReplaceToken(r.ItemPath, r.IdParam, idParamName);
        var listPath = !string.IsNullOrEmpty(r.ListPath)
            ? basePath + r.ListPath
            : Regex.Replace(resourcePath, $@"/\{{{Regex.Escape(idParamName)}\}}$", "", RegexOptions.IgnoreCase);
        if (r.Nested && !string.IsNullOrEmpty(r.ListPath))
        {
            // The list's placeholders, then the item's own: /incidents/id/{id}/actions + /{actionid}, whatever the item path called the parent.
            var listSegments = r.ListPath.Split('/', StringSplitOptions.RemoveEmptyEntries).Length;
            var itemPath = r.ListPath.TrimEnd('/') + "/" + string.Join("/", r.ItemPath.Split('/', StringSplitOptions.RemoveEmptyEntries).Skip(listSegments));
            var names = PathShape.ParameterNames(itemPath, r.IdParam);
            idParamName = r.IdParamOverride ?? names[r.IdParam];
            names[r.IdParam] = idParamName;
            resourcePath = basePath + Rename(itemPath, names);
            listPath = basePath + Rename(r.ListPath, names);
        }

        foreach (var token in Naming.PathParams(resourcePath))
        {
            if (token == idParamName) continue;
            var pascal = Naming.PascalCase(token);
            if (pascal != token)
            {
                resourcePath = ReplaceToken(resourcePath, token, pascal);
                listPath = ReplaceToken(listPath, token, pascal);
            }
        }

        var allPathParams = Naming.PathParams(resourcePath);
        var allProperties = properties;
        properties = allProperties.Where(p => !allPathParams.Contains(p.Param, StringComparer.OrdinalIgnoreCase)).ToList();

        if (r.Convention == CrudConvention.Rest)
        {
            var listPathParams = Naming.PathParams(listPath);
            var idProperty = allProperties.FirstOrDefault(p =>
                string.Equals(p.Param, idParamName, StringComparison.OrdinalIgnoreCase) && !listPathParams.Contains(p.Param, StringComparer.OrdinalIgnoreCase));
            // A JSON-RPC table names its key (FortiManager's mkey): an entry is created by it, not by whatever shares the
            // placeholder's name (gtp/apn/{apn} is keyed by name; its apn is a value). A list or an object is never the key
            // (FortiManager's certificate/crl/{crl} has a crl, the list of CRLs).
            var key = listOps.Prop("post").Str(JsonRpcSpec.KeyExtension);
            if (idProperty is not null)
            {
                var isKey = key is null ? idProperty.Type is not (PropertyTypes.Array or PropertyTypes.Hashtable or PropertyTypes.Json) : key == idProperty.JsonName;
                properties.Add(new PropertyConfig { JsonName = idProperty.JsonName, Param = idProperty.Param, Type = idProperty.Type, RequiredForNew = isKey, ExcludeFromSet = true });
            }
            foreach (var p in properties.Where(p => key is not null && p.JsonName == key))
                p.RequiredForNew = true;
        }

        return new ResourceConfig
        {
            Module = r.Module, Engine = r.Engine, Area = r.Area, Noun = r.Noun,
            // Only when the list and the item (if any) both fold: either may exist under the prefix alone.
            OptionalPrefix = OptionalPrefix(listOps.Prop("get") ?? listOps.Prop("post"), listPath, basePath) is { } optional
                && (itemOps.Prop("get") is not { } itemGet || OptionalPrefix(itemGet, resourcePath, basePath)?.Prefix == optional.Prefix) ? optional : null,
            ResourcePathTemplate = resourcePath, ListPathTemplate = listPath, IdParam = idParamName, ApiVersion = r.ApiVersion,
            Verbs = verbs, CreateVerb = createVerb, UpdateVerb = updateVerb, Properties = properties, Prefix = r.Prefix,
            QueryStyle = r.QueryStyle,
            ListQueryParameters = spec ? QueryParameters(document, listOps.Prop("get"), Naming.PathParams(listPath), hidden, r.Noun, log) : [],
            OffsetParameter = DeclaredParameter(document, listOps.Prop("get"), r.OffsetParameters),
            GetQueryParameters = spec ? QueryParameters(document, itemOps.Prop("get"), allPathParams, hidden, r.Noun, log) : [],
            FixedParameters = FixedParameters(listOps.Prop("get"), listOps.Prop("post"), itemOps.Prop("get"), itemOps.Prop("put"), itemOps.Prop("patch"), itemOps.Prop("delete")),
        };
    }

    /// <summary>The <see cref="JsonRpcSpec.FixedExtension"/> fields of the operations, together; null if none has any.</summary>
    internal static JsonObject? FixedParameters(params JsonNode?[] operations)
    {
        JsonObject? all = null;
        foreach (var (name, value) in operations.SelectMany(o => o.Obj(JsonRpcSpec.FixedExtension) ?? []))
        {
            all ??= [];
            all[name] = value?.DeepClone();
        }
        return all;
    }

    /// <summary>
    /// An operation's <see cref="JsonRpcSpec.OptionalPrefixExtension"/> as the drafted path spells it: the prefix's segments
    /// of <paramref name="template"/>, placeholders renamed as there, and its one placeholder.
    /// </summary>
    internal static OptionalPrefixConfig? OptionalPrefix(JsonNode? operation, string template, string basePath)
    {
        if (operation.Obj(JsonRpcSpec.OptionalPrefixExtension) is not { } marked || marked.Str("prefix") is not { } prefix || marked.Str("without") is not { } without)
            return null;
        var raw = prefix.Split('/', StringSplitOptions.RemoveEmptyEntries);
        var segments = template[basePath.Length..].Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length < raw.Length || !segments[raw.Length - 1].StartsWith('{')) return null;
        var drafted = basePath + "/" + string.Join('/', segments.Take(raw.Length));
        // The prefix's last placeholder is the optional one; any before it (Graph's {site-id} of /sites/{site-id}/termStores/{store-id})
        // are in the path without it too, named as the drafted path names them.
        var renamed = raw.Zip(segments).Where(s => s.First.StartsWith('{')).ToDictionary(s => s.First, s => s.Second, StringComparer.Ordinal);
        var withoutDrafted = string.Join('/', without.Split('/').Select(s => renamed.GetValueOrDefault(s, s)));
        return new OptionalPrefixConfig { Param = Naming.PathParams(drafted)[^1], Prefix = drafted, Without = basePath + withoutDrafted };
    }

    /// <summary>
    /// Swagger's <c>basePath</c>, or OpenAPI 3's first server URL with variables filled from their defaults
    /// (except those kept as path placeholders). No trailing slash.
    /// </summary>
    public static string BasePath(JsonObject document, IReadOnlyList<string>? keepVariables = null, int server = 0)
    {
        if (document.Str("basePath") is { Length: > 0 } basePath) return basePath.TrimEnd('/');
        if (document.Arr("servers") is { Count: > 0 } servers)
        {
            if (server < 0 || server >= servers.Count)
                throw new InvalidDataException($"The spec has {servers.Count} server(s); there is no server {server}.");
            if (servers[server].Str("url") is not { Length: > 0 } url) return string.Empty;
            if (servers[server].Obj("variables") is { } variables)
            {
                foreach (var (name, variable) in variables)
                {
                    if (keepVariables?.Contains(name, StringComparer.OrdinalIgnoreCase) == true) continue;
                    if (variable.Prop("default") is { } d && JsonPaths(d) is { } value)
                        url = Regex.Replace(url, Regex.Escape("{" + name + "}"), value.Replace("$", "$$"), RegexOptions.IgnoreCase);
                }
            }
            return url.TrimEnd('/');
        }
        return string.Empty;

        static string? JsonPaths(JsonNode n) => n is JsonValue v ? (v.GetValueKind() == JsonValueKind.String ? v.GetValue<string>() : v.ToJsonString()) : null;
    }

    /// <summary>The first operation's body schema: a Swagger <c>in: body</c> parameter, or OpenAPI 3 request body JSON content. Arrays give their item schema.</summary>
    internal static (JsonNode Schema, string? RefName)? BodySchema(JsonNode document, IEnumerable<JsonNode?> operations)
    {
        foreach (var op in operations)
        {
            if (op is null) continue;
            JsonNode? schema = null;

            var bodyParam = op.Arr("parameters")?.FirstOrDefault(p => string.Equals(p.Str("in"), "body", StringComparison.OrdinalIgnoreCase));
            if (bodyParam is not null) schema = bodyParam.Prop("schema");

            if (schema is null && op.Obj("requestBody").Obj("content") is { } content)
            {
                var media = content.FirstOrDefault(kv => string.Equals(kv.Key, "application/json", StringComparison.OrdinalIgnoreCase));
                if (media.Key is null) media = content.FirstOrDefault(kv => kv.Key.StartsWith("application/json", StringComparison.OrdinalIgnoreCase));
                if (media.Key is null) media = content.FirstOrDefault(kv => kv.Key == "*/*");
                if (media.Key is null) media = content.FirstOrDefault();
                schema = media.Value.Prop("schema");
            }

            if (schema is null) continue;
            if (schema.SchemaType() == "array" && schema.Prop("items") is { } items) schema = items;

            if (schema.Str("$ref") is { Length: > 0 } reference)
            {
                if (Json.ResolveRef(document, reference) is { } resolved && Json.IsTruthy(resolved))
                    return (resolved, reference.Split('/')[^1]);
                continue;
            }
            if (schema.Has("properties")) return (schema, null);
        }
        return null;
    }

    internal static List<PropertyConfig> Properties(JsonNode document, JsonNode schema, string? schemaName, IDraftLog log)
    {
        var results = new List<PropertyConfig>();
        if (schema.Obj("properties") is not { } properties) return results;

        foreach (var (name, propertySchema) in properties)
        {
            if (IsTrue(propertySchema.Prop("readOnly"))) continue;

            string type;
            if (propertySchema.Str("$ref") is { Length: > 0 } reference)
            {
                var resolved = Json.ResolveRef(document, reference);
                if (resolved is not null && Json.IsTruthy(resolved) && (resolved.SchemaType() == "object" || resolved.Has("properties")))
                    type = PropertyTypes.Hashtable;
                else if (resolved is not null && Json.IsTruthy(resolved) && resolved.SchemaType() is { } resolvedType)
                    type = MapType(resolvedType);
                else
                {
                    log.Warn($"Property '{name}' on '{schemaName}' is a nested object reference ($ref: {reference}) - flat JSON-body templates don't support nested property paths yet. Skipping; add '{name}' by hand if it needs to be settable.");
                    continue;
                }
            }
            else
            {
                type = MapType(propertySchema.SchemaType());
            }

            results.Add(new PropertyConfig { JsonName = name, Param = Naming.PascalCase(name), Type = type, Description = propertySchema.Str("description") });
        }

        var seen = new HashSet<string>(ReservedParamNames, StringComparer.OrdinalIgnoreCase);
        var deduped = new List<PropertyConfig>();
        foreach (var p in results)
        {
            if (!seen.Add(p.Param))
            {
                log.Warn($"Property '{p.JsonName}' on '{schemaName}' produces parameter name '{p.Param}', which collides case-insensitively with another property or a reserved cmdlet parameter ({string.Join('/', ReservedParamNames)}) - skipping; rename/merge by hand if it needs to be settable.");
                continue;
            }
            deduped.Add(p);
        }
        return deduped;
    }

    /// <summary>
    /// An operation's declared query parameters as cmdlet parameters: Swagger 2's <c>type</c>/<c>collectionFormat</c> and
    /// OpenAPI 3's <c>schema</c>/<c>explode</c>, with <c>$ref</c>'d parameters resolved. A name that would clash with a path
    /// parameter, a common parameter, -APIVersion or another query parameter is left out with a warning.
    /// </summary>
    internal static List<QueryParameterConfig> QueryParameters(JsonNode document, JsonNode? operation, IReadOnlyList<string> pathParams,
        IReadOnlyList<string> hidden, string noun, IDraftLog log)
    {
        var result = new List<QueryParameterConfig>();
        if (operation.Arr("parameters") is not { } parameters) return result;
        var taken = new HashSet<string>(pathParams, StringComparer.OrdinalIgnoreCase) { "APIVersion" };

        foreach (var raw in parameters)
        {
            var p = raw.Str("$ref") is { } reference ? Json.ResolveRef(document, reference) : raw;
            if (!string.Equals(p.Str("in"), "query", StringComparison.OrdinalIgnoreCase) || p.Str("name") is not { Length: > 0 } name) continue;
            if (hidden.Contains(name, StringComparer.OrdinalIgnoreCase)) continue;

            var param = Naming.PascalCase(name);
            if (param.Length == 0 || Naming.CommonParameters.Contains(param) || !taken.Add(param))
            {
                log.Warn($"{noun}: query parameter '{name}' would be -{param}, which is taken; left out.");
                continue;
            }

            var schema = p.Prop("schema") ?? p;
            if (schema.Str("$ref") is { } schemaRef && Json.ResolveRef(document, schemaRef) is { } resolved) schema = resolved;
            var type = p.Has(JsonRpcSpec.JsonParameterExtension) ? PropertyTypes.Json : schema.SchemaType() switch
            {
                "boolean" => PropertyTypes.Bool,
                "integer" => schema.Str("format") == "int64" ? PropertyTypes.Long : PropertyTypes.Int,
                "number" => PropertyTypes.Decimal,
                "array" => PropertyTypes.Array,
                _ => PropertyTypes.String,
            };
            // OpenAPI 3 query arrays explode by default; Swagger 2 joins with commas unless collectionFormat is multi.
            var explode = p.Prop("schema") is not null
                ? p.Prop("explode") is not JsonValue e || e.GetValueKind() != JsonValueKind.False
                : string.Equals(p.Str("collectionFormat"), "multi", StringComparison.OrdinalIgnoreCase);

            result.Add(new QueryParameterConfig { Name = name, Param = param, Type = type, Explode = type == PropertyTypes.Array && explode, Description = p.Str("description") });
        }
        return result;
    }

    /// <summary>The first of <paramref name="candidates"/> the operation declares as a query parameter, or null.</summary>
    internal static string? DeclaredParameter(JsonNode document, JsonNode? operation, IReadOnlyList<string> candidates)
    {
        if (candidates.Count == 0 || operation.Arr("parameters") is not { } parameters) return null;
        var declared = parameters.Select(p => p.Str("$ref") is { } r ? Json.ResolveRef(document, r) : p)
            .Where(p => string.Equals(p.Str("in"), "query", StringComparison.OrdinalIgnoreCase))
            .Select(p => p.Str("name")).ToHashSet(StringComparer.Ordinal);
        return candidates.FirstOrDefault(declared.Contains);
    }

    /// <summary>A server URL's path alone: <c>https://{topdesk_host}/tas/api</c> becomes <c>/tas/api</c>.</summary>
    internal static string PathOnly(string url)
    {
        var scheme = url.IndexOf("://", StringComparison.Ordinal);
        if (scheme < 0) return url;
        var slash = url.IndexOf('/', scheme + 3);
        return slash < 0 ? "" : url[slash..].TrimEnd('/');
    }

    /// <summary>An item path pattern as a regex: <c>{list}/id/{id}</c> matches <c>/incidents/id/{id}</c> with list <c>/incidents</c>.</summary>
    private static Regex PatternRegex(string pattern) =>
        new("^" + Regex.Escape(pattern).Replace(@"\{list}", "(?<list>.+)").Replace(@"\{id}", @"\{(?<id>[^/{}]+)\}") + "$");

    private static string MapType(string? type) => type switch
    {
        "boolean" => PropertyTypes.Bool,
        "integer" => PropertyTypes.Int,
        "number" => PropertyTypes.Decimal,
        "object" => PropertyTypes.Hashtable,
        "array" => PropertyTypes.Array,
        _ => PropertyTypes.String,
    };

    private static bool IsTrue(JsonNode? node) => node is JsonValue v && v.GetValueKind() switch
    {
        JsonValueKind.True => true,
        JsonValueKind.String => string.Equals(v.GetValue<string>(), "true", StringComparison.OrdinalIgnoreCase),
        _ => false,
    };

    /// <summary>Every <c>{token}</c> the map names, renamed in one pass.</summary>
    private static string Rename(string template, IReadOnlyDictionary<string, string> names) =>
        ParamRegex().Replace(template, m => names.TryGetValue(m.Groups[1].Value, out var name) ? "{" + name + "}" : m.Value);

    private static string ReplaceToken(string template, string token, string replacement) =>
        Regex.Replace(template, Regex.Escape("{" + token + "}"), "{" + replacement.Replace("$", "$$") + "}", RegexOptions.IgnoreCase);

    [GeneratedRegex(@"\{([^/{}]+)\}$")] private static partial Regex TrailingParamRegex();
    [GeneratedRegex(@"\{([^/{}]+)\}")] private static partial Regex ParamRegex();
}
