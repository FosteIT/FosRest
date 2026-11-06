using System.Text.Json;
using System.Text.Json.Nodes;

namespace FosRest.Generator.Specs;

/// <summary>
/// Spec lookups that behave like the PowerShell generator's property access: names match exactly first, then
/// case-insensitively, and "present" means present and not null.
/// </summary>
public static class Json
{
    /// <summary>A property of an object, or null.</summary>
    public static JsonNode? Prop(this JsonNode? node, string name)
    {
        if (node is not JsonObject obj) return null;
        if (obj.TryGetPropertyValue(name, out var exact)) return exact;
        foreach (var (key, value) in obj)
        {
            if (string.Equals(key, name, StringComparison.OrdinalIgnoreCase)) return value;
        }
        return null;
    }

    public static JsonObject? Obj(this JsonNode? node, string name) => node.Prop(name) as JsonObject;

    public static JsonArray? Arr(this JsonNode? node, string name) => node.Prop(name) as JsonArray;

    /// <summary>A string property, or null when missing or not a string.</summary>
    public static string? Str(this JsonNode? node, string name) => node.Prop(name).AsString();

    public static string? AsString(this JsonNode? node) =>
        node is JsonValue v && v.GetValueKind() == JsonValueKind.String ? v.GetValue<string>() : null;

    /// <summary>Whether the property exists and is truthy the way PowerShell sees it: not null, false, 0 or "".</summary>
    public static bool Has(this JsonNode? node, string name) => IsTruthy(node.Prop(name));

    public static bool IsTruthy(JsonNode? node) => node switch
    {
        null => false,
        JsonValue v => v.GetValueKind() switch
        {
            JsonValueKind.False or JsonValueKind.Null => false,
            JsonValueKind.String => v.GetValue<string>().Length > 0,
            JsonValueKind.Number => v.GetValue<double>() != 0,
            _ => true,
        },
        // A collection with no elements is falsy in PowerShell; an object is always truthy.
        JsonArray a => a.Count > 0,
        _ => true,
    };

    /// <summary>A schema's <c>type</c>; an OpenAPI 3.1 type list gives its first non-null entry.</summary>
    public static string? SchemaType(this JsonNode? schema) => schema.Prop("type") switch
    {
        JsonValue v when v.GetValueKind() == JsonValueKind.String => v.GetValue<string>(),
        JsonArray a => a.Select(t => t.AsString()).FirstOrDefault(t => t is not null and not "null"),
        _ => null,
    };

    /// <summary>Resolves a local <c>#/...</c> reference by walking its segments; null for external or broken references.</summary>
    public static JsonNode? ResolveRef(JsonNode document, string reference)
    {
        if (!reference.StartsWith("#/", StringComparison.Ordinal)) return null;
        JsonNode? node = document;
        foreach (var segment in reference.TrimStart('#', '/').Split('/'))
        {
            node = node.Prop(segment.Replace("~1", "/").Replace("~0", "~"));
            if (node is null) return null;
        }
        return node;
    }
}
