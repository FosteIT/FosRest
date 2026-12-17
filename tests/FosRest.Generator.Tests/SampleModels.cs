using System.Text.Json;

// A client's models, as ModelReader finds them: public classes in a namespace ending in .Models.
namespace FosRest.Generator.Tests.Models;

public sealed class SampleWidget
{
    public string Name { get; set; } = "";
    public int? Count { get; set; }
    public List<SamplePart>? Parts { get; set; }
    public Dictionary<string, JsonElement>? AdditionalProperties { get; set; }
    public DateTimeOffset?[]? Dates { get; set; }
    internal string? Hidden { get; set; }
}

public sealed class SamplePart
{
    public string? Id { get; set; }
}
