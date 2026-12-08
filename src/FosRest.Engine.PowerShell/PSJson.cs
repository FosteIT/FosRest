using System.Collections;
using System.Globalization;
using System.Management.Automation;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace FosRest.Engine.PowerShell;

/// <summary>
/// Converts between engine JSON and PowerShell objects the way <c>Invoke-RestMethod</c>/<c>ConvertTo-Json</c> would:
/// objects become PSCustomObjects, integers Int64, ISO 8601 date-times DateTime.
/// </summary>
public static partial class PSJson
{
    private const int MaxDepth = 100;

    /// <summary>Turn ISO 8601 date-time strings into DateTime, as <c>Invoke-RestMethod</c> does. Default true.</summary>
    public static bool ConvertDates { get; set; } = true;

    public static object? ToPSObject(JsonNode? node) => ToPSObject(node, null);

    /// <summary>
    /// As <see cref="ToPSObject(JsonNode?)"/>, as a generated module's object class (<paramref name="shape"/>) describes it:
    /// the properties it knows take its names (<c>created_on</c> is <c>CreatedOn</c>), nested objects and array items
    /// their own class's, and each object its class's type name. What the class doesn't know keeps the API's name.
    /// </summary>
    public static object? ToPSObject(JsonNode? node, Type? shape) => node switch
    {
        null => null,
        JsonObject obj => ToPSCustomObject(obj, shape is null ? null : ObjectShape.For(shape)),
        JsonArray array => array.Select(item => ToPSObject(item, shape)).ToArray(),
        JsonValue value => ToScalar(value),
        _ => node.ToJsonString(),
    };

    private static PSObject ToPSCustomObject(JsonObject obj, ObjectShape? shape)
    {
        var result = new PSObject();
        foreach (var (name, value) in obj)
        {
            var member = shape?.FromJson(name);
            var converted = member?.MapOf is { } mapOf && value is JsonObject map ? ToMap(map, mapOf)
                : ToPSObject(value, member?.Nested);
            var propertyName = member?.Name ?? name;
            // PowerShell property names are case-insensitive; a JSON object with "id" and "Id" keeps the first.
            if (result.Properties[propertyName] is null) result.Properties.Add(new PSNoteProperty(propertyName, converted));
        }
        if (shape is not null) result.TypeNames.Insert(0, shape.TypeName);
        HideAnnotations(result);
        return result;
    }

    /// <summary>A map: its keys as sent - they are data - and each value as <paramref name="valueShape"/>.</summary>
    private static PSObject ToMap(JsonObject map, Type valueShape)
    {
        var result = new PSObject();
        foreach (var (key, value) in map)
        {
            if (result.Properties[key] is null) result.Properties.Add(new PSNoteProperty(key, ToPSObject(value, valueShape)));
        }
        return result;
    }

    /// <summary>
    /// OData annotations (<c>@odata.etag</c>, <c>manager@odata.type</c>) stay on the object - an etag is what an update's
    /// <c>If-Match</c> wants - but out of the default table and list: <c>Select-Object *</c> or the property shows them.
    /// </summary>
    private static void HideAnnotations(PSObject result)
    {
        var names = result.Properties.Select(p => p.Name).ToList();
        if (!names.Any(IsAnnotation)) return;
        var shown = names.Where(n => !IsAnnotation(n)).ToArray();
        if (shown.Length == 0) return;
        result.Members.Add(new PSMemberSet("PSStandardMembers", [new PSPropertySet("DefaultDisplayPropertySet", shown)]));
    }

    private static bool IsAnnotation(string name) => name.Contains("@odata.", StringComparison.OrdinalIgnoreCase);

    private static object? ToScalar(JsonValue value)
    {
        switch (value.GetValueKind())
        {
            case JsonValueKind.String:
                var s = value.GetValue<string>();
                return ConvertDates && TryParseIsoDate(s, out var date) ? date : s;
            case JsonValueKind.Number:
                if (value.TryGetValue(out long l)) return l;
                if (value.TryGetValue(out double d)) return d;
                return value.ToJsonString();
            case JsonValueKind.True: return true;
            case JsonValueKind.False: return false;
            case JsonValueKind.Null: return null;
            default:
                // A value created in code rather than parsed, e.g. JsonValue.Create(someString).
                return value.TryGetValue(out object? raw) ? raw : value.ToJsonString();
        }
    }

    private static bool TryParseIsoDate(string s, out DateTime date)
    {
        date = default;
        if (s.Length < 16 || !IsoDateRegex().IsMatch(s)) return false;
        if (!DateTimeOffset.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var dto)) return false;
        // Like Invoke-RestMethod: "Z" is UTC, an explicit offset becomes local time, no offset stays unspecified.
        date = s.EndsWith('Z') || s.EndsWith('z') ? dto.UtcDateTime
            : HasOffset(s) ? dto.LocalDateTime
            : DateTime.SpecifyKind(dto.DateTime, DateTimeKind.Unspecified);
        return true;
    }

    private static bool HasOffset(string s) => s.Length > 6 && (s[^6] == '+' || s[^6] == '-') && s[^3] == ':';

    /// <summary>
    /// Converts a PowerShell value - hashtable, PSCustomObject, array, scalar, or any .NET object's public
    /// properties - to JSON. A string is a JSON string; parse JSON text with <see cref="JsonNode.Parse(string, JsonNodeOptions?, JsonDocumentOptions)"/>.
    /// </summary>
    public static JsonNode? ToJsonNode(object? value) => ToJsonNode(value, 0);

    private static JsonNode? ToJsonNode(object? value, int depth)
    {
        if (depth > MaxDepth) throw new ArgumentException($"Object is nested deeper than {MaxDepth} levels (a reference cycle?).");
        if (value is PSObject pso)
        {
            if (pso.BaseObject is PSCustomObject) return FromProperties(pso, depth);
            value = pso.BaseObject;
        }

        switch (value)
        {
            case null: return null;
            case JsonNode node: return node.DeepClone();
            case JsonElement element: return JsonNode.Parse(element.GetRawText());
            case string s: return JsonValue.Create(s);
            case char c: return JsonValue.Create(c.ToString());
            case bool b: return JsonValue.Create(b);
            case int or long or short or byte or sbyte or uint or ulong or ushort:
                return JsonValue.Create(Convert.ToInt64(value, CultureInfo.InvariantCulture));
            case float f: return JsonValue.Create(f);
            case double d: return JsonValue.Create(d);
            case decimal m: return JsonValue.Create(m);
            case DateTime dt: return JsonValue.Create(dt.ToString("o", CultureInfo.InvariantCulture));
            case DateTimeOffset dto: return JsonValue.Create(dto.ToString("o", CultureInfo.InvariantCulture));
            case Guid g: return JsonValue.Create(g.ToString());
            case Enum e: return JsonValue.Create(e.ToString());
            case Uri u: return JsonValue.Create(u.ToString());
            case TimeSpan ts: return JsonValue.Create(ts.ToString("c", CultureInfo.InvariantCulture));
            case System.Security.SecureString:
                throw new ArgumentException("A SecureString cannot be sent as JSON; convert it explicitly.");
            case IDictionary dict:
                var obj = new JsonObject();
                foreach (DictionaryEntry entry in dict) obj[entry.Key.ToString()!] = ToJsonNode(entry.Value, depth + 1);
                return obj;
            case IEnumerable list:
                var array = new JsonArray();
                foreach (var item in list) array.Add(ToJsonNode(item, depth + 1));
                return array;
            default:
                return FromProperties(PSObject.AsPSObject(value), depth);
        }
    }

    /// <summary>An object's properties as JSON - under the API's names when a cmdlet wrote it as a class with names of its own.</summary>
    private static JsonObject FromProperties(PSObject pso, int depth)
    {
        var obj = new JsonObject();
        var shape = pso.BaseObject is PSCustomObject ? ObjectShape.Of(pso.TypeNames) : null;
        foreach (var property in pso.Properties)
        {
            if (property.MemberType is not (PSMemberTypes.NoteProperty or PSMemberTypes.Property or PSMemberTypes.AliasProperty or PSMemberTypes.ScriptProperty)) continue;
            object? propertyValue;
            try { propertyValue = property.Value; }
            catch (GetValueException) { continue; }
            obj[shape?.ToJson(property.Name) ?? property.Name] = ToJsonNode(propertyValue, depth + 1);
        }
        return obj;
    }

    /// <summary>A request body from a cmdlet parameter: a string goes as it is, anything else is converted to JSON.</summary>
    public static object? ToRequestBody(object? body) => body switch
    {
        null => null,
        PSObject { BaseObject: string s } => s,
        string s => s,
        PSObject { BaseObject: byte[] bytes } => bytes,
        byte[] bytes => bytes,
        _ => ToJsonNode(body),
    };

    [GeneratedRegex(@"^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}(:\d{2}(\.\d{1,7})?)?(Z|z|[+-]\d{2}:\d{2})?$")]
    private static partial Regex IsoDateRegex();
}
