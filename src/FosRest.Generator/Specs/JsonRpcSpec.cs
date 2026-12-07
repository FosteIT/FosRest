using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace FosRest.Generator.Specs;

/// <summary>
/// A path whose placeholder may be left out, the request then going to another path: FortiManager's
/// <c>/pm/config/adom/{adom}/obj/...</c> without an ADOM is <c>/pm/config/global/obj/...</c>, the global database.
/// </summary>
public sealed class OptionalPathPrefix
{
    /// <summary>The prefix with its placeholder, e.g. <c>/pm/config/adom/{adom}</c>.</summary>
    public required string Prefix { get; init; }
    /// <summary>What it is without the placeholder, e.g. <c>/pm/config/global</c>.</summary>
    public required string Without { get; init; }
}

/// <summary>
/// A JSON-RPC API described as Swagger (Fortinet's FortiManager and FortiAnalyzer, <c>x-service-type: json-rpc</c>) read as
/// the REST API it amounts to, so the REST drafter can draft it. Each spec path is a URL and a method,
/// <c>/pm/config/adom/{adom}/obj/firewall/address (get)</c>, every one a POST of an envelope
/// <c>{ method, params: [ { url, data, ... } ], session, id }</c>. The engine sends REST-shaped requests back as those
/// envelopes (<see cref="FosRest.Engine.JsonRpcConfig"/>), so:
/// <list type="bullet">
/// <item>get, add, set, update and delete become GET, POST, PUT, PATCH and DELETE on the URL;</item>
/// <item>exec becomes a POST on the URL (an action, named by it), or on <c>{url}/exec</c> if the URL also has add;</item>
/// <item>any other method (clone, move, unset) becomes a POST on <c>{url}/{method}</c>, named by the method;</item>
/// <item>set, update and delete of a whole table whose entries have their own URL are left out: the entries' own are the
/// cmdlets, and a table-wide one is a bulk write a caller can send with Invoke-...Request.</item>
/// </list>
/// the method the engine sends rides along as <see cref="RpcMethodExtension"/> wherever it isn't the one the HTTP method
/// stands for. <c>params[0].data</c> is the request body (an add's array of one, the one); the other params fields
/// (fields, filter, option, range, ...) are query parameters, sent back as params fields; <c>result[0].data</c> is the
/// response.
/// </summary>
public static partial class JsonRpcSpec
{
    /// <summary>On an operation: the JSON-RPC method the engine sends, when it isn't the HTTP method's.</summary>
    public const string RpcMethodExtension = "x-fosrest-rpc-method";
    /// <summary>On a query parameter: its value is JSON (an array or object), not text.</summary>
    public const string JsonParameterExtension = "x-fosrest-json";
    /// <summary>On an operation: the path segment added to name a method (<c>/clone</c>), not part of the URL sent.</summary>
    public const string RpcSuffixExtension = "x-fosrest-rpc-suffix";
    /// <summary>On an operation: the <see cref="OptionalPathPrefix"/> its path starts with.</summary>
    public const string OptionalPrefixExtension = "x-fosrest-optional-prefix";
    /// <summary>
    /// On an add: the property an entry is keyed by (Fortinet's <c>mkey.&lt;definition&gt;</c>), when the caller names it -
    /// not a <c>sequence</c>, a number the server gives.
    /// </summary>
    public const string KeyExtension = "x-fosrest-key";
    /// <summary>On an operation: the params fields it always sends, the spec requiring each with a single value (FortiAnalyzer's <c>apiver: 3</c>).</summary>
    public const string FixedExtension = "x-fosrest-fixed";

    /// <summary>The JSON-RPC methods the HTTP methods stand for.</summary>
    public static readonly IReadOnlyDictionary<string, string> HttpMethods = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["get"] = "get", ["add"] = "post", ["set"] = "put", ["update"] = "patch", ["delete"] = "delete",
    };

    public static bool IsJsonRpc(JsonObject document) =>
        string.Equals(document.Str("x-service-type"), "json-rpc", StringComparison.OrdinalIgnoreCase);

    [GeneratedRegex(@"^(?<url>.*?)\s*\((?<method>[A-Za-z_-]+)\)\s*$")]
    private static partial Regex PathMethod();

    [GeneratedRegex(@"^(?<table>.+)/\{[^/{}]+\}$")]
    private static partial Regex TrailingPlaceholder();

    [GeneratedRegex(@"\{([^/{}]+)\}")]
    private static partial Regex Placeholder();

    /// <summary>
    /// The URL an operation sends: the first value its <c>url</c> field's <c>enum</c> allows that is <paramref name="path"/>
    /// with segment pairs added, <c>/adom/&lt;adom-name&gt;</c> - its placeholders the path's, the added ones named after
    /// the segment before them (<c>{adom}</c>), and the rest of the path after it if the value stops short. Otherwise the
    /// path: FortiManager's specs have no such enum.
    /// </summary>
    internal static string RealUrl(JsonObject document, JsonObject operation, string path)
    {
        foreach (var p in operation.Arr("parameters") ?? [])
        {
            if (!string.Equals(p.Str("in"), "body", StringComparison.OrdinalIgnoreCase)) continue;
            var url = Resolve(document, Resolve(document, Resolve(document, Resolve(document, p.Prop("schema")).Obj("properties").Prop("params")).Prop("items")).Obj("properties").Prop("url"));
            foreach (var value in url.Arr("enum") ?? [])
            {
                if (value.AsString() is { } candidate && Match(path, candidate) is { } matched) return matched;
            }
        }
        return path;

        static bool IsPlaceholder(string segment) => segment.Length > 2 && (segment[0] == '{' && segment[^1] == '}' || segment[0] == '<' && segment[^1] == '>');
        static string? Match(string path, string candidate)
        {
            var spec = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
            var real = candidate.Split('/', StringSplitOptions.RemoveEmptyEntries);
            var result = new List<string>();
            int i = 0, j = 0, added = 0;
            while (i < real.Length)
            {
                if (j < spec.Length && (spec[j] == real[i] || IsPlaceholder(spec[j]) && IsPlaceholder(real[i]))) { result.Add(spec[j]); i++; j++; }
                else if (i + 1 < real.Length && !IsPlaceholder(real[i]) && IsPlaceholder(real[i + 1]) && real[i + 1][1..^1].StartsWith(real[i], StringComparison.Ordinal))
                {
                    result.Add(real[i]);
                    result.Add("{" + real[i] + "}");
                    i += 2;
                    added++;
                }
                else return null;
            }
            // The enum may stop short of the path (FortiAnalyzer's mitre-attack-matrix/technique/{techid} names only
            // .../mitre-attack-matrix): with the pair added, the rest of the path follows.
            return j == spec.Length || added > 0 ? "/" + string.Join('/', result.Concat(spec.Skip(j))) : null;
        }
    }

    /// <summary>The document as REST. <paramref name="optionalPrefixes"/> fold a path into its twin under the prefix.</summary>
    public static JsonObject ToRest(JsonObject document, IReadOnlyList<OptionalPathPrefix>? optionalPrefixes = null)
    {
        var byUrl = new Dictionary<string, List<(string Method, JsonObject Operation)>>(StringComparer.Ordinal);
        var urls = new List<string>();
        foreach (var (key, item) in document.Obj("paths") ?? [])
        {
            var match = PathMethod().Match(key);
            if (!match.Success || item.Obj("post") is not { } operation) continue;
            // The spec's path, or the URL its url field allows when that is the path with more to it (FortiAnalyzer's
            // /logview/logsearch is /logview/adom/<adom-name>/logsearch).
            var url = RealUrl(document, operation, match.Groups["url"].Value);
            if (!byUrl.TryGetValue(url, out var methods)) { byUrl[url] = methods = []; urls.Add(url); }
            methods.Add((match.Groups["method"].Value.ToLowerInvariant(), operation));
        }

        var paths = new JsonObject();
        JsonObject PathItem(string path)
        {
            if (paths[path] is JsonObject existing) return existing;
            var created = new JsonObject();
            paths[path] = created;
            return created;
        }

        // A table: a URL with entries below it, /obj/firewall/address beside /obj/firewall/address/{address}.
        var tables = urls.Select(u => TrailingPlaceholder().Match(u)).Where(m => m.Success).Select(m => m.Groups["table"].Value).ToHashSet(StringComparer.Ordinal);

        foreach (var url in urls)
        {
            var methods = byUrl[url];
            var hasAdd = methods.Any(m => m.Method == "add");
            foreach (var (method, operation) in methods)
            {
                if (method is "set" or "update" or "delete" && tables.Contains(url)) continue;
                string path, verb;
                if (HttpMethods.TryGetValue(method, out var http)) (path, verb) = (url, http);
                else if (method is "exec" or "execute" && !hasAdd) (path, verb) = (url, "post");
                else (path, verb) = ($"{url.TrimEnd('/')}/{method}", "post");

                var rest = Operation(document, operation, method, verb, url);
                if (!HttpMethods.ContainsKey(method)) rest[RpcMethodExtension] = method;
                if (path != url) rest[RpcSuffixExtension] = path[url.TrimEnd('/').Length..];
                var item = PathItem(path);
                if (item.ContainsKey(verb)) continue;
                item[verb] = rest;
            }
        }

        var result = new JsonObject { ["swagger"] = "2.0" };
        foreach (var (key, value) in document)
        {
            // basePath is the JSON-RPC endpoint (/jsonrpc), the engine's to add: the paths are the URLs.
            if (key is "paths" or "swagger" or "x-service-type" or "basePath" or "host" or "schemes") continue;
            result[key] = value?.DeepClone();
        }
        result["paths"] = paths;
        if (optionalPrefixes is { Count: > 0 }) Fold([result], optionalPrefixes);
        return result;
    }

    /// <summary>
    /// Across <paramref name="documents"/> (a source's spec files, as <see cref="ToRest"/> made them): a path under (or at)
    /// an <see cref="OptionalPathPrefix.Without"/> whose twin under its <see cref="OptionalPathPrefix.Prefix"/> exists in any
    /// of them is left out; the twin's operations are marked, so its placeholder is optional and its absence means the other
    /// path. Prefixes apply in order, and a twin already folded keeps the first: FortiManager's <c>/dvmdb/global/revision</c>
    /// before <c>/dvmdb/revision</c>.
    /// </summary>
    public static void Fold(IReadOnlyList<JsonObject> documents, IReadOnlyList<OptionalPathPrefix> optionalPrefixes)
    {
        var all = documents.Select(d => d.Obj("paths")).Where(p => p is not null).Select(p => p!).ToList();
        var byPath = new Dictionary<string, JsonObject>(StringComparer.Ordinal);
        foreach (var paths in all)
            foreach (var (path, item) in paths)
                if (item is JsonObject o) byPath.TryAdd(path, o);

        foreach (var optional in optionalPrefixes)
        {
            var without = optional.Without.TrimEnd('/');
            var prefix = optional.Prefix.TrimEnd('/');
            foreach (var paths in all)
            {
                foreach (var path in paths.Select(p => p.Key).Where(p => p == without || p.StartsWith(without + "/", StringComparison.Ordinal)).ToList())
                {
                    if (!byPath.TryGetValue(prefix + path[without.Length..], out var twin)
                        || twin.Any(o => o.Value is JsonObject op && op.ContainsKey(OptionalPrefixExtension))) continue;
                    paths.Remove(path);
                    byPath.Remove(path);
                    foreach (var (_, operation) in twin)
                    {
                        if (operation is JsonObject op)
                            op[OptionalPrefixExtension] = new JsonObject { ["prefix"] = prefix, ["without"] = without };
                    }
                }
            }
        }
    }

    /// <summary>One REST operation from a JSON-RPC one: its path parameters, params fields as query parameters, data as body and response.</summary>
    private static JsonObject Operation(JsonObject document, JsonObject operation, string method, string verb, string url)
    {
        var rest = new JsonObject();
        foreach (var name in new[] { "summary", "description", "tags", "externalDocs", "deprecated" })
        {
            if (operation[name] is { } value) rest[name] = value.DeepClone();
        }

        var parameters = new JsonArray();
        JsonNode? data = null;
        foreach (var p in operation.Arr("parameters") ?? [])
        {
            if (p is not JsonObject parameter) continue;
            if (string.Equals(parameter.Str("in"), "path", StringComparison.OrdinalIgnoreCase))
            {
                parameters.Add(parameter.DeepClone());
                continue;
            }
            if (!string.Equals(parameter.Str("in"), "body", StringComparison.OrdinalIgnoreCase)) continue;

            var item = Resolve(document, Resolve(document, Resolve(document, parameter.Prop("schema")).Obj("properties").Prop("params")).Prop("items"));
            var required = item.Arr("required")?.Select(n => n.AsString()).OfType<string>().ToHashSet(StringComparer.Ordinal) ?? [];
            foreach (var (name, field) in item.Obj("properties") ?? [])
            {
                if (name == "url") continue;
                if (name == "data") { data = field; continue; }
                // Required, and only one value allowed: sent as it is, not asked for.
                if (required.Contains(name) && Resolve(document, field).Prop("enum") is JsonArray { Count: 1 } only)
                {
                    if (rest[FixedExtension] is not JsonObject fixedFields) rest[FixedExtension] = fixedFields = [];
                    fixedFields[name] = only[0]?.DeepClone();
                    continue;
                }
                parameters.Add(QueryParameter(document, name, field));
            }
        }

        if (data is not null && verb != "get")
        {
            var schema = data.DeepClone();
            // An add takes an array of objects to create; the cmdlets create one.
            if (method == "add" && Resolve(document, data) is { } resolved && resolved.SchemaType() == "array" && resolved.Prop("items") is { } items)
            {
                schema = items.DeepClone();
                if (Key(document, items) is { } key) rest[KeyExtension] = key;
            }
            parameters.Add(new JsonObject { ["name"] = "body", ["in"] = "body", ["required"] = true, ["schema"] = schema });
        }
        // A placeholder the URL has beyond the spec path's (FortiAnalyzer's ADOM) is a path parameter too.
        foreach (Match m in Placeholder().Matches(url))
        {
            var name = m.Groups[1].Value;
            if (!parameters.Any(p => p.Str("in") == "path" && p.Str("name") == name))
                parameters.Insert(0, new JsonObject { ["name"] = name, ["in"] = "path", ["required"] = true, ["type"] = "string" });
        }
        rest["parameters"] = parameters;

        var response = new JsonObject { ["description"] = "OK" };
        var responseSchema = operation.Obj("responses").Obj("200").Prop("schema");
        var result = Resolve(document, Resolve(document, Resolve(document, responseSchema).Obj("properties").Prop("result")).Prop("items"));
        if (result.Obj("properties").Prop("data") is { } responseData) response["schema"] = responseData.DeepClone();
        rest["responses"] = new JsonObject { ["200"] = response };
        return rest;
    }

    /// <summary>The property named by <c>mkey.&lt;definition&gt;</c> for a <c>$ref</c> to the definition, unless the server numbers it.</summary>
    private static string? Key(JsonObject document, JsonNode schema)
    {
        const string prefix = "#/definitions/";
        if (schema.Str("$ref") is not { } reference || !reference.StartsWith(prefix, StringComparison.Ordinal)) return null;
        var key = document.Obj("definitions").Obj("mkey." + reference[prefix.Length..]).Obj("properties");
        if (key is not { Count: 1 }) return null;
        var (name, property) = key.First();
        return property.Str("format") == "sequence" ? null : name;
    }

    /// <summary>A params field as a query parameter: a scalar as its type, anything else as JSON.</summary>
    private static JsonObject QueryParameter(JsonObject document, string name, JsonNode? field)
    {
        var schema = Resolve(document, field);
        var parameter = new JsonObject { ["name"] = name, ["in"] = "query" };
        if (schema.Str("description") is { Length: > 0 } description) parameter["description"] = description;
        switch (schema.SchemaType())
        {
            case "integer" or "number" or "boolean" or "string":
                parameter["type"] = schema.SchemaType();
                if (schema.Str("format") is { } format && format != "string") parameter["format"] = format;
                if (schema.Prop("enum") is JsonArray values) parameter["enum"] = values.DeepClone();
                break;
            default:
                parameter["type"] = "string";
                parameter[JsonParameterExtension] = true;
                break;
        }
        return parameter;
    }

    private static JsonNode? Resolve(JsonObject document, JsonNode? schema)
    {
        for (var depth = 0; depth < 16 && schema.Str("$ref") is { } reference; depth++)
            schema = Json.ResolveRef(document, reference);
        return schema;
    }
}
