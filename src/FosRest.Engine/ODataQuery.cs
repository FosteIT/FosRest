using System.Text.Json.Nodes;

namespace FosRest.Engine;

/// <summary>OData query options for a list or get call. Each is sent only when set.</summary>
public sealed record ODataQuery
{
    public IReadOnlyList<string>? Select { get; init; }
    public IReadOnlyList<string>? Expand { get; init; }
    public string? Filter { get; init; }
    /// <summary>Page size (<c>$top</c>).</summary>
    public int? Top { get; init; }
    public string? OrderBy { get; init; }
    public bool Count { get; init; }

    /// <summary>The resource path with these options appended, <c>$filter</c> encoded if the engine needs it.</summary>
    public string Apply(string resource, EngineConfig engine) =>
        UriTools.BuildODataUri(resource, Select, Expand, Filter, Top, OrderBy, Count, engine.EncodeFilter);

    /// <summary>Applies an optional query; null leaves the resource as it is.</summary>
    public static string Apply(ODataQuery? query, string resource, EngineConfig engine) =>
        query is null ? resource : query.Apply(resource, engine);
}

/// <summary>
/// A request body with typed properties that only sends what was set: a property never assigned is left out,
/// one assigned null is sent as JSON null. Generated clients derive one per resource;
/// <see cref="AdditionalProperties"/> covers anything the spec didn't describe.
/// </summary>
public abstract class FosRestBody
{
    private readonly JsonObject _json = new();

    /// <summary>Fields sent as they are, alongside (and overriding) the typed ones.</summary>
    public JsonObject AdditionalProperties { get; } = new();

    /// <summary>Whether <paramref name="jsonName"/> has been set.</summary>
    public bool IsSet(string jsonName) => _json.ContainsKey(jsonName) || AdditionalProperties.ContainsKey(jsonName);

    /// <summary>The JSON to send.</summary>
    public JsonObject ToJson()
    {
        var result = (JsonObject)_json.DeepClone();
        foreach (var (name, value) in AdditionalProperties) result[name] = value?.DeepClone();
        return result;
    }

    protected string? GetString(string jsonName) =>
        _json.TryGetPropertyValue(jsonName, out var node) && node is JsonValue v && v.TryGetValue(out string? s) ? s : null;

    /// <summary>A value-type field, or null when not set (or set to null).</summary>
    protected T? GetStruct<T>(string jsonName) where T : struct =>
        _json.TryGetPropertyValue(jsonName, out var node) && node is JsonValue v && v.TryGetValue(out T value) ? value : null;

    protected JsonNode? GetNode(string jsonName) => _json.TryGetPropertyValue(jsonName, out var node) ? node : null;

    protected void SetValue(string jsonName, string? value) => _json[jsonName] = value is null ? null : JsonValue.Create(value);
    protected void SetValue(string jsonName, bool? value) => _json[jsonName] = value is null ? null : JsonValue.Create(value.Value);
    protected void SetValue(string jsonName, int? value) => _json[jsonName] = value is null ? null : JsonValue.Create(value.Value);
    protected void SetValue(string jsonName, long? value) => _json[jsonName] = value is null ? null : JsonValue.Create(value.Value);
    protected void SetValue(string jsonName, decimal? value) => _json[jsonName] = value is null ? null : JsonValue.Create(value.Value);
    protected void SetValue(string jsonName, double? value) => _json[jsonName] = value is null ? null : JsonValue.Create(value.Value);
    protected void SetNode(string jsonName, JsonNode? value) => _json[jsonName] = value?.DeepClone();

    /// <summary>Throws unless every name in <paramref name="jsonNames"/> is set - for a create call's required fields.</summary>
    public void EnsureSet(params string[] jsonNames)
    {
        var missing = jsonNames.Where(n => !IsSet(n)).ToList();
        if (missing.Count > 0) throw new ArgumentException($"Required field(s) not set: {string.Join(", ", missing)}.");
    }

    public override string ToString() => ToJson().ToJsonString();
}
