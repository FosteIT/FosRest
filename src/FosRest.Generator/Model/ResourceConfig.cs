using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace FosRest.Generator.Model;

/// <summary>
/// One resource to generate: its paths, the verbs it supports and the properties its New/Set cmdlets take. Drafted
/// from a spec, reviewable and hand-editable as JSON - the same shape the PowerShell generator's ResourceConfig files
/// had, so those still load.
/// </summary>
public sealed class ResourceConfig
{
    /// <summary>The PowerShell module it goes in, e.g. <c>Fos.TOPdesk</c>.</summary>
    public required string Module { get; set; }
    /// <summary>The engine its requests go to.</summary>
    public required string Engine { get; set; }
    /// <summary>
    /// The module with the engine's Connect, Disconnect and Invoke-Request, which this one requires; null when the module
    /// has its own (<see cref="Products.SourceDefinition.ConnectModule"/>).
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ConnectModule { get; set; }
    /// <summary>A folder for its generated files, e.g. <c>API/Users</c>.</summary>
    public string Area { get; set; } = "API";
    /// <summary>The cmdlet noun after the prefix: <c>TOPdeskIncident</c> makes <c>Get-FosTOPdeskIncident</c>.</summary>
    public required string Noun { get; set; }
    /// <summary>The item path, with <see cref="IdParam"/> as its last placeholder. Null for a list-only resource.</summary>
    public string? ResourcePathTemplate { get; set; }
    public string? ListPathTemplate { get; set; }
    /// <summary>The item path's identifier placeholder. Null for a list-only resource.</summary>
    public string? IdParam { get; set; }
    /// <summary>The API version the cmdlets default to.</summary>
    public string? ApiVersion { get; set; }
    /// <summary>Any of Get, New, Set, Remove.</summary>
    public List<string> Verbs { get; set; } = [];
    /// <summary><c>Post</c> to the list path (the caller gets an id back) or <c>Put</c> to the item path (the caller names it).</summary>
    public string? CreateVerb { get; set; }
    /// <summary><c>Patch</c> or <c>Put</c>.</summary>
    public string? UpdateVerb { get; set; }
    public List<PropertyConfig> Properties { get; set; } = [];
    /// <summary>
    /// <c>OData</c>: Get cmdlets take -Select/-Expand/-Filter/-PageSize/-OrderBy (Graph, Azure, and configs from the PowerShell
    /// generator). <c>Spec</c>: they take the query parameters the spec declares (<see cref="ListQueryParameters"/>, <see cref="GetQueryParameters"/>).
    /// </summary>
    public string QueryStyle { get; set; } = QueryStyles.OData;
    /// <summary>The list operation's query parameters (<see cref="QueryStyles.Spec"/> only).</summary>
    public List<QueryParameterConfig> ListQueryParameters { get; set; } = [];
    /// <summary>The get-by-id operation's query parameters (<see cref="QueryStyles.Spec"/> only).</summary>
    public List<QueryParameterConfig> GetQueryParameters { get; set; } = [];
    /// <summary>The list operation's offset parameter (e.g. <c>pageStart</c>), which the engine raises to page through 206 Partial Content.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? OffsetParameter { get; set; }
    /// <summary>The spec's own words for each operation (summary, then description), keyed List, Get, New, Set, Remove - for help text.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string, string>? Docs { get; set; }
    /// <summary>
    /// The typed result of each operation, keyed List (an item), Get, New, Set and Operation: <c>model:Incident</c> or
    /// <c>list:model:Incident</c> (<see cref="ModelTypes"/>). The client then returns models, with the JSON as it came from
    /// <c>...JsonAsync</c> methods beside them. Null: JSON only.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string, string>? Models { get; set; }
    /// <summary>The spec's documentation link for the resource, if it gives one.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? DocsUrl { get; set; }
    /// <summary>The cmdlet prefix, e.g. <c>Fos</c>.</summary>
    public string Prefix { get; set; } = "Fos";
    /// <summary>
    /// Set for an operation cmdlet - one request that is not a resource's Get/New/Set/Remove (an action like
    /// <c>/incidents/id/{id}/archive</c>, an upload, a PATCH beside a resource's PUT). <see cref="Noun"/> is then the
    /// whole cmdlet noun, <see cref="Properties"/> its body's properties, and the resource fields are unused.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public OperationConfig? Operation { get; set; }
    /// <summary>
    /// The paths start with a part whose placeholder may be left out, the request then going to another path: FortiManager's
    /// <c>/pm/config/adom/{Adom}/obj/...</c> without -Adom is <c>/pm/config/global/obj/...</c>. Its parameter is then optional.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public OptionalPrefixConfig? OptionalPrefix { get; set; }
    /// <summary>
    /// Parameters every call sends, with no cmdlet parameter: ones the spec requires with a single value (FortiAnalyzer's
    /// <c>apiver: 3</c>). A JSON-RPC engine's params fields, a REST engine's query parameters.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public JsonObject? FixedParameters { get; set; }

    [JsonIgnore]
    public bool IsListOnly => string.IsNullOrEmpty(IdParam) || string.IsNullOrEmpty(ResourcePathTemplate);

    /// <summary>The list path, derived from the item path when not given.</summary>
    [JsonIgnore]
    public string EffectiveListPath => ListPathTemplate
        ?? System.Text.RegularExpressions.Regex.Replace(ResourcePathTemplate!, $@"/?\{{{System.Text.RegularExpressions.Regex.Escape(IdParam!)}\}}/?$", "");

    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>Reads a config file: one resource or an array of them.</summary>
    public static List<ResourceConfig> Load(string path)
    {
        var text = File.ReadAllText(path).TrimStart();
        return text.StartsWith('[')
            ? JsonSerializer.Deserialize<List<ResourceConfig>>(text, JsonOptions) ?? []
            : [JsonSerializer.Deserialize<ResourceConfig>(text, JsonOptions)!];
    }

    public static void Save(string path, IEnumerable<ResourceConfig> configs)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        File.WriteAllText(path, JsonSerializer.Serialize(configs.ToList(), JsonOptions));
    }
}

/// <summary>See <see cref="ResourceConfig.OptionalPrefix"/>.</summary>
public sealed class OptionalPrefixConfig
{
    /// <summary>The path parameter that may be left out, e.g. <c>Adom</c>.</summary>
    public required string Param { get; set; }
    /// <summary>The paths' leading part with it, e.g. <c>/pm/config/adom/{Adom}</c>.</summary>
    public required string Prefix { get; set; }
    /// <summary>The leading part without it, e.g. <c>/pm/config/global</c>.</summary>
    public required string Without { get; set; }

    /// <summary>A path without the parameter: <see cref="Without"/> in place of <see cref="Prefix"/>. Null for a path not starting with the prefix.</summary>
    public string? PathWithout(string template) =>
        template.StartsWith(Prefix, StringComparison.Ordinal) && (template.Length == Prefix.Length || template[Prefix.Length] == '/')
            ? Without + template[Prefix.Length..]
            : null;
}

/// <summary>A request body property and the cmdlet parameter it becomes.</summary>
public sealed class PropertyConfig
{
    /// <summary>The name in the JSON body.</summary>
    public required string JsonName { get; set; }
    /// <summary>The parameter name.</summary>
    public required string Param { get; set; }
    /// <summary>string, bool, int, long, decimal, hashtable (an object) or array.</summary>
    public string Type { get; set; } = "string";
    /// <summary>Mandatory on New.</summary>
    public bool RequiredForNew { get; set; }
    /// <summary>Left off Set.</summary>
    public bool ExcludeFromSet { get; set; }
    /// <summary>The spec's description, for help text.</summary>
    [JsonPropertyName("_description")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Description { get; set; }
}

/// <summary>One request as a cmdlet: <c>Invoke-FosTOPdeskIncidentArchive -IncidentId x</c> is a PUT to <c>.../incidents/id/{IncidentId}/archive</c>.</summary>
public sealed class OperationConfig
{
    /// <summary>The cmdlet's verb, an approved PowerShell verb.</summary>
    public required string Verb { get; set; }
    /// <summary>POST, PUT, PATCH or DELETE.</summary>
    public required string Method { get; set; }
    /// <summary>The path, its placeholders named as the cmdlet's parameters.</summary>
    public required string PathTemplate { get; set; }
    /// <summary>What the request sends: see <see cref="OperationBodies"/>.</summary>
    public string Body { get; set; } = OperationBodies.None;
    /// <summary>A body the spec requires: -Body, -InFile or a file field mandatory.</summary>
    public bool BodyRequired { get; set; }
    /// <summary>A JSON content type other than <c>application/json</c>, when the spec takes only that.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ContentType { get; set; }
    public List<QueryParameterConfig> QueryParameters { get; set; } = [];
    /// <summary>A <see cref="OperationBodies.Multipart"/> body's fields: files and plain values.</summary>
    public List<FormFieldConfig> FormFields { get; set; } = [];
    /// <summary>For a JSON-RPC engine: the method sent, when it isn't the one <see cref="Method"/> stands for (FortiManager's exec, clone, move).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? RpcMethod { get; set; }
    /// <summary><see cref="OperationAnswers.File"/> when the answer isn't JSON (an image, a PDF): the cmdlet takes -OutFile. Null: JSON.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Answer { get; set; }
    /// <summary>Whether the answer is a file rather than JSON.</summary>
    [JsonIgnore] public bool AnswersFile => string.Equals(Answer, OperationAnswers.File, StringComparison.OrdinalIgnoreCase);
}

/// <summary>A multipart form field and the cmdlet parameter it becomes: a file's path, or a value.</summary>
public sealed class FormFieldConfig
{
    public required string Name { get; set; }
    public required string Param { get; set; }
    /// <summary>A file: the parameter takes a path.</summary>
    public bool File { get; set; }
    /// <summary>Several files under one name.</summary>
    public bool Multiple { get; set; }
    /// <summary>A value's type: string, bool, int, long or decimal.</summary>
    public string Type { get; set; } = PropertyTypes.String;
    public bool Required { get; set; }
    [JsonPropertyName("_description")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Description { get; set; }
}

/// <summary>What an operation answers with, when it isn't JSON.</summary>
public static class OperationAnswers
{
    /// <summary>Bytes - an image, a PDF, a script: returned as a download, or written to -OutFile.</summary>
    public const string File = "File";
}

/// <summary>How an operation sends its body.</summary>
public static class OperationBodies
{
    /// <summary>No body.</summary>
    public const string None = "None";
    /// <summary>A JSON object, each property a parameter; only the ones given are sent.</summary>
    public const string Properties = "Properties";
    /// <summary>Any JSON - an array, a value, an object the spec doesn't describe - as -Body.</summary>
    public const string Json = "Json";
    /// <summary><c>multipart/form-data</c>: files and fields.</summary>
    public const string Multipart = "Multipart";
    /// <summary>Text as it is - a SQL query, a script - as -Body, sent as <see cref="OperationConfig.ContentType"/> (<c>text/plain</c>).</summary>
    public const string Text = "Text";
    /// <summary>A file's bytes as they are, from -InFile, sent as <see cref="OperationConfig.ContentType"/> (<c>application/octet-stream</c>).</summary>
    public const string Binary = "Binary";
}

/// <summary>A query parameter a spec declares, and the cmdlet parameter it becomes.</summary>
public sealed class QueryParameterConfig
{
    /// <summary>The name on the URL, e.g. <c>pageSize</c>.</summary>
    public required string Name { get; set; }
    /// <summary>The cmdlet parameter, e.g. <c>PageSize</c>.</summary>
    public required string Param { get; set; }
    /// <summary>string, bool, int, long, decimal, array (of strings) or json (an object or array of any shape).</summary>
    public string Type { get; set; } = PropertyTypes.String;
    /// <summary>For an array: one parameter per item, rather than a comma-joined value.</summary>
    public bool Explode { get; set; }
    [JsonPropertyName("_description")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Description { get; set; }
}

public static class QueryStyles
{
    public const string OData = "OData";
    public const string Spec = "Spec";
}

/// <summary>The property types a config may name.</summary>
public static class PropertyTypes
{
    public const string String = "string";
    public const string Bool = "bool";
    public const string Int = "int";
    public const string Long = "long";
    public const string Decimal = "decimal";
    public const string Hashtable = "hashtable";
    public const string Array = "array";
    /// <summary>A query parameter whose value is any JSON: sent compact on a URL, as itself in a JSON-RPC envelope.</summary>
    public const string Json = "json";
}
