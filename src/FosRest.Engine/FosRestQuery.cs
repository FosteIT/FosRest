using System.Collections;
using System.Globalization;
using System.Text.Json.Nodes;

namespace FosRest.Engine;

/// <summary>
/// The query parameters an API declares for a call, as typed properties - generated clients derive one per list or
/// get operation. Only the properties set are sent, in the order they were set; <see cref="AdditionalParameters"/>
/// covers anything the spec didn't declare.
/// </summary>
public abstract class FosRestQuery
{
    private readonly List<string> _order = [];
    private readonly Dictionary<string, (object? Value, bool Explode)> _values = new(StringComparer.Ordinal);

    /// <summary>Parameters sent as they are, after the typed ones.</summary>
    public Dictionary<string, string> AdditionalParameters { get; } = new(StringComparer.Ordinal);

    public bool IsSet(string name) => _values.ContainsKey(name) || AdditionalParameters.ContainsKey(name);

    protected T? GetValue<T>(string name) => _values.TryGetValue(name, out var v) && v.Value is T t ? t : default;

    /// <param name="explode">For a list value: repeat the parameter per item (<c>a=1&amp;a=2</c>) rather than join with commas.</param>
    protected void SetValue(string name, object? value, bool explode = false)
    {
        if (value is null)
        {
            _values.Remove(name);
            _order.Remove(name);
            return;
        }
        if (!_values.ContainsKey(name)) _order.Add(name);
        _values[name] = (value, explode);
    }

    /// <summary>The name/value pairs to send, values unescaped.</summary>
    public IEnumerable<KeyValuePair<string, string>> ToPairs()
    {
        foreach (var name in _order)
        {
            var (value, explode) = _values[name];
            if (value is IEnumerable list and not string and not JsonNode)
            {
                var items = list.Cast<object?>().Select(Format).ToList();
                if (explode) { foreach (var item in items) yield return new(name, item); }
                else yield return new(name, string.Join(',', items));
            }
            else
            {
                yield return new(name, Format(value));
            }
        }
        foreach (var (name, value) in AdditionalParameters) yield return new(name, value);
    }

    /// <summary>The resource path with these parameters appended.</summary>
    public string Apply(string resource)
    {
        var pairs = ToPairs().Select(p => Uri.EscapeDataString(p.Key) + "=" + Uri.EscapeDataString(p.Value)).ToList();
        if (pairs.Count == 0) return resource;
        return resource + (resource.Contains('?') ? "&" : "?") + string.Join('&', pairs);
    }

    /// <summary>Applies an optional query; null leaves the resource as it is.</summary>
    public static string Apply(FosRestQuery? query, string resource) => query is null ? resource : query.Apply(resource);

    private static string Format(object? value) => value switch
    {
        null => "",
        // JSON (an object or array a parameter takes) as compact JSON; a JSON string as its text.
        JsonValue v when v.GetValueKind() == System.Text.Json.JsonValueKind.String => v.GetValue<string>(),
        JsonNode n => n.ToJsonString(),
        bool b => b ? "true" : "false",
        DateTime dt => dt.ToString("o", CultureInfo.InvariantCulture),
        DateTimeOffset dto => dto.ToString("o", CultureInfo.InvariantCulture),
        IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
        _ => value.ToString() ?? "",
    };

    /// <summary>
    /// The parameters as JSON fields, typed: a list as an array, a number as a number, JSON as it is (a JSON-RPC engine's
    /// params fields). <see cref="AdditionalParameters"/> are strings.
    /// </summary>
    public JsonObject ToJson()
    {
        var fields = new JsonObject();
        foreach (var name in _order) fields[name] = ToNode(_values[name].Value);
        foreach (var (name, value) in AdditionalParameters) fields[name] = value;
        return fields;
    }

    private static JsonNode? ToNode(object? value) => value switch
    {
        null => null,
        JsonNode node => node.DeepClone(),
        string s => JsonValue.Create(s),
        bool b => JsonValue.Create(b),
        int i => JsonValue.Create(i),
        long l => JsonValue.Create(l),
        decimal d => JsonValue.Create(d),
        double d => JsonValue.Create(d),
        IEnumerable list => new JsonArray([.. list.Cast<object?>().Select(ToNode)]),
        _ => JsonValue.Create(Format(value)),
    };

    public override string ToString() => Apply("");
}
