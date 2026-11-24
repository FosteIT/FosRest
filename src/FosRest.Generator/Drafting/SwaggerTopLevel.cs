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
    public static IReadOnlyList<SwaggerCandidate> Discover(JsonObject document, IReadOnlyList<string>? scopeTokens = null)
    {
        scopeTokens ??= ArmScopeTokens;
        var paths = document.Obj("paths");
        if (paths is null) return [];

        var results = new List<SwaggerCandidate>();
        foreach (var (itemPath, ops) in paths)
        {
            var idMatch = TrailingParamRegex().Match(itemPath);
            if (!idMatch.Success || !ops.Has("get")) continue;

            var idParam = idMatch.Groups[1].Value;
            var listPath = itemPath[..^idMatch.Value.Length].TrimEnd('/');
            if (listPath.Length == 0) continue;
            var listOps = paths.Prop(listPath);
            if (!listOps.Has("get")) continue;

            var others = ParamRegex().Matches(itemPath).Select(m => m.Groups[1].Value)
                .Where(t => !string.Equals(t, idParam, StringComparison.OrdinalIgnoreCase));
            if (others.Any(t => !scopeTokens.Contains(t, StringComparer.OrdinalIgnoreCase))) continue;

            results.Add(new SwaggerCandidate(itemPath, listPath, idParam, ops.Has("put"), ops.Has("patch"), ops.Has("delete"), listOps.Has("post")));
        }

        var claimed = results.Select(r => r.ListPath).ToHashSet(StringComparer.Ordinal);
        foreach (var (path, ops) in paths)
        {
            if (ParamRegex().IsMatch(path) || !ops.Has("get") || claimed.Contains(path)) continue;
            results.Add(new SwaggerCandidate(null, path, null, false, false, false, ops.Has("post")));
        }
        return results;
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
        public string Prefix { get; init; } = "Fos";
    }

    public static ResourceConfig Draft(JsonObject document, DraftRequest r, IDraftLog log)
    {
        var paths = document.Obj("paths");
        var basePath = BasePath(document, r.ServerVariableParams);

        if (string.IsNullOrEmpty(r.ItemPath))
        {
            if (string.IsNullOrEmpty(r.ListPath)) throw new ArgumentException("Either an item path or a list path is required.");
            if (paths.Prop(r.ListPath) is null) throw new InvalidDataException($"Path '{r.ListPath}' not found.");
            return new ResourceConfig
            {
                Module = r.Module, Engine = r.Engine, Area = r.Area, Noun = r.Noun,
                ListPathTemplate = basePath + r.ListPath, ApiVersion = r.ApiVersion, Verbs = ["Get"], Prefix = r.Prefix,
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
        else
        {
            log.Warn($"No resolvable body schema found for '{r.ItemPath}' (checked PUT/POST/PATCH per the {r.Convention} convention) - New/Set property list left empty; fill in manually.");
        }

        var idParamName = r.IdParamOverride ?? Naming.PascalCase(r.IdParam);
        var resourcePath = basePath + ReplaceToken(r.ItemPath, r.IdParam, idParamName);
        var listPath = !string.IsNullOrEmpty(r.ListPath)
            ? basePath + r.ListPath
            : Regex.Replace(resourcePath, $@"/\{{{Regex.Escape(idParamName)}\}}$", "", RegexOptions.IgnoreCase);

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
            if (idProperty is not null)
                properties.Add(new PropertyConfig { JsonName = idProperty.JsonName, Param = idProperty.Param, Type = idProperty.Type, RequiredForNew = true, ExcludeFromSet = true });
        }

        return new ResourceConfig
        {
            Module = r.Module, Engine = r.Engine, Area = r.Area, Noun = r.Noun,
            ResourcePathTemplate = resourcePath, ListPathTemplate = listPath, IdParam = idParamName, ApiVersion = r.ApiVersion,
            Verbs = verbs, CreateVerb = createVerb, UpdateVerb = updateVerb, Properties = properties, Prefix = r.Prefix,
        };
    }

    /// <summary>
    /// Swagger's <c>basePath</c>, or OpenAPI 3's first server URL with variables filled from their defaults
    /// (except those kept as path placeholders). No trailing slash.
    /// </summary>
    public static string BasePath(JsonObject document, IReadOnlyList<string>? keepVariables = null)
    {
        if (document.Str("basePath") is { Length: > 0 } basePath) return basePath.TrimEnd('/');
        if (document.Arr("servers") is { Count: > 0 } servers && servers[0].Str("url") is { Length: > 0 } url)
        {
            if (servers[0].Obj("variables") is { } variables)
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

    private static string ReplaceToken(string template, string token, string replacement) =>
        Regex.Replace(template, Regex.Escape("{" + token + "}"), "{" + replacement.Replace("$", "$$") + "}", RegexOptions.IgnoreCase);

    [GeneratedRegex(@"\{([^/{}]+)\}$")] private static partial Regex TrailingParamRegex();
    [GeneratedRegex(@"\{([^/{}]+)\}")] private static partial Regex ParamRegex();
}
