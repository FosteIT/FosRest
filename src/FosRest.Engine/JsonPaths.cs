using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace FosRest.Engine;

/// <summary>Reads the engine-configured paths (next link, items, counts, errors) out of parsed JSON.</summary>
public static class JsonPaths
{
    /// <summary>
    /// Walks <paramref name="path"/> through nested objects. Returns null when the path is empty or any segment
    /// is missing - an empty path is "this API has no such field", never "found". Property names match
    /// exactly first, then case-insensitively.
    /// </summary>
    public static JsonNode? Get(JsonNode? node, IReadOnlyList<string> path)
    {
        if (path.Count == 0) return null;
        var current = node;
        foreach (var segment in path)
        {
            if (current is not JsonObject obj || !TryGetProperty(obj, segment, out current)) return null;
        }
        return current;
    }

    /// <summary>
    /// Resolves an error message/code path that may cross arrays: Cloudflare's <c>{errors:[{message}]}</c> applies the
    /// rest of the path to every element, Meraki's <c>{errors:["..."]}</c> ends at an array of strings. Every value found
    /// is joined with <c>"; "</c>. Without arrays this is the same as <see cref="Get"/>.
    /// </summary>
    public static string? GetErrorDetail(JsonNode? node, IReadOnlyList<string> path)
    {
        if (path.Count == 0) return null;

        IEnumerable<JsonNode?> nodes = [node];
        foreach (var segment in path)
        {
            nodes = nodes.SelectMany(n => n is JsonArray array ? array : (IEnumerable<JsonNode?>)[n])
                .Select(n => n is JsonObject obj && TryGetProperty(obj, segment, out var value) ? value : null)
                .Where(n => n is not null)
                .ToList();
        }

        var strings = nodes
            .SelectMany(n => n is JsonArray array ? array : (IEnumerable<JsonNode?>)[n])
            .Select(ToScalarString)
            .Where(s => !string.IsNullOrEmpty(s))
            .ToList();
        return strings.Count == 0 ? null : string.Join("; ", strings);
    }

    /// <summary>A scalar's text: strings unquoted, numbers and booleans as written, objects and arrays as JSON.</summary>
    public static string? ToScalarString(JsonNode? node) => node switch
    {
        null => null,
        JsonValue value when value.GetValueKind() == JsonValueKind.String => value.GetValue<string>(),
        JsonValue value when value.GetValueKind() == JsonValueKind.Null => null,
        _ => node.ToJsonString(),
    };

    /// <summary>A number, or a numeric string, as a long.</summary>
    public static bool TryGetInt64(JsonNode? node, out long result)
    {
        result = 0;
        if (node is not JsonValue value) return false;
        return value.GetValueKind() switch
        {
            JsonValueKind.Number => value.TryGetValue(out result),
            JsonValueKind.String => long.TryParse(value.GetValue<string>(), NumberStyles.Integer, CultureInfo.InvariantCulture, out result),
            _ => false,
        };
    }

    private static bool TryGetProperty(JsonObject obj, string name, out JsonNode? value)
    {
        if (obj.TryGetPropertyValue(name, out value)) return true;
        foreach (var (key, candidate) in obj)
        {
            if (string.Equals(key, name, StringComparison.OrdinalIgnoreCase))
            {
                value = candidate;
                return true;
            }
        }
        value = null;
        return false;
    }
}
