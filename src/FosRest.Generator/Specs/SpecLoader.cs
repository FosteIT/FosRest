using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using YamlDotNet.Core;
using YamlDotNet.Core.Events;

namespace FosRest.Generator.Specs;

/// <summary>
/// Reads an OpenAPI/Swagger document, JSON or YAML, into one JSON tree, keeping key order (discovery depends on
/// document order, as the PowerShell generator's did).
/// </summary>
public static class SpecLoader
{
    private static readonly JsonDocumentOptions JsonOptions = new() { MaxDepth = 1024, AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip };

    public static JsonObject Load(string path)
    {
        var text = File.ReadAllText(path);
        if (ODataSpec.IsCsdl(text)) return ODataSpec.ToSwagger(text);
        var trimmed = text.AsSpan().TrimStart();
        var node = trimmed.Length > 0 && trimmed[0] == '{' ? ParseJson(text) : ParseYaml(text);
        var document = node as JsonObject ?? throw new InvalidDataException($"'{path}' is not an OpenAPI/Swagger document (its root is not an object).");
        RepairParameterLists(document);
        return document;
    }

    /// <summary>
    /// Parameter lists written as an object keyed "0", "1", ... (Fortinet's FortiOS specs, an array serialized after an
    /// element was removed) become the array they were meant to be, and a parameter listed twice is read once.
    /// </summary>
    internal static void RepairParameterLists(JsonObject document)
    {
        if (document["paths"] is not JsonObject paths) return;
        foreach (var (_, item) in paths)
        {
            if (item is not JsonObject pathItem) continue;
            Repair(pathItem);
            foreach (var (_, operation) in pathItem)
                if (operation is JsonObject op) Repair(op);
        }

        static void Repair(JsonObject owner)
        {
            if (owner["parameters"] is JsonObject numbered && numbered.Count > 0)
            {
                var indexed = new List<(int Index, JsonNode? Value)>();
                foreach (var (key, value) in numbered)
                {
                    if (!int.TryParse(key, NumberStyles.None, CultureInfo.InvariantCulture, out var index)) return;
                    indexed.Add((index, value));
                }
                numbered.Clear();
                owner["parameters"] = new JsonArray([.. indexed.OrderBy(p => p.Index).Select(p => p.Value)]);
            }

            // The same parameter listed again (FortiOS's filter, scope, ...): the first stands.
            if (owner["parameters"] is not JsonArray list) return;
            var seen = new HashSet<(string?, string?)>();
            for (var i = 0; i < list.Count; i++)
            {
                if (list[i] is not JsonObject p || p["name"] is not JsonValue name || p["in"] is not JsonValue location) continue;
                if (!seen.Add((name.ToString(), location.ToString()))) list.RemoveAt(i--);
            }
        }
    }

    public static JsonNode? ParseJson(string text) => JsonNode.Parse(text, documentOptions: JsonOptions);

    /// <summary>YAML into JSON: plain scalars become booleans, numbers and null as YAML 1.2 core schema reads them; quoted ones stay strings.</summary>
    public static JsonNode? ParseYaml(string text)
    {
        var parser = new Parser(new StringReader(text));
        parser.Consume<StreamStart>();
        if (parser.Accept<StreamEnd>(out _)) return null;
        parser.Consume<DocumentStart>();
        var anchors = new Dictionary<string, JsonNode?>();
        var root = ReadNode(parser, anchors);
        return root;
    }

    private static JsonNode? ReadNode(IParser parser, Dictionary<string, JsonNode?> anchors)
    {
        if (parser.TryConsume<AnchorAlias>(out var alias))
            return anchors.TryGetValue(alias.Value.Value, out var target) ? target?.DeepClone() : throw new YamlException($"Unknown alias *{alias.Value}.");

        if (parser.TryConsume<Scalar>(out var scalar))
        {
            var value = ToValue(scalar);
            if (!scalar.Anchor.IsEmpty) anchors[scalar.Anchor.Value] = value;
            return value;
        }

        if (parser.TryConsume<SequenceStart>(out var seqStart))
        {
            var array = new JsonArray();
            while (!parser.TryConsume<SequenceEnd>(out _)) array.Add(ReadNode(parser, anchors));
            if (!seqStart.Anchor.IsEmpty) anchors[seqStart.Anchor.Value] = array;
            return array;
        }

        if (parser.TryConsume<MappingStart>(out var mapStart))
        {
            var obj = new JsonObject();
            while (!parser.TryConsume<MappingEnd>(out _))
            {
                var key = parser.Consume<Scalar>().Value;
                var value = ReadNode(parser, anchors);
                if (key == "<<" && value is JsonObject merge)
                {
                    foreach (var (k, v) in merge) obj.TryAdd(k, v?.DeepClone());
                    continue;
                }
                // A repeated key keeps the last value, as most YAML readers do.
                obj[key] = value;
            }
            if (!mapStart.Anchor.IsEmpty) anchors[mapStart.Anchor.Value] = obj;
            return obj;
        }

        throw new YamlException($"Unexpected YAML event {parser.Current?.GetType().Name}.");
    }

    private static JsonNode? ToValue(Scalar scalar)
    {
        var s = scalar.Value;
        if (scalar.Style is not ScalarStyle.Plain) return JsonValue.Create(s);
        switch (s)
        {
            case "" or "~" or "null" or "Null" or "NULL": return null;
            case "true" or "True" or "TRUE": return JsonValue.Create(true);
            case "false" or "False" or "FALSE": return JsonValue.Create(false);
        }
        if (IsInteger(s) && long.TryParse(s, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var l)) return JsonValue.Create(l);
        if (IsFloat(s) && double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var d)) return JsonValue.Create(d);
        return JsonValue.Create(s);
    }

    private static bool IsInteger(string s)
    {
        var i = s.Length > 0 && (s[0] == '-' || s[0] == '+') ? 1 : 0;
        if (i >= s.Length) return false;
        for (; i < s.Length; i++) if (!char.IsAsciiDigit(s[i])) return false;
        return true;
    }

    private static bool IsFloat(string s)
    {
        var digits = false;
        foreach (var c in s)
        {
            if (char.IsAsciiDigit(c)) digits = true;
            else if (c is not ('.' or 'e' or 'E' or '-' or '+')) return false;
        }
        return digits && (s.Contains('.') || s.Contains('e') || s.Contains('E'));
    }
}
