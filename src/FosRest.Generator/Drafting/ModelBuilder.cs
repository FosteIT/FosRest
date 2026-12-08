using System.Text.Json.Nodes;
using FosRest.Generator.Model;
using FosRest.Generator.Specs;

namespace FosRest.Generator.Drafting;

/// <summary>
/// Typed models for one module, from the schemas of the answers its client returns. Each <c>$ref</c>'d object schema is
/// a model named after its definition, an inline one is named after where it sits (<c>Incident</c> + <c>caller</c> →
/// <c>IncidentCaller</c>); <c>allOf</c> is flattened into one class, and so are the objects of a <c>oneOf</c>/<c>anyOf</c>
/// (every property of every alternative, nullable as all are; one the alternatives type differently is JSON), while a
/// union with anything but objects in it stays JSON. The same name in several spec files is one model when the shapes
/// agree, else each is prefixed with its service.
/// </summary>
/// <remarks>Types are <see cref="ModelTypes"/> strings naming models by an internal id until <see cref="Finish"/>.</remarks>
public sealed class ModelBuilder
{
    private const int MaxDepth = 40;
    private readonly IReadOnlyList<string> _itemsPaths;
    private readonly IReadOnlyList<string> _resultPath;
    private readonly List<Draft> _drafts = [];
    private readonly Dictionary<string, string> _byRef = new(StringComparer.Ordinal);
    private readonly Dictionary<JsonNode, Draft> _byNode = new(ReferenceEqualityComparer.Instance);

    /// <param name="itemsPaths">The engine's envelope properties (<c>value</c>, <c>dataSet</c>): a list's items are in the first one there is.</param>
    /// <param name="resultPath">The engine's single-response envelope (<c>result</c>): a get's resource is there when the schema has it.</param>
    public ModelBuilder(IReadOnlyList<string> itemsPaths, IReadOnlyList<string>? resultPath = null) => (_itemsPaths, _resultPath) = (itemsPaths, resultPath ?? []);

    private sealed class Draft
    {
        public required int Id { get; init; }
        public required string Name { get; init; }
        public required string Service { get; init; }
        public string? Description { get; init; }
        public List<(string JsonName, string Type, string? Description)> Properties { get; } = [];
        public string Key => "#" + Id;
    }

    private sealed record Spec(JsonObject Document, string Label, string Service);

    /// <summary>
    /// The model an operation answers with - <c>model:X</c>, or <c>list:model:X</c> for an array of them - or null when it
    /// declares no schema or answers with something that isn't one (a string, a map).
    /// </summary>
    /// <param name="label">The spec file, telling apart same-named definitions of different files.</param>
    /// <param name="service">Prefixes the model's name when another file has a different model of the same name.</param>
    /// <param name="name">The name of an inline schema: <c>Incident</c>.</param>
    /// <param name="listItem">A list: the type of one item - the array's, or that of the array in the engine's envelope.</param>
    public string? ResponseType(JsonObject document, string label, string service, JsonNode? operation, string name, bool listItem = false)
    {
        var spec = new Spec(document, label, service);
        var schema = ResponseSchema(document, operation);
        if (schema is null) return null;
        if (listItem)
        {
            var resolved = Resolve(document, schema);
            if (resolved.SchemaType() == "array") schema = resolved.Prop("items");
            else if (_itemsPaths.Select(p => Property(document, resolved, p)).FirstOrDefault(p => Resolve(document, p).SchemaType() == "array") is { } envelope)
                schema = Resolve(document, envelope).Prop("items");
        }
        else if (_resultPath.Count > 0)
        {
            // { success, errors, result: {...} }: the engine returns the result, so the model is its.
            var inner = schema;
            foreach (var segment in _resultPath) inner = inner is null ? null : Property(document, Resolve(document, inner), segment);
            if (inner is not null) schema = inner;
        }
        var type = TypeOf(spec, schema, name, 0);
        return ModelTypes.ModelName(type) is not null ? type : null;
    }

    /// <summary>
    /// The models with their final names, and a rewrite of the types <see cref="ResponseType"/> returned to those names.
    /// Models with the same name and shape are merged; names still shared are prefixed with their service, then numbered.
    /// </summary>
    /// <param name="reserved">Names a model can't have, e.g. the serializer context's.</param>
    public (List<ModelConfig> Models, Func<string, string> Rename) Finish(IEnumerable<string> reserved)
    {
        // Same name and shape: one model. Repeated until nothing merges, so parents of merged children merge too.
        var rep = _drafts.ToDictionary(d => d.Key, d => d.Key, StringComparer.Ordinal);
        string Rep(string key) => rep[key] == key ? key : rep[key] = Rep(rep[key]);
        var byKey = _drafts.ToDictionary(d => d.Key, StringComparer.Ordinal);
        for (var changed = true; changed;)
        {
            changed = false;
            var seen = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var d in _drafts.Where(d => Rep(d.Key) == d.Key))
            {
                var signature = d.Name.ToLowerInvariant() + "\n" + string.Join("\n", d.Properties.Select(p => p.JsonName + " " + ModelTypes.Rename(p.Type, Rep)));
                if (seen.TryGetValue(signature, out var first)) { rep[d.Key] = first; changed = true; }
                else seen[signature] = d.Key;
            }
        }

        var kept = _drafts.Where(d => Rep(d.Key) == d.Key).ToList();
        var taken = new HashSet<string>(reserved, StringComparer.OrdinalIgnoreCase);
        var names = new Dictionary<string, string>(StringComparer.Ordinal);
        var groups = kept.GroupBy(d => d.Name, StringComparer.OrdinalIgnoreCase).ToList();
        foreach (var g in groups.Where(g => g.Count() == 1 && !taken.Contains(g.Key)))
        {
            names[g.First().Key] = g.First().Name;
            taken.Add(g.First().Name);
        }
        foreach (var d in groups.Where(g => !names.ContainsKey(g.First().Key)).SelectMany(g => g))
        {
            var name = d.Name.StartsWith(d.Service, StringComparison.OrdinalIgnoreCase) ? d.Name : d.Service + d.Name;
            var unique = name;
            for (var n = 2; taken.Contains(unique); n++) unique = name + n;
            names[d.Key] = unique;
            taken.Add(unique);
        }

        string RenameKey(string key) => names[Rep(key)];
        string Rename(string type) => ModelTypes.Rename(type, RenameKey);
        var models = kept.Select(d => new ModelConfig
        {
            Name = names[d.Key],
            Description = d.Description,
            Properties = Properties(names[d.Key], d.Properties.Select(p => (p.JsonName, Rename(p.Type), p.Description))),
        }).OrderBy(m => m.Name, StringComparer.Ordinal).ToList();
        return (models, Rename);
    }

    /// <summary>C# property names: PascalCase, unique, never the class's own name; JSON names that differ only in case keep the first.</summary>
    private static List<ModelPropertyConfig> Properties(string className, IEnumerable<(string JsonName, string Type, string? Description)> properties)
    {
        var result = new List<ModelPropertyConfig>();
        var jsonNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var names = new HashSet<string>(StringComparer.Ordinal) { className, "AdditionalProperties" };
        foreach (var (jsonName, type, description) in properties)
        {
            if (!jsonNames.Add(jsonName)) continue;
            var name = Naming.Identifier(Naming.PascalCase(jsonName));
            if (name == "_" || name.StartsWith('_')) name = "Value" + name.TrimStart('_');
            if (char.IsLower(name[0])) name = char.ToUpperInvariant(name[0]) + name[1..];
            if (names.Contains(name)) name += "Value";
            var unique = name;
            for (var n = 2; !names.Add(unique); n++) unique = name + n;
            result.Add(new ModelPropertyConfig { JsonName = jsonName, Name = unique, Type = type, Description = description });
        }
        return result;
    }

    /// <summary>The schema of the first success answer: 200, then 201, 206, then any other 2xx.</summary>
    internal static JsonNode? ResponseSchema(JsonObject document, JsonNode? operation)
    {
        if (operation.Obj("responses") is not { } responses) return null;
        var codes = responses.Select(r => r.Key).Where(k => k.StartsWith('2'))
            .OrderBy(k => k switch { "200" => 0, "201" => 1, "206" => 2, _ => 3 }).ThenBy(k => k, StringComparer.Ordinal);
        foreach (var code in codes)
        {
            var response = responses[code];
            if (response.Str("$ref") is { } reference) response = Json.ResolveRef(document, reference);
            if (response.Prop("schema") is { } swagger) return swagger;
            if (response.Obj("content") is { Count: > 0 } content)
            {
                var media = content.FirstOrDefault(kv => kv.Key.Split(';')[0].Trim().Equals("application/json", StringComparison.OrdinalIgnoreCase));
                if (media.Key is null) media = content.FirstOrDefault(kv => kv.Key.Contains("json", StringComparison.OrdinalIgnoreCase));
                if (media.Key is null) media = content.FirstOrDefault(kv => kv.Key.StartsWith("*/*", StringComparison.Ordinal));
                if (media.Key is not null && media.Value.Prop("schema") is { } schema) return schema;
            }
        }
        return null;
    }

    private string TypeOf(Spec spec, JsonNode? schema, string name, int depth)
    {
        if (schema is not JsonObject || depth > MaxDepth) return ModelTypes.Json;

        if (schema.Str("$ref") is { } reference)
        {
            var key = spec.Label + "|" + reference;
            if (_byRef.TryGetValue(key, out var known)) return known;
            var resolved = Json.ResolveRef(spec.Document, reference);
            if (resolved is not JsonObject) return _byRef[key] = ModelTypes.Json;
            var refName = ModelName(reference.Split('/')[^1]);
            if (IsModel(spec.Document, resolved))
            {
                var draft = NewDraft(refName, spec, resolved);
                _byRef[key] = ModelTypes.Model(draft.Key);
                Fill(spec, draft, resolved, depth);
                return ModelTypes.Model(draft.Key);
            }
            _byRef[key] = ModelTypes.Json; // a reference back to itself, as JSON
            return _byRef[key] = TypeOf(spec, resolved, refName, depth + 1);
        }

        if (schema.Arr("allOf") is { Count: 1 } single && schema.Obj("properties") is not { Count: > 0 })
            return TypeOf(spec, single[0], name, depth + 1);
        if ((schema.Arr("oneOf") ?? schema.Arr("anyOf")) is { } alternatives)
        {
            var real = alternatives.Where(a => a.SchemaType() != "null").ToList();
            if (real.Count == 1) return TypeOf(spec, real[0], name, depth + 1);
            // Objects of several shapes (a DNS record of each record type): one class of them all, below.
            if (!IsModel(spec.Document, schema)) return ModelTypes.Json;
        }
        if (IsModel(spec.Document, schema))
        {
            if (_byNode.TryGetValue(schema, out var known)) return ModelTypes.Model(known.Key);
            var draft = NewDraft(name, spec, schema);
            _byNode[schema] = draft;
            Fill(spec, draft, schema, depth);
            return ModelTypes.Model(draft.Key);
        }

        return schema.SchemaType() switch
        {
            "array" => ModelTypes.ListPrefix + TypeOf(spec, schema.Prop("items"), Naming.Singular(name, english: true), depth + 1),
            "object" => schema.Prop("additionalProperties") is JsonObject values
                ? ModelTypes.MapPrefix + TypeOf(spec, values, name + "Value", depth + 1)
                : ModelTypes.Object,
            "string" => schema.Str("format") is "date-time" ? ModelTypes.DateTime : ModelTypes.String,
            "integer" => schema.Str("format") is "int32" ? ModelTypes.Int : ModelTypes.Long,
            "number" => ModelTypes.Double,
            "boolean" => ModelTypes.Bool,
            _ => ModelTypes.Json,
        };
    }

    /// <summary>
    /// An object with properties of its own or from <c>allOf</c> - or one of several shapes (<c>oneOf</c>/<c>anyOf</c> of
    /// objects alone), whose class has the properties of them all: an answer is one of them, so it has some of those.
    /// </summary>
    private static bool IsModel(JsonObject document, JsonNode schema, int depth = 0)
    {
        if (schema.Obj("properties") is { Count: > 0 } || schema.Arr("allOf") is { Count: > 1 }) return true;
        if (depth > 8 || (schema.Arr("oneOf") ?? schema.Arr("anyOf")) is not { } alternatives) return false;
        var real = alternatives.Where(a => a.SchemaType() != "null").ToList();
        return real.Count > 1 && real.All(a => Resolve(document, a) is { } resolved && IsModel(document, resolved, depth + 1));
    }

    private Draft NewDraft(string name, Spec spec, JsonNode schema)
    {
        var draft = new Draft { Id = _drafts.Count, Name = name, Service = Naming.Identifier(Naming.PascalCase(spec.Service)), Description = schema.Str("description") ?? schema.Str("title") };
        _drafts.Add(draft);
        return draft;
    }

    private void Fill(Spec spec, Draft draft, JsonNode schema, int depth)
    {
        var properties = new List<(string Name, JsonNode? Schema)>();
        Collect(spec.Document, schema, properties, new HashSet<JsonNode>(ReferenceEqualityComparer.Instance));
        foreach (var (name, propertySchema) in properties)
        {
            var type = TypeOf(spec, propertySchema, draft.Name + Naming.Identifier(Naming.PascalCase(name)), depth + 1);
            var description = propertySchema.Str("description") ?? (propertySchema.Str("$ref") is { } r ? Json.ResolveRef(spec.Document, r).Str("description") : null);
            draft.Properties.Add((name, type, description));
        }
    }

    /// <summary>
    /// A schema's properties with those of its <c>allOf</c> parts first; a later one of the same name replaces an earlier
    /// one. Then those of each <c>oneOf</c>/<c>anyOf</c> alternative not there yet - an answer is one of them - where a
    /// name that is an object in each is the union of those objects, and one the alternatives give other different
    /// types is JSON (a null schema).
    /// </summary>
    private static void Collect(JsonObject document, JsonNode? schema, List<(string Name, JsonNode? Schema)> properties, HashSet<JsonNode> visited)
    {
        schema = Resolve(document, schema);
        if (schema is null || !visited.Add(schema)) return;
        foreach (var part in schema.Arr("allOf") ?? []) Collect(document, part, properties, visited);
        foreach (var (name, propertySchema) in schema.Obj("properties") ?? [])
        {
            var at = properties.FindIndex(p => p.Name == name);
            if (at >= 0) properties[at] = (name, propertySchema);
            else properties.Add((name, propertySchema));
        }
        foreach (var alternative in schema.Arr("oneOf") ?? schema.Arr("anyOf") ?? [])
        {
            var own = new List<(string Name, JsonNode? Schema)>();
            Collect(document, alternative, own, visited);
            foreach (var (name, propertySchema) in own)
            {
                var at = properties.FindIndex(p => p.Name == name);
                if (at < 0) properties.Add((name, propertySchema));
                else if (properties[at].Schema is not { } known || ReferenceEquals(Resolve(document, known), Resolve(document, propertySchema))) continue;
                // An object in each (an SRV record's data, a CAA record's): one class of both, as the record is one.
                else if (Resolve(document, known) is { } a && IsModel(document, a) && Resolve(document, propertySchema) is { } b && IsModel(document, b))
                {
                    // Thirteen record types, thirteen objects: one union of them, not unions nested thirteen deep.
                    if (known[MergedUnion] is not null) known["anyOf"]!.AsArray().Add(propertySchema!.DeepClone());
                    else properties[at] = (name, new JsonObject { [MergedUnion] = true, ["anyOf"] = new JsonArray(known.DeepClone(), propertySchema!.DeepClone()) });
                }
                else if (Shape(document, known) != Shape(document, propertySchema)) properties[at] = (name, null);
            }
        }
    }

    /// <summary>Marks a union <see cref="Collect"/> made of the alternatives' objects, which more of them join.</summary>
    private const string MergedUnion = "x-fosrest-merged";

    /// <summary>What a property holds, to tell whether two alternatives agree: the definition it names, else its JSON type.</summary>
    private static string Shape(JsonObject document, JsonNode? schema)
    {
        if (schema.Str("$ref") is { } reference) return reference;
        var resolved = Resolve(document, schema);
        return resolved.SchemaType() switch
        {
            "array" => "array of " + Shape(document, resolved.Prop("items")),
            var type => $"{type}/{resolved.Str("format")}",
        };
    }

    /// <summary>A property's schema, its own or from an <c>allOf</c> part (Cloudflare's envelopes are <c>allOf</c> a common response).</summary>
    private static JsonNode? Property(JsonObject document, JsonNode? schema, string name)
    {
        var properties = new List<(string Name, JsonNode? Schema)>();
        Collect(document, schema, properties, new HashSet<JsonNode>(ReferenceEqualityComparer.Instance));
        return properties.FindLast(p => p.Name == name).Schema;
    }

    private static JsonNode? Resolve(JsonObject document, JsonNode? schema)
    {
        for (var i = 0; i < 8 && schema.Str("$ref") is { } reference; i++) schema = Json.ResolveRef(document, reference);
        return schema;
    }

    /// <summary>A definition's name as a class name: <c>incident_response</c> → <c>IncidentResponse</c>, <c>Page«Asset»</c> → <c>PageAsset</c>.</summary>
    internal static string ModelName(string definition)
    {
        var name = Naming.Identifier(Naming.PascalCase(definition));
        if (name.StartsWith('_')) name = "Model" + name.TrimStart('_');
        return char.IsLower(name[0]) ? char.ToUpperInvariant(name[0]) + name[1..] : name;
    }
}
