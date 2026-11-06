using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using FosRest.Generator.Model;
using FosRest.Generator.Specs;

namespace FosRest.Generator.Drafting;

/// <summary>A one-segment collection path (<c>/users</c>) and its item path's id placeholder, if it has one.</summary>
public sealed record TopLevelPath(string Path, bool HasPost, string? ItemIdParam)
{
    public bool HasItemPath => ItemIdParam is not null;
}

/// <summary>
/// Microsoft Graph-style discovery: every one-segment collection (<c>/users</c>) that has an item path
/// (<c>/users/{user-id}</c>) becomes a resource, its body schema taken from the first schema reference after a
/// request body. These are the rules the PowerShell generator's YAML line scanner applied, on a parsed document.
/// </summary>
public static partial class OpenApiTopLevel
{
    public static IReadOnlyList<TopLevelPath> Discover(JsonObject document)
    {
        var paths = document.Obj("paths") ?? [];
        var candidates = new List<string>();
        foreach (var (path, _) in paths)
        {
            if (TopLevelRegex().IsMatch(path)) candidates.Add(path);
        }

        var itemIds = new Dictionary<string, string>();
        foreach (var (path, _) in paths)
        {
            var m = ItemRegex().Match(path);
            if (m.Success && candidates.Contains(m.Groups[1].Value)) itemIds[m.Groups[1].Value] = m.Groups[2].Value;
        }

        return candidates
            .Select(p => new TopLevelPath(p, paths[p] is JsonObject ops && ops.ContainsKey("post"), itemIds.GetValueOrDefault(p)))
            .ToList();
    }

    /// <summary>Drafts one resource. Properties come back with RequiredForNew/ExcludeFromSet false: those are judgment calls for review.</summary>
    /// <exception cref="InvalidDataException">The body schema the request body names is missing.</exception>
    public static ResourceConfig Draft(
        JsonObject document, string itemPath, string listPath, string module, string engine, string area, string noun, string rawIdParam,
        string apiVersion, string prefix, IDraftLog log)
    {
        var paths = document.Obj("paths") ?? [];
        var itemOps = paths[itemPath] as JsonObject ?? throw new InvalidDataException($"Path '{itemPath}' not found.");
        var listOps = paths[listPath] as JsonObject;

        var verbs = new List<string> { "Get" };
        if (listOps?.ContainsKey("post") == true) verbs.Add("New");
        if (itemOps.ContainsKey("patch")) verbs.Add("Set");
        if (itemOps.ContainsKey("delete")) verbs.Add("Remove");

        var schemaName = FirstRequestBodySchema(itemOps) ?? (listOps is null ? null : FirstRequestBodySchema(listOps));
        var properties = new List<PropertyConfig>();
        if (schemaName is not null)
        {
            var schema = document.Obj("components").Obj("schemas")?[schemaName]
                ?? throw new InvalidDataException($"Schema '{schemaName}' not found under components/schemas.");
            if (FirstPropertiesBlock(schema) is { } block)
            {
                foreach (var (name, propertySchema) in block)
                {
                    if (name == "@odata.type") continue;
                    properties.Add(new PropertyConfig
                    {
                        JsonName = name,
                        Param = Naming.PascalCase(name),
                        Type = SchemaTypes.Map(document, propertySchema),
                        Description = propertySchema.Str("description"),
                    });
                }
            }
        }
        else
        {
            log.Warn($"No requestBody schema $ref found for '{itemPath}' - New/Set property list left empty; fill in manually.");
        }

        var idParam = Naming.GraphIdParam(rawIdParam);
        properties.RemoveAll(p => string.Equals(p.Param, idParam, StringComparison.OrdinalIgnoreCase));
        foreach (var p in properties.Where(p => string.Equals(p.JsonName, "displayName", StringComparison.OrdinalIgnoreCase)))
            p.RequiredForNew = true;

        return new ResourceConfig
        {
            Module = module,
            Engine = engine,
            Area = area,
            Noun = noun,
            ResourcePathTemplate = Regex.Replace(itemPath, Regex.Escape("{" + rawIdParam + "}"), "{" + idParam + "}", RegexOptions.IgnoreCase),
            ListPathTemplate = listPath,
            IdParam = idParam,
            ApiVersion = apiVersion,
            Verbs = verbs,
            CreateVerb = "Post",
            UpdateVerb = "Patch",
            Properties = properties,
            Prefix = prefix,
        };
    }

    /// <summary>
    /// The first <c>#/components/schemas/X</c> reference that follows a <c>requestBody</c> key, in document order -
    /// normally the request body's own schema.
    /// </summary>
    internal static string? FirstRequestBodySchema(JsonNode operations)
    {
        var seenRequestBody = false;
        foreach (var (key, value) in Walk(operations))
        {
            if (key == "requestBody") seenRequestBody = true;
            else if (seenRequestBody && key == "$ref" && value.AsString() is { } reference)
            {
                var m = SchemaRefRegex().Match(reference);
                if (m.Success) return m.Groups[1].Value;
            }
        }
        return null;
    }

    /// <summary>The first <c>properties</c> object anywhere in a schema, in document order - the schema's own properties, not inherited ones.</summary>
    internal static JsonObject? FirstPropertiesBlock(JsonNode schema) =>
        Walk(schema).Where(kv => kv.Key == "properties").Select(kv => kv.Value).OfType<JsonObject>().FirstOrDefault();

    /// <summary>Every key and its value, depth first in document order.</summary>
    private static IEnumerable<KeyValuePair<string, JsonNode?>> Walk(JsonNode? node)
    {
        switch (node)
        {
            case JsonObject obj:
                foreach (var kv in obj)
                {
                    yield return kv;
                    foreach (var inner in Walk(kv.Value)) yield return inner;
                }
                break;
            case JsonArray array:
                foreach (var item in array)
                {
                    foreach (var inner in Walk(item)) yield return inner;
                }
                break;
        }
    }

    [GeneratedRegex(@"^/[a-zA-Z0-9_.]+$")] private static partial Regex TopLevelRegex();
    [GeneratedRegex(@"^(/[a-zA-Z0-9_.]+)/\{([a-zA-Z0-9_-]+)\}$")] private static partial Regex ItemRegex();
    [GeneratedRegex(@"^#/components/schemas/([\w\.]+)$")] private static partial Regex SchemaRefRegex();
}

/// <summary>Maps a property schema to a config property type.</summary>
public static class SchemaTypes
{
    /// <summary>
    /// Follows <c>$ref</c>, and <c>anyOf</c>/<c>oneOf</c>/<c>allOf</c> wrappers (Graph's "<c>$ref</c> or null"), to the
    /// underlying type. Objects become hashtable, arrays array, integers int (long for int64), numbers decimal.
    /// </summary>
    public static string Map(JsonNode document, JsonNode? schema, int depth = 0)
    {
        if (schema is null || depth > 16) return PropertyTypes.String;
        if (schema.Str("$ref") is { } reference)
            return Json.ResolveRef(document, reference) is { } target ? Map(document, target, depth + 1) : PropertyTypes.Hashtable;

        switch (schema.SchemaType())
        {
            case "boolean": return PropertyTypes.Bool;
            case "integer": return schema.Str("format") == "int64" ? PropertyTypes.Long : PropertyTypes.Int;
            // Graph writes 32-bit integers as number/int32.
            case "number": return schema.Str("format") switch
            {
                "int8" or "int16" or "int32" or "uint8" => PropertyTypes.Int,
                "int64" => PropertyTypes.Long,
                _ => PropertyTypes.Decimal,
            };
            case "array": return PropertyTypes.Array;
            case "object": return PropertyTypes.Hashtable;
            case "string": return PropertyTypes.String;
        }

        foreach (var combinator in new[] { "anyOf", "oneOf", "allOf" })
        {
            var members = schema.Arr(combinator)?.Where(m => !IsNullOnly(m)).ToList();
            if (members is { Count: > 0 }) return Map(document, members[0], depth + 1);
        }
        return schema.Has("properties") ? PropertyTypes.Hashtable : PropertyTypes.String;
    }

    /// <summary>A member that only says "or null": <c>{ type: object, nullable: true }</c> with nothing else, or <c>{ type: null }</c>.</summary>
    private static bool IsNullOnly(JsonNode? member) =>
        member is JsonObject obj
        && (obj.SchemaType() == "null"
            || (obj.Prop("nullable") is JsonValue n && n.GetValueKind() == System.Text.Json.JsonValueKind.True
                && obj.All(kv => kv.Key is "nullable" or "type")));
}
