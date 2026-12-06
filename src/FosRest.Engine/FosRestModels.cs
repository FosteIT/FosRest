using System.Globalization;
using System.Buffers;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using System.Text.RegularExpressions;

namespace FosRest.Engine;

/// <summary>
/// Turns answers into the typed models generated clients have: <c>client.Incident.GetAsync(id)</c> returns an
/// <c>Incident</c>. An answer that doesn't fit its model is a <see cref="FosRestException"/> naming the model and where it
/// went wrong; the client's <c>...JsonAsync</c> methods return the same answer as JSON, whatever its shape.
/// </summary>
public static partial class FosRestModels
{
    /// <summary>One answer as a model; null for an empty answer.</summary>
    public static T? ToModel<T>(JsonNode? node, JsonTypeInfo<T> typeInfo)
    {
        if (node is null) return default;
        try { return node.Deserialize(typeInfo); }
        catch (JsonException ex) { throw Misfit(typeof(T), ex); }
    }

    /// <summary>One answer, when it comes, as a model.</summary>
    public static async Task<T?> ToModelAsync<T>(Task<JsonNode?> node, JsonTypeInfo<T> typeInfo) =>
        ToModel(await node.ConfigureAwait(false), typeInfo);

    /// <summary>Every item of a list as a model, page by page; null items are skipped.</summary>
    public static async IAsyncEnumerable<T> ToModels<T>(IAsyncEnumerable<JsonNode?> items, JsonTypeInfo<T> typeInfo, [EnumeratorCancellation] CancellationToken ct = default)
    {
        await foreach (var item in items.WithCancellation(ct).ConfigureAwait(false))
        {
            if (ToModel(item, typeInfo) is { } model) yield return model;
        }
    }

    private static FosRestException Misfit(Type type, JsonException ex) =>
        new($"The answer doesn't fit the {type.Name} model{(ex.Path is { Length: > 0 } path ? $" at {path}" : "")}: {StjPosition().Replace(ex.Message, "")} The ...JsonAsync methods return it as JSON.", ex);

    /// <summary>System.Text.Json's own " Path: $.x | LineNumber: 0 | BytePositionInLine: 36." - the path is given already.</summary>
    [GeneratedRegex(@"\s*Path: .*$")] private static partial Regex StjPosition();
}

/// <summary>
/// Date-times as APIs actually send them: ISO 8601, with or without a colon in the offset (TOPdesk's
/// <c>2024-01-02T03:04:05.000+0000</c>), or without an offset (taken as UTC). One that can't be read is null rather than
/// a failed call - the JSON methods still have it as sent.
/// </summary>
public sealed partial class FosRestDateTimeOffsetConverter : JsonConverter<DateTimeOffset?>
{
    public override DateTimeOffset? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.Null) return null;
        if (reader.TokenType == JsonTokenType.Number && reader.TryGetInt64(out var epoch))
            return epoch > 100_000_000_000 ? DateTimeOffset.FromUnixTimeMilliseconds(epoch) : DateTimeOffset.FromUnixTimeSeconds(epoch);
        if (reader.TokenType != JsonTokenType.String)
        {
            reader.Skip();
            return null;
        }
        var text = OffsetRegex().Replace(reader.GetString() ?? "", "$1:$2");
        return DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var value) ? value : null;
    }

    public override void Write(Utf8JsonWriter writer, DateTimeOffset? value, JsonSerializerOptions options)
    {
        if (value is { } v) writer.WriteStringValue(v.ToString("O", CultureInfo.InvariantCulture));
        else writer.WriteNullValue();
    }

    [GeneratedRegex(@"([+-]\d{2})(\d{2})$")] private static partial Regex OffsetRegex();
}

/// <summary>
/// Text as APIs actually send it: a string, or a number, true/false, object or array where the spec promised a string -
/// kept as its JSON text rather than failing the call.
/// </summary>
public sealed class FosRestStringConverter : JsonConverter<string>
{
    public override string? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) => reader.TokenType switch
    {
        JsonTokenType.String => reader.GetString(),
        JsonTokenType.Number => Encoding.UTF8.GetString(reader.HasValueSequence ? reader.ValueSequence.ToArray() : reader.ValueSpan),
        JsonTokenType.True => "true",
        JsonTokenType.False => "false",
        JsonTokenType.StartObject or JsonTokenType.StartArray => JsonNode.Parse(ref reader)?.ToJsonString(),
        _ => null,
    };

    public override void Write(Utf8JsonWriter writer, string value, JsonSerializerOptions options) => writer.WriteStringValue(value);

    public override string ReadAsPropertyName(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) => reader.GetString()!;

    public override void WriteAsPropertyName(Utf8JsonWriter writer, string value, JsonSerializerOptions options) => writer.WritePropertyName(value);
}
