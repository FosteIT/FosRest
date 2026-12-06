using System.Text.Json;
using System.Text.Json.Serialization;

namespace FosRest.Generator.Model;

/// <summary>
/// A typed model for the .NET client, drafted from a response schema: <c>Incident</c>, with a property per field. Saved
/// per module beside the resource configs (<c>ResourceConfig/Models/{Module}.json</c>), reviewable and hand-editable.
/// </summary>
public sealed class ModelConfig
{
    /// <summary>The class name, unique in the module's <c>Models</c> namespace.</summary>
    public required string Name { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Description { get; set; }
    public List<ModelPropertyConfig> Properties { get; set; } = [];

    public static List<ModelConfig> Load(string path) =>
        JsonSerializer.Deserialize<List<ModelConfig>>(File.ReadAllText(path), ResourceConfig.JsonOptions) ?? [];

    public static void Save(string path, IEnumerable<ModelConfig> models)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        File.WriteAllText(path, JsonSerializer.Serialize(models.ToList(), ResourceConfig.JsonOptions));
    }

    /// <summary>Where a module's models are saved, given the resource config folder.</summary>
    public static string PathFor(string configDirectory, string module) => System.IO.Path.Combine(configDirectory, "Models", module + ".json");
}

/// <summary>A model property: its name in the JSON, and its type (<see cref="ModelTypes"/>).</summary>
public sealed class ModelPropertyConfig
{
    public required string JsonName { get; set; }
    /// <summary>The C# property name.</summary>
    public required string Name { get; set; }
    public required string Type { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Description { get; set; }
}

/// <summary>
/// A model property's type: <c>string</c>, <c>int</c>, <c>long</c>, <c>double</c>, <c>bool</c>, <c>datetime</c>,
/// <c>object</c> (any JSON object), <c>json</c> (anything), <c>model:Name</c>, <c>list:T</c> or <c>map:T</c> (string keys).
/// </summary>
public static class ModelTypes
{
    public const string String = "string";
    public const string Int = "int";
    public const string Long = "long";
    public const string Double = "double";
    public const string Bool = "bool";
    public const string DateTime = "datetime";
    public const string Object = "object";
    public const string Json = "json";
    public const string ModelPrefix = "model:";
    public const string ListPrefix = "list:";
    public const string MapPrefix = "map:";

    public static string Model(string name) => ModelPrefix + name;

    /// <summary>The model a type is, or lists: <c>Incident</c> for <c>model:Incident</c> and <c>list:model:Incident</c>.</summary>
    public static string? ModelName(string type) =>
        type.StartsWith(ModelPrefix, StringComparison.Ordinal) ? type[ModelPrefix.Length..]
        : type.StartsWith(ListPrefix + ModelPrefix, StringComparison.Ordinal) ? type[(ListPrefix.Length + ModelPrefix.Length)..]
        : null;

    /// <summary>Every model name in a type, rewritten: for renaming models once all of them are known.</summary>
    public static string Rename(string type, Func<string, string> rename) =>
        type.StartsWith(ListPrefix, StringComparison.Ordinal) ? ListPrefix + Rename(type[ListPrefix.Length..], rename)
        : type.StartsWith(MapPrefix, StringComparison.Ordinal) ? MapPrefix + Rename(type[MapPrefix.Length..], rename)
        : type.StartsWith(ModelPrefix, StringComparison.Ordinal) ? ModelPrefix + rename(type[ModelPrefix.Length..])
        : type;
}
