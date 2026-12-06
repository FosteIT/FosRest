using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using FosRest.Engine;

namespace FosRest.Engine.Tests;

public class ModelTests
{
    public sealed class Thing
    {
        [JsonPropertyName("name")] public string? Name { get; set; }
        [JsonPropertyName("when")] public DateTimeOffset? When { get; set; }
        [JsonPropertyName("size")] public long? Size { get; set; }
        [JsonPropertyName("child")] public Thing? Child { get; set; }
        [JsonExtensionData] public JsonObject? AdditionalProperties { get; set; }
    }

    // As a generated context sets it up, by reflection here.
    private static readonly JsonTypeInfo<Thing> TypeInfo = (JsonTypeInfo<Thing>)new JsonSerializerOptions
    {
        PropertyNameCaseInsensitive = true,
        NumberHandling = JsonNumberHandling.AllowReadingFromString,
        Converters = { new FosRestDateTimeOffsetConverter(), new FosRestStringConverter() },
        TypeInfoResolver = new DefaultJsonTypeInfoResolver(),
    }.GetTypeInfo(typeof(Thing));

    private static Thing Read(string json) => FosRestModels.ToModel(JsonNode.Parse(json), TypeInfo)!;

    [Theory]
    [InlineData("\"2024-01-02T03:04:05.000+0000\"", "2024-01-02T03:04:05.0000000+00:00")]
    [InlineData("\"2024-01-02T05:04:05+0200\"", "2024-01-02T05:04:05.0000000+02:00")]
    [InlineData("\"2024-01-02T03:04:05Z\"", "2024-01-02T03:04:05.0000000+00:00")]
    [InlineData("\"2024-01-02T03:04:05\"", "2024-01-02T03:04:05.0000000+00:00")]
    [InlineData("1704164645000", "2024-01-02T03:04:05.0000000+00:00")]
    [InlineData("1704164645", "2024-01-02T03:04:05.0000000+00:00")]
    public void Dates_in_the_spellings_apis_use(string json, string expected) =>
        Assert.Equal(expected, Read($$"""{"when":{{json}}}""").When!.Value.ToString("O"));

    [Theory]
    [InlineData("null")]
    [InlineData("\"soon\"")]
    [InlineData("{}")]
    public void A_date_that_cant_be_read_is_null(string json) => Assert.Null(Read($$"""{"when":{{json}}}""").When);

    [Theory]
    [InlineData("\"text\"", "text")]
    [InlineData("12.50", "12.50")]
    [InlineData("true", "true")]
    [InlineData("{\"a\":1}", "{\"a\":1}")]
    [InlineData("null", null)]
    public void Text_is_whatever_json_came_where_the_spec_promised_a_string(string json, string? expected) =>
        Assert.Equal(expected, Read($$"""{"name":{{json}}}""").Name);

    [Fact]
    public void Numbers_may_come_as_strings_names_in_any_case_and_extra_fields_are_kept()
    {
        var thing = Read("""{"SIZE":"42","child":{"name":"c"},"other":[1]}""");
        Assert.Equal(42, thing.Size);
        Assert.Equal("c", thing.Child!.Name);
        Assert.Equal("[1]", thing.AdditionalProperties!["other"]!.ToJsonString());
    }

    [Fact]
    public void An_answer_that_doesnt_fit_names_the_model_and_where()
    {
        var ex = Assert.Throws<FosRestException>(() => Read("""{"child":"not an object"}"""));
        Assert.StartsWith("The answer doesn't fit the Thing model at $.child: ", ex.Message);
        Assert.DoesNotContain("LineNumber", ex.Message);
        Assert.EndsWith("The ...JsonAsync methods return it as JSON.", ex.Message);
        Assert.IsAssignableFrom<JsonException>(ex.InnerException);
    }

    [Fact]
    public async Task Lists_skip_empty_items_and_an_empty_answer_is_null()
    {
        static async IAsyncEnumerable<JsonNode?> Items()
        {
            yield return JsonNode.Parse("""{"name":"a"}""");
            yield return null;
            await Task.Yield();
            yield return JsonNode.Parse("""{"name":"b"}""");
        }
        var names = new List<string?>();
        await foreach (var t in FosRestModels.ToModels(Items(), TypeInfo)) names.Add(t.Name);
        Assert.Equal(["a", "b"], names);
        Assert.Null(await FosRestModels.ToModelAsync(Task.FromResult<JsonNode?>(null), TypeInfo));
    }
}
