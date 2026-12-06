using FosRest.Generator.Model;

namespace FosRest.Generator.Emit;

/// <summary>
/// The client's typed models (<see cref="ModelConfig"/>): a class per model, every property nullable - APIs leave out
/// what the spec lists - with what the spec doesn't in <c>AdditionalProperties</c>; and the source-generated
/// System.Text.Json context that reads them, no reflection, so trimmed and AOT-compiled apps work.
/// </summary>
internal static class ModelEmitter
{
    public static string Model(ModuleModel m, ModelConfig model)
    {
        var w = new CodeWriter();
        w.Line(CodeWriter.Header).Line($"namespace {m.ModelsNamespace};").Line();
        w.Doc(model.Description is { Length: > 0 } d ? Naming.XmlDoc(Markdown.OneLine(d)) : $"{Naming.XmlDoc(model.Name)}, as the {Naming.XmlDoc(m.ModuleName)} API answers with it.");
        w.Open($"public sealed partial class {model.Name}");
        foreach (var p in model.Properties)
        {
            w.Doc($"<c>{Naming.XmlDoc(p.JsonName)}</c>{(p.Description is { Length: > 0 } text ? ": " + Naming.XmlDoc(Markdown.OneLine(text)) : "")}");
            w.Line($"[global::System.Text.Json.Serialization.JsonPropertyName({Naming.Literal(p.JsonName)})]");
            w.Line($"public {CSharpType(m, p.Type)}? {p.Name} {{ get; set; }}").Line();
        }
        w.Doc("What the API sent that the spec doesn't describe.");
        w.Line("[global::System.Text.Json.Serialization.JsonExtensionData]");
        w.Line("public global::System.Text.Json.Nodes.JsonObject? AdditionalProperties { get; set; }");
        w.Close();
        return w.ToString();
    }

    public static string Context(ModuleModel m)
    {
        var w = new CodeWriter();
        w.Line(CodeWriter.Header).Line($"namespace {m.ModelsNamespace};").Line();
        w.Doc($"Reads and writes the {Naming.XmlDoc(m.ModuleName)} models: <c>JsonSerializer.Deserialize(json, {m.JsonContextClass}.Default.IncidentModel)</c>. " +
              "Property names match case-insensitively, numbers may come as strings, and dates with any offset spelling.");
        w.Line("[global::System.Text.Json.Serialization.JsonSourceGenerationOptions(");
        w.Line("    PropertyNameCaseInsensitive = true,");
        w.Line("    NumberHandling = global::System.Text.Json.Serialization.JsonNumberHandling.AllowReadingFromString,");
        w.Line("    DefaultIgnoreCondition = global::System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,");
        w.Line("    Converters = new[] { typeof(global::FosRest.Engine.FosRestDateTimeOffsetConverter), typeof(global::FosRest.Engine.FosRestStringConverter) })]");
        foreach (var model in m.Models)
        {
            w.Line($"[global::System.Text.Json.Serialization.JsonSerializable(typeof({model.Name}), TypeInfoPropertyName = {Naming.Literal(ModuleModel.TypeInfo(model.Name))})]");
            if (m.ListResults.Contains(model.Name))
                w.Line($"[global::System.Text.Json.Serialization.JsonSerializable(typeof(global::System.Collections.Generic.List<{model.Name}>), TypeInfoPropertyName = {Naming.Literal(ModuleModel.ListTypeInfo(model.Name))})]");
        }
        w.Line($"public sealed partial class {m.JsonContextClass} : global::System.Text.Json.Serialization.JsonSerializerContext");
        w.Line("{").Line("}");
        return w.ToString();
    }

    /// <summary>A <see cref="ModelTypes"/> type as C#, without the outer <c>?</c>; list and map values are nullable.</summary>
    internal static string CSharpType(ModuleModel m, string type)
    {
        if (type.StartsWith(ModelTypes.ListPrefix, StringComparison.Ordinal))
            return $"global::System.Collections.Generic.List<{CSharpType(m, type[ModelTypes.ListPrefix.Length..])}?>";
        if (type.StartsWith(ModelTypes.MapPrefix, StringComparison.Ordinal))
            return $"global::System.Collections.Generic.Dictionary<string, {CSharpType(m, type[ModelTypes.MapPrefix.Length..])}?>";
        if (type.StartsWith(ModelTypes.ModelPrefix, StringComparison.Ordinal))
        {
            var name = type[ModelTypes.ModelPrefix.Length..];
            return m.Models.Any(x => x.Name == name) ? $"global::{m.ModelsNamespace}.{name}" : "global::System.Text.Json.Nodes.JsonObject";
        }
        return type switch
        {
            ModelTypes.String => "string",
            ModelTypes.Int => "int",
            ModelTypes.Long => "long",
            ModelTypes.Double => "double",
            ModelTypes.Bool => "bool",
            ModelTypes.DateTime => "global::System.DateTimeOffset",
            ModelTypes.Object => "global::System.Text.Json.Nodes.JsonObject",
            _ => "global::System.Text.Json.Nodes.JsonNode",
        };
    }
}
