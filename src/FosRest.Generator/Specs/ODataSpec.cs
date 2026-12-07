using System.Text.Json.Nodes;
using System.Xml.Linq;

namespace FosRest.Generator.Specs;

/// <summary>
/// An OData v4 service's <c>$metadata</c> (CSDL) read as the REST API it amounts to, so the REST drafter can draft it -
/// Business Central's API v2.0 and Automation API. Paths come out key-as-segment (<c>/companies/{companyId}/customers/{customerId}</c>),
/// the shape the drafter knows; <see cref="ToODataPath"/> turns the drafted templates back into OData's
/// (<c>/companies({companyId})/customers({customerId})</c>), from the keys and actions recorded in <see cref="Extension"/>.
/// <list type="bullet">
/// <item>An entity set is a resource at the top unless another set's entity type contains it (Business Central's
/// <c>customers</c> is a contained navigation property of <c>company</c>, so it is <c>/companies({id})/customers</c>).</item>
/// <item>Below an entity, its contained collection-valued navigation properties are resources - all of them under a
/// top-level set's type (a company), deeper only a navigation property one entity type has (a sales order's lines),
/// not one shared by many (the dimension set lines and attachments of every document, which have their own set).
/// Single-valued ones (an order's customer) are lookups for <c>$expand</c>, not resources.</item>
/// <item>The Capabilities annotations decide the writes: POST to a list, PATCH and DELETE to an item, unless the entity
/// set says <c>Insertable</c>, <c>Updatable</c> or <c>Deletable</c> false.</item>
/// <item>A bound action is a POST to the item (or list) it is bound to, its segment the action's name
/// (<c>/salesInvoices/{id}/post</c>, sent as <c>Microsoft.NAV.post</c>).</item>
/// </list>
/// An entity with a key of several properties gets a list path only, for now.
/// </summary>
public static class ODataSpec
{
    /// <summary>
    /// On the document: <c>{ "keys": { "customers": [ { "name": "id", "quoted": false } ] }, "actions": { "post": "Microsoft.NAV.post" } }</c> -
    /// what <see cref="ToODataPath"/> needs to write the drafted paths OData's way.
    /// </summary>
    public const string Extension = "x-fosrest-odata";
    /// <summary>On a list's GET: its entity type's name, the resource's singular (<c>countriesRegions</c> is <c>countryRegion</c>).</summary>
    public const string SingularExtension = "x-fosrest-singular";

    private const int MaxDepth = 3;

    /// <summary>A CSDL document (XML with an <c>Edmx</c> root), not OpenAPI.</summary>
    public static bool IsCsdl(string text)
    {
        var trimmed = text.AsSpan().TrimStart().TrimStart('﻿');
        return trimmed.Length > 0 && trimmed[0] == '<' && text.Contains("Edmx", StringComparison.Ordinal);
    }

    public static JsonObject ToSwagger(string xml)
    {
        var model = Model.Read(XDocument.Parse(xml));
        var paths = new JsonObject();
        var keys = new JsonObject();
        var actions = new JsonObject();
        var definitions = new JsonObject();

        // A set is contained when another set's entity type has a contained navigation property of its name.
        var contained = model.Sets.SelectMany(s => model.Type(s.TypeName)?.Navs ?? []).Where(n => n.Contained && n.Collection)
            .Select(n => n.Name).ToHashSet(StringComparer.Ordinal);
        var shared = model.Types.Values.SelectMany(t => t.Navs.Where(n => n.Contained && n.Collection).Select(n => n.Name).Distinct())
            .GroupBy(n => n, StringComparer.Ordinal).Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet(StringComparer.Ordinal);

        void Add(string listPath, List<(string Name, string Type)> placeholders, string segment, EntityType type, Restrictions restrictions, int depth, HashSet<string> visited)
        {
            var definition = Definition(model, type, definitions);
            var list = PathItem(paths, listPath);
            list["get"] = Operation($"Lists {segment}.", listPath, null, placeholders, model, Response(new JsonObject
            {
                ["type"] = "object",
                ["properties"] = new JsonObject { ["value"] = new JsonObject { ["type"] = "array", ["items"] = Ref(definition) } },
            }));
            if (!string.Equals(type.Name, segment, StringComparison.OrdinalIgnoreCase)) list.Obj("get")![SingularExtension] = type.Name;
            if (restrictions.Insertable) list["post"] = Operation($"Creates a {type.Name}.", listPath, Ref(definition), placeholders, model, Response(Ref(definition)), "201");
            AddActions(model, type, true, listPath, placeholders, paths, actions, definitions);

            var key = type.Key(model);
            if (key.Count != 1) return;
            var keyProperty = key[0];
            var param = KeyParam(type, keyProperty.Name, placeholders);
            if (!keys.ContainsKey(segment))
                keys[segment] = new JsonArray(new JsonObject { ["name"] = keyProperty.Name, ["quoted"] = keyProperty.Type == "Edm.String" });

            var itemPath = $"{listPath}/{{{param}}}";
            var itemPlaceholders = placeholders.Append((param, keyProperty.Type)).ToList();
            var item = PathItem(paths, itemPath);
            item["get"] = Operation($"Gets a {type.Name}.", itemPath, null, itemPlaceholders, model, Response(Ref(definition)));
            if (restrictions.Updatable) item["patch"] = Operation($"Updates a {type.Name}.", itemPath, Ref(definition), itemPlaceholders, model, Response(Ref(definition)));
            if (restrictions.Deletable) item["delete"] = Operation($"Deletes a {type.Name}.", itemPath, null, itemPlaceholders, model, new JsonObject { ["204"] = new JsonObject { ["description"] = "Deleted" } });
            AddActions(model, type, false, itemPath, itemPlaceholders, paths, actions, definitions);

            if (depth >= MaxDepth) return;
            foreach (var nav in type.Navs.Where(n => n.Contained && n.Collection))
            {
                if (depth > 0 && shared.Contains(nav.Name)) continue;
                if (model.Type(nav.TypeName) is not { } target || !visited.Add(target.QualifiedName)) continue;
                Add($"{itemPath}/{nav.Name}", itemPlaceholders, nav.Name, target, model.RestrictionsOf(nav, target), depth + 1, visited);
                visited.Remove(target.QualifiedName);
            }
        }

        foreach (var set in model.Sets.Where(s => !contained.Contains(s.Name)))
        {
            if (model.Type(set.TypeName) is not { } type) continue;
            Add("/" + set.Name, [], set.Name, type, set.Restrictions, 0, [type.QualifiedName]);
        }

        return new JsonObject
        {
            ["swagger"] = "2.0",
            ["info"] = new JsonObject { ["title"] = model.ContainerName ?? "OData", ["version"] = "4.0" },
            ["paths"] = paths,
            ["definitions"] = definitions,
            [Extension] = new JsonObject { ["keys"] = keys, ["actions"] = actions },
        };
    }

    /// <summary>
    /// A drafted path template written OData's way: a set or navigation property's key segments in parentheses after it
    /// (<c>/companies/{companyId}/customers</c> → <c>/companies({companyId})/customers</c>, a string key quoted), a bound
    /// action's segment by its qualified name. <paramref name="odata"/> is the documents' <see cref="Extension"/>.
    /// </summary>
    public static string ToODataPath(string template, JsonObject odata)
    {
        var keys = odata.Obj("keys");
        var actions = odata.Obj("actions");
        var segments = template.Split('/');
        var result = new List<string>();
        for (var i = 0; i < segments.Length; i++)
        {
            var segment = segments[i];
            if (segment.Length > 0 && segment[0] != '{' && keys?[segment] is JsonArray { Count: > 0 } key
                && i + key.Count < segments.Length && segments.Skip(i + 1).Take(key.Count).All(IsPlaceholder))
            {
                var values = segments.Skip(i + 1).Take(key.Count).Select((p, k) => key[k].Prop("quoted") is JsonValue q && q.GetValue<bool>() ? $"'{p}'" : p).ToList();
                result.Add(key.Count == 1
                    ? $"{segment}({values[0]})"
                    : $"{segment}({string.Join(',', key.Select((k, j) => $"{k.Str("name")}={values[j]}"))})");
                i += key.Count;
                continue;
            }
            if (i > 0 && actions?.Str(segment) is { } qualified && result.Count > 0 && (result[^1].EndsWith(')') || i == segments.Length - 1)) segment = qualified;
            result.Add(segment);
        }
        return string.Join('/', result);
    }

    private static bool IsPlaceholder(string segment) => segment.Length > 2 && segment[0] == '{' && segment[^1] == '}';

    /// <summary>The placeholder for an entity's key: <c>{customerId}</c> for Business Central's <c>id</c>, else the property's name.</summary>
    private static string KeyParam(EntityType type, string property, IReadOnlyList<(string Name, string Type)> taken)
    {
        var name = string.Equals(property, "id", StringComparison.OrdinalIgnoreCase) ? Camel(type.Name) + "Id" : property;
        if (taken.Any(t => string.Equals(t.Name, name, StringComparison.OrdinalIgnoreCase))) name = Camel(type.Name) + Pascal(property);
        return name;
    }

    private static void AddActions(Model model, EntityType type, bool collection, string path, IReadOnlyList<(string Name, string Type)> placeholders, JsonObject paths, JsonObject actions, JsonObject definitions)
    {
        foreach (var action in model.Actions.Where(a => a.Collection == collection && model.IsA(type, a.BindingType)))
        {
            var actionPath = $"{path}/{action.Name}";
            var item = PathItem(paths, actionPath);
            if (item.ContainsKey("post")) continue;
            JsonObject? body = null;
            if (action.Parameters.Count > 0)
            {
                var properties = new JsonObject();
                foreach (var (name, typeName) in action.Parameters) properties[name] = model.Schema(model.Qualify(typeName), definitions) ?? new JsonObject { ["type"] = "string" };
                body = new JsonObject { ["type"] = "object", ["properties"] = properties };
            }
            item["post"] = Operation($"Runs the {action.Name} action on {(collection ? "the" : "a")} {type.Name}{(collection ? " list" : "")}.", actionPath, body, placeholders, model,
                new JsonObject { ["200"] = new JsonObject { ["description"] = "OK" } });
            actions[action.Name] ??= action.QualifiedName;
        }
    }

    private static JsonObject Operation(string summary, string path, JsonNode? body, IReadOnlyList<(string Name, string Type)> placeholders, Model model, JsonObject responses, string? status = null)
    {
        var parameters = new JsonArray();
        foreach (var (name, type) in placeholders)
        {
            var parameter = new JsonObject { ["name"] = name, ["in"] = "path", ["required"] = true, ["type"] = "string" };
            if (type == "Edm.Guid") parameter["format"] = "uuid";
            parameters.Add(parameter);
        }
        if (body is not null) parameters.Add(new JsonObject { ["name"] = "body", ["in"] = "body", ["required"] = true, ["schema"] = body.DeepClone() });
        if (status is not null && responses["200"] is { } ok) { responses.Remove("200"); responses[status] = ok; }
        return new JsonObject { ["summary"] = summary, ["parameters"] = parameters, ["responses"] = responses };
    }

    private static JsonObject Response(JsonNode schema) => new() { ["200"] = new JsonObject { ["description"] = "OK", ["schema"] = schema } };

    private static JsonObject Ref(string definition) => new() { ["$ref"] = "#/definitions/" + definition };

    private static JsonObject PathItem(JsonObject paths, string path)
    {
        if (paths[path] is JsonObject existing) return existing;
        var created = new JsonObject();
        paths[path] = created;
        return created;
    }

    /// <summary>The entity type's definition name, adding it (and the complex types it uses) to <paramref name="definitions"/> first.</summary>
    private static string Definition(Model model, EntityType type, JsonObject definitions)
    {
        if (definitions.ContainsKey(type.Name)) return type.Name;
        var properties = new JsonObject();
        definitions[type.Name] = new JsonObject { ["type"] = "object", ["properties"] = properties };
        var key = type.Key(model).Select(k => k.Name).ToHashSet(StringComparer.Ordinal);
        foreach (var property in type.AllProperties(model))
        {
            var schema = model.Schema(property.Type, definitions);
            if (schema is null) continue;
            // The server gives a GUID key (Business Central's id); a caller names any other.
            if (key.Contains(property.Name) && property.Type == "Edm.Guid" || property.Computed) schema["readOnly"] = true;
            if (property.Description is { } description) schema["description"] = description;
            properties[property.Name] = schema;
        }
        return type.Name;
    }

    internal static string Camel(string name) => name.Length == 0 ? name : char.ToLowerInvariant(name[0]) + name[1..];
    private static string Pascal(string name) => name.Length == 0 ? name : char.ToUpperInvariant(name[0]) + name[1..];

    private sealed record Property(string Name, string Type, bool Computed, string? Description);
    private sealed record Nav(string Name, string TypeName, bool Collection, bool Contained);
    private sealed record Action(string Name, string QualifiedName, string BindingType, bool Collection, List<(string Name, string Type)> Parameters);
    private sealed record Restrictions(bool Insertable, bool Updatable, bool Deletable)
    {
        public static Restrictions From(IEnumerable<XElement> annotations) => new(
            Allowed(annotations, "InsertRestrictions", "Insertable"),
            Allowed(annotations, "UpdateRestrictions", "Updatable"),
            Allowed(annotations, "DeleteRestrictions", "Deletable"));

        private static bool Allowed(IEnumerable<XElement> annotations, string term, string property)
        {
            foreach (var annotation in annotations)
            {
                if (annotation.Attribute("Term")?.Value is not { } t || !t.EndsWith("." + term, StringComparison.Ordinal)) continue;
                var value = annotation.Descendants().FirstOrDefault(e => e.Name.LocalName == "PropertyValue" && e.Attribute("Property")?.Value == property);
                var text = value?.Attribute("Bool")?.Value ?? value?.Elements().FirstOrDefault(e => e.Name.LocalName == "Bool")?.Value;
                if (text is not null) return !string.Equals(text.Trim(), "false", StringComparison.OrdinalIgnoreCase);
            }
            return true;
        }
    }
    private sealed record EntitySet(string Name, string TypeName, Restrictions Restrictions);

    private sealed class EntityType(string name, string qualifiedName, string? baseType, List<string> key, List<Property> properties, List<Nav> navs)
    {
        public string Name { get; } = name;
        public string QualifiedName { get; } = qualifiedName;
        public string? BaseType { get; } = baseType;
        public List<Nav> Navs { get; } = navs;

        public List<Property> Key(Model model)
        {
            if (key.Count == 0) return BaseType is not null && model.Type(BaseType) is { } parent ? parent.Key(model) : [];
            var all = AllProperties(model);
            return key.Select(k => all.FirstOrDefault(p => p.Name == k) ?? new Property(k, "Edm.String", false, null)).ToList();
        }

        public List<Property> AllProperties(Model model) =>
            (BaseType is not null && model.Type(BaseType) is { } parent ? parent.AllProperties(model) : []).Concat(properties).ToList();
    }

    private sealed class Model
    {
        public Dictionary<string, EntityType> Types { get; } = new(StringComparer.Ordinal);
        private readonly Dictionary<string, string> _aliases = new(StringComparer.Ordinal);
        private readonly Dictionary<string, XElement> _complex = new(StringComparer.Ordinal);
        private readonly Dictionary<string, List<string>> _enums = new(StringComparer.Ordinal);
        public List<EntitySet> Sets { get; } = [];
        public List<Action> Actions { get; } = [];
        public string? ContainerName { get; private set; }

        public static Model Read(XDocument document)
        {
            var model = new Model();
            var schemas = document.Descendants().Where(e => e.Name.LocalName == "Schema").ToList();
            foreach (var schema in schemas)
                if (schema.Attribute("Alias")?.Value is { } alias) model._aliases[alias] = schema.Attribute("Namespace")!.Value;

            // Annotations written apart from their target: <Annotations Target="NS.Container/customers">.
            var external = new Dictionary<string, List<XElement>>(StringComparer.Ordinal);
            foreach (var group in document.Descendants().Where(e => e.Name.LocalName == "Annotations"))
            {
                var target = model.Qualify(group.Attribute("Target")?.Value ?? "");
                if (!external.TryGetValue(target, out var list)) external[target] = list = [];
                list.AddRange(group.Elements().Where(e => e.Name.LocalName == "Annotation"));
            }

            foreach (var schema in schemas)
            {
                var ns = schema.Attribute("Namespace")!.Value;
                foreach (var element in schema.Elements())
                {
                    var name = element.Attribute("Name")?.Value;
                    if (name is null) continue;
                    switch (element.Name.LocalName)
                    {
                        case "EntityType":
                            var key = element.Elements().Where(e => e.Name.LocalName == "Key").SelectMany(k => k.Elements()).Select(r => r.Attribute("Name")!.Value).ToList();
                            var properties = element.Elements().Where(e => e.Name.LocalName == "Property").Select(p => model.ReadProperty(p, $"{ns}.{name}", external)).ToList();
                            var navs = element.Elements().Where(e => e.Name.LocalName == "NavigationProperty").Select(n =>
                            {
                                var type = n.Attribute("Type")!.Value;
                                var collection = type.StartsWith("Collection(", StringComparison.Ordinal);
                                return new Nav(n.Attribute("Name")!.Value, model.Qualify(collection ? type[11..^1] : type), collection, n.Attribute("ContainsTarget")?.Value == "true");
                            }).ToList();
                            var baseType = element.Attribute("BaseType")?.Value is { } b ? model.Qualify(b) : null;
                            model.Types[$"{ns}.{name}"] = new EntityType(name, $"{ns}.{name}", baseType, key, properties, navs);
                            break;
                        case "ComplexType":
                            model._complex[$"{ns}.{name}"] = element;
                            break;
                        case "EnumType":
                            model._enums[$"{ns}.{name}"] = element.Elements().Where(e => e.Name.LocalName == "Member").Select(m => m.Attribute("Name")!.Value).ToList();
                            break;
                        case "Action" when element.Attribute("IsBound")?.Value == "true":
                            var parameters = element.Elements().Where(e => e.Name.LocalName == "Parameter").Select(p => (p.Attribute("Name")!.Value, p.Attribute("Type")!.Value)).ToList();
                            if (parameters.Count == 0) break;
                            var binding = parameters[0].Item2;
                            var onCollection = binding.StartsWith("Collection(", StringComparison.Ordinal);
                            model.Actions.Add(new Action(name, $"{ns}.{name}", model.Qualify(onCollection ? binding[11..^1] : binding), onCollection, parameters.Skip(1).ToList()));
                            break;
                        case "EntityContainer":
                            model.ContainerName ??= name;
                            foreach (var set in element.Elements().Where(e => e.Name.LocalName == "EntitySet"))
                            {
                                var setName = set.Attribute("Name")!.Value;
                                var annotations = set.Elements().Where(e => e.Name.LocalName == "Annotation")
                                    .Concat(external.GetValueOrDefault($"{ns}.{name}/{setName}") ?? []);
                                model.Sets.Add(new EntitySet(setName, model.Qualify(set.Attribute("EntityType")!.Value), Restrictions.From(annotations.ToList())));
                            }
                            break;
                    }
                }
            }
            return model;
        }

        private Property ReadProperty(XElement property, string owner, Dictionary<string, List<XElement>> external)
        {
            var name = property.Attribute("Name")!.Value;
            var annotations = property.Elements().Where(e => e.Name.LocalName == "Annotation").Concat(external.GetValueOrDefault($"{owner}/{name}") ?? []).ToList();
            var computed = annotations.Any(a => a.Attribute("Term")?.Value is { } t && (t.EndsWith(".Computed", StringComparison.Ordinal)
                || t.EndsWith(".Permissions", StringComparison.Ordinal) && (a.Attribute("EnumMember")?.Value ?? a.Value).Contains("Read", StringComparison.Ordinal) && !(a.Attribute("EnumMember")?.Value ?? a.Value).Contains("Write", StringComparison.Ordinal)));
            var description = annotations.FirstOrDefault(a => a.Attribute("Term")?.Value?.EndsWith(".Description", StringComparison.Ordinal) == true)?.Attribute("String")?.Value;
            return new Property(name, Qualify(property.Attribute("Type")!.Value), computed, description);
        }

        /// <summary><c>Alias.Name</c> as <c>Namespace.Name</c>, inside <c>Collection(...)</c> too.</summary>
        public string Qualify(string name)
        {
            if (name.StartsWith("Collection(", StringComparison.Ordinal)) return $"Collection({Qualify(name[11..^1])})";
            var slash = name.IndexOf('/');
            var head = slash < 0 ? name : name[..slash];
            var dot = head.LastIndexOf('.');
            if (dot > 0 && _aliases.TryGetValue(head[..dot], out var ns)) name = ns + name[dot..];
            return name;
        }

        public EntityType? Type(string name) => Types.GetValueOrDefault(Qualify(name));

        public bool IsA(EntityType type, string qualifiedName)
        {
            for (EntityType? t = type; t is not null; t = t.BaseType is null ? null : Type(t.BaseType))
                if (t.QualifiedName == qualifiedName) return true;
            return false;
        }

        /// <summary>
        /// A contained navigation property's writes: those of the entity set of its name (Business Central declares one for
        /// each), else of the one set of its type, else all.
        /// </summary>
        public Restrictions RestrictionsOf(Nav nav, EntityType target) =>
            Sets.FirstOrDefault(s => s.Name == nav.Name)?.Restrictions
            ?? (Sets.Where(s => Qualify(s.TypeName) == target.QualifiedName).ToList() is [var only] ? only.Restrictions : new Restrictions(true, true, true));

        /// <summary>A property type as a JSON schema; null for a stream, which isn't JSON.</summary>
        public JsonObject? Schema(string type, JsonObject definitions)
        {
            if (type.StartsWith("Collection(", StringComparison.Ordinal))
                return Schema(type[11..^1], definitions) is { } items ? new JsonObject { ["type"] = "array", ["items"] = items } : null;
            switch (type)
            {
                case "Edm.Stream": return null;
                case "Edm.String" or "Edm.TimeOfDay" or "Edm.Duration": return new JsonObject { ["type"] = "string" };
                case "Edm.Guid": return new JsonObject { ["type"] = "string", ["format"] = "uuid" };
                case "Edm.Boolean": return new JsonObject { ["type"] = "boolean" };
                case "Edm.Byte" or "Edm.SByte" or "Edm.Int16" or "Edm.Int32": return new JsonObject { ["type"] = "integer", ["format"] = "int32" };
                case "Edm.Int64": return new JsonObject { ["type"] = "integer", ["format"] = "int64" };
                case "Edm.Decimal" or "Edm.Double" or "Edm.Single": return new JsonObject { ["type"] = "number" };
                case "Edm.Date": return new JsonObject { ["type"] = "string", ["format"] = "date" };
                case "Edm.DateTimeOffset": return new JsonObject { ["type"] = "string", ["format"] = "date-time" };
                case "Edm.Binary": return new JsonObject { ["type"] = "string", ["format"] = "byte" };
            }
            if (_enums.TryGetValue(type, out var members))
                return new JsonObject { ["type"] = "string", ["enum"] = new JsonArray(members.Select(m => (JsonNode)JsonValue.Create(m)!).ToArray()) };
            if (_complex.TryGetValue(type, out var complex))
            {
                var name = type[(type.LastIndexOf('.') + 1)..];
                if (!definitions.ContainsKey(name))
                {
                    var properties = new JsonObject();
                    definitions[name] = new JsonObject { ["type"] = "object", ["properties"] = properties };
                    foreach (var p in complex.Elements().Where(e => e.Name.LocalName == "Property"))
                        if (Schema(Qualify(p.Attribute("Type")!.Value), definitions) is { } s) properties[p.Attribute("Name")!.Value] = s;
                }
                return new JsonObject { ["$ref"] = "#/definitions/" + name };
            }
            return new JsonObject { ["type"] = "string" };
        }
    }
}
