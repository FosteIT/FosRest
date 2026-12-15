using System.Text.Json.Nodes;
using FosRest.Generator.Model;
using FosRest.Generator.Specs;

namespace FosRest.Generator.Drafting;

public static partial class SwaggerTopLevel
{
    /// <summary>What <see cref="DraftOperation"/> needs: the spec operation, and the cmdlet name the product gave it.</summary>
    public sealed record OperationRequest
    {
        /// <summary>The path as the spec spells it.</summary>
        public required string Path { get; init; }
        /// <summary>post, put, patch or delete.</summary>
        public required string Method { get; init; }
        public required string Module { get; init; }
        public required string Engine { get; init; }
        public required string Area { get; init; }
        /// <summary>The whole cmdlet noun: <c>TOPdeskIncidentArchive</c>.</summary>
        public required string Noun { get; init; }
        public required string Verb { get; init; }
        public string? ApiVersion { get; init; }
        public IReadOnlyList<string> ServerVariableParams { get; init; } = [];
        public int Server { get; init; }
        public bool ServerPathOnly { get; init; }
        public string Prefix { get; init; } = "Fos";
        public string QueryStyle { get; init; } = QueryStyles.OData;
        public IReadOnlyList<string> HiddenQueryParameters { get; init; } = [];
        /// <summary>Placeholders named after their collections, as for nested resources.</summary>
        public bool Nested { get; init; }
        /// <summary>The placeholder of the item the operation acts on, which keeps a generic name (<c>Id</c>) like a resource's own id. Default: the trailing one.</summary>
        public string? SubjectParam { get; init; }
    }

    /// <summary>
    /// One operation as an operation cmdlet's config: its path parameters, query parameters and body - a JSON object's
    /// properties as parameters, any other JSON as -Body, or multipart files and fields (a body whose parts the spec
    /// doesn't name is one file, <c>file</c>). An answer that isn't JSON is a file: <see cref="OperationAnswers.File"/>.
    /// Text (<c>text/plain</c>) is -Body as it is; any other content type a file's bytes, -InFile. Null, with the reason
    /// logged, for a body a cmdlet can't send: a URL-encoded form.
    /// </summary>
    public static ResourceConfig? DraftOperation(JsonObject document, OperationRequest r, IDraftLog log)
    {
        var method = r.Method.ToLowerInvariant();
        var op = document.Obj("paths").Prop(r.Path).Prop(method) ?? throw new InvalidDataException($"{r.Method.ToUpperInvariant()} {r.Path} not found.");
        var label = $"{r.Method.ToUpperInvariant()} {r.Path}";

        var basePath = BasePath(document, r.ServerVariableParams, r.Server);
        if (r.ServerPathOnly) basePath = PathOnly(basePath);
        var path = r.Path;
        // A JSON-RPC method of its own (clone, move) rode on a path of its own, /{url}/clone; the request goes to the URL.
        var rpcMethod = op.Str(JsonRpcSpec.RpcMethodExtension);
        if (op.Str(JsonRpcSpec.RpcSuffixExtension) is { Length: > 0 } suffix && path.EndsWith(suffix, StringComparison.Ordinal)) path = path[..^suffix.Length];
        var trailing = r.SubjectParam ?? (TrailingParamRegex().Match(path) is { Success: true } t ? t.Groups[1].Value : null);
        if (r.Nested) path = Rename(path, PathShape.ParameterNames(path, trailing));
        foreach (var token in Naming.PathParams(path))
        {
            var pascal = Naming.PascalCase(token);
            if (pascal != token) path = ReplaceToken(path, token, pascal);
        }
        var pathParams = Naming.PathParams(path);

        var operation = new OperationConfig { Verb = r.Verb, Method = method.ToUpperInvariant(), PathTemplate = basePath + path, RpcMethod = rpcMethod };
        if (!ReturnsJson(document, op)) operation.Answer = OperationAnswers.File;
        var properties = new List<PropertyConfig>();
        if (!Body(document, op, operation, properties, label, log)) return null;
        properties = properties.Where(p => !pathParams.Contains(p.Param, StringComparer.OrdinalIgnoreCase)).ToList();
        if (operation.Body == OperationBodies.Properties && properties.Count == 0) operation.Body = OperationBodies.Json;

        if (r.QueryStyle == QueryStyles.Spec)
            operation.QueryParameters = QueryParameters(document, op, pathParams, r.HiddenQueryParameters, r.Noun, log);

        var config = new ResourceConfig
        {
            Module = r.Module, Engine = r.Engine, Area = r.Area, Noun = r.Noun, ApiVersion = r.ApiVersion, Prefix = r.Prefix,
            QueryStyle = r.QueryStyle, Properties = properties, Operation = operation, OptionalPrefix = OptionalPrefix(op, basePath + path, basePath),
            DocsUrl = op.Obj("externalDocs").Str("url") is { Length: > 0 } url ? url : null,
            FixedParameters = FixedParameters(op),
        };
        if (SpecText(op) is { } text) config.Docs = new Dictionary<string, string> { ["Operation"] = text };
        return config;
    }

    /// <summary>The operation's summary and description, the summary left out when the description starts with it.</summary>
    internal static string? SpecText(JsonNode? op)
    {
        var summary = op.Str("summary")?.Trim();
        var description = op.Str("description")?.Trim();
        if (!string.IsNullOrEmpty(summary) && !string.IsNullOrEmpty(description) && description.StartsWith(summary.TrimEnd('.'), StringComparison.OrdinalIgnoreCase))
            summary = null;
        var text = string.Join("\n\n", new[] { summary, description }.Where(s => !string.IsNullOrEmpty(s)));
        return text.Length > 0 ? text : null;
    }

    /// <summary>Fills in the operation's body; false when it is one a cmdlet can't send.</summary>
    private static bool Body(JsonObject document, JsonNode op, OperationConfig operation, List<PropertyConfig> properties, string label, IDraftLog log)
    {
        var parameters = (op.Arr("parameters") ?? []).Select(p => p.Str("$ref") is { } reference ? Json.ResolveRef(document, reference) : p).Where(p => p is not null).ToList();

        // Swagger 2: one in: body parameter, or in: formData ones.
        if (parameters.FirstOrDefault(p => string.Equals(p.Str("in"), "body", StringComparison.OrdinalIgnoreCase)) is { } bodyParam)
        {
            var consumes = (op.Arr("consumes") ?? document.Arr("consumes"))?.Select(c => c.AsString()).OfType<string>().ToList() ?? [];
            if (consumes.Count > 0 && !consumes.Any(IsPlainJson))
            {
                var json = consumes.FirstOrDefault(c => c.Contains("json", StringComparison.OrdinalIgnoreCase));
                if (json is null)
                {
                    operation.BodyRequired = IsTrue(bodyParam.Prop("required"));
                    return Raw(consumes, operation, label, log);
                }
                operation.ContentType = json;
            }
            operation.BodyRequired = IsTrue(bodyParam.Prop("required"));
            JsonBody(document, bodyParam.Prop("schema"), operation, properties, log);
            return true;
        }
        var formData = parameters.Where(p => string.Equals(p.Str("in"), "formData", StringComparison.OrdinalIgnoreCase)).ToList();
        if (formData.Count > 0)
        {
            var consumes = (op.Arr("consumes") ?? document.Arr("consumes"))?.Select(c => c.AsString()).OfType<string>().ToList() ?? [];
            if (!formData.Any(p => p.Str("type") == "file") && consumes.Count > 0 && !consumes.Contains("multipart/form-data", StringComparer.OrdinalIgnoreCase))
            {
                log.Warn($"{label}: takes a URL-encoded form - no cmdlet.");
                return false;
            }
            operation.Body = OperationBodies.Multipart;
            foreach (var p in formData)
            {
                if (p.Str("name") is not { Length: > 0 } name) continue;
                var isFile = p.Str("type") == "file";
                operation.FormFields.Add(new FormFieldConfig
                {
                    Name = name, Param = Naming.PascalCase(name), File = isFile, Type = FieldType(p.Str("type")), Required = IsTrue(p.Prop("required")), Description = p.Str("description"),
                });
            }
            operation.BodyRequired = operation.FormFields.Any(f => f.Required);
            return true;
        }

        // OpenAPI 3: requestBody, perhaps a $ref to components/requestBodies.
        var requestBody = op.Prop("requestBody");
        if (requestBody.Str("$ref") is { } bodyRef) requestBody = Json.ResolveRef(document, bodyRef);
        if (requestBody.Obj("content") is not { Count: > 0 } content) return true;
        operation.BodyRequired = IsTrue(requestBody.Prop("required"));

        var types = content.Select(kv => kv.Key).ToList();
        var chosen = types.FirstOrDefault(IsPlainJson) ?? types.FirstOrDefault(t => t.Contains("json", StringComparison.OrdinalIgnoreCase));
        if (chosen is not null)
        {
            if (!IsPlainJson(chosen)) operation.ContentType = chosen;
            JsonBody(document, content[chosen].Prop("schema"), operation, properties, log);
            return true;
        }
        if (types.FirstOrDefault(t => t.StartsWith("multipart/form-data", StringComparison.OrdinalIgnoreCase)) is { } multipart)
        {
            var schema = content[multipart].Prop("schema");
            if (schema.Str("$ref") is { } schemaRef) schema = Json.ResolveRef(document, schemaRef);
            operation.Body = OperationBodies.Multipart;
            if (schema.Obj("properties") is not { Count: > 0 } parts)
            {
                // Parts the spec doesn't name (no schema, or the body a binary string): one file, by the usual name.
                operation.FormFields.Add(new FormFieldConfig
                {
                    Name = "file", Param = "File", File = true, Required = operation.BodyRequired, Description = schema.Str("description") ?? requestBody.Str("description"),
                });
                return true;
            }
            var required = schema.Arr("required")?.Select(n => n.AsString()).OfType<string>().ToHashSet(StringComparer.Ordinal) ?? [];
            foreach (var (name, part) in parts)
            {
                var isArray = part.SchemaType() == "array";
                var item = isArray ? part.Prop("items") : part;
                var isFile = item.Str("format") is "binary" or "base64";
                operation.FormFields.Add(new FormFieldConfig
                {
                    Name = name, Param = Naming.PascalCase(name), File = isFile, Multiple = isArray && isFile, Type = FieldType(part.SchemaType()),
                    Required = required.Contains(name), Description = part.Str("description"),
                });
            }
            return true;
        }
        return Raw(types, operation, label, log);
    }

    /// <summary>
    /// A body that is neither JSON nor multipart: text as it is (<c>text/*</c>) or a file's bytes (anything else but a
    /// URL-encoded form, which no cmdlet sends).
    /// </summary>
    private static bool Raw(IReadOnlyList<string> types, OperationConfig operation, string label, IDraftLog log)
    {
        if (types.FirstOrDefault(t => t.StartsWith("text/", StringComparison.OrdinalIgnoreCase)) is { } text)
        {
            (operation.Body, operation.ContentType) = (OperationBodies.Text, text);
            return true;
        }
        if (types.FirstOrDefault(t => !t.StartsWith("application/x-www-form-urlencoded", StringComparison.OrdinalIgnoreCase)) is { } bytes)
        {
            (operation.Body, operation.ContentType) = (OperationBodies.Binary, bytes.StartsWith("*/*", StringComparison.Ordinal) ? "application/octet-stream" : bytes);
            return true;
        }
        log.Warn($"{label}: takes {string.Join(", ", types)} - no cmdlet.");
        return false;
    }

    /// <summary>A JSON body: an object's properties as parameters, anything else as -Body.</summary>
    private static void JsonBody(JsonObject document, JsonNode? schema, OperationConfig operation, List<PropertyConfig> properties, IDraftLog log)
    {
        operation.Body = OperationBodies.Json;
        string? name = null;
        if (schema.Str("$ref") is { } reference)
        {
            name = reference.Split('/')[^1];
            schema = Json.ResolveRef(document, reference);
        }
        if (schema is null || schema.SchemaType() == "array" || schema.Obj("properties") is not { Count: > 0 }) return;
        properties.AddRange(Properties(document, schema, name, log));
        operation.Body = OperationBodies.Properties;
    }

    /// <summary>A form field's value type; objects and arrays go as text.</summary>
    private static string FieldType(string? type) => type switch
    {
        "boolean" => PropertyTypes.Bool,
        "integer" => PropertyTypes.Long,
        "number" => PropertyTypes.Decimal,
        _ => PropertyTypes.String,
    };

    /// <summary>application/json, with or without parameters, or */* - what a JSON body is sent as by default.</summary>
    private static bool IsPlainJson(string contentType) =>
        contentType.StartsWith("*/*", StringComparison.Ordinal) || contentType.Split(';')[0].Trim().Equals("application/json", StringComparison.OrdinalIgnoreCase);
}
