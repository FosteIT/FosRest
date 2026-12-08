using System.Management.Automation;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace FosRest.Engine.PowerShell.Cmdlets;

/// <summary>
/// <para type="synopsis">Converts objects to JSON under the API's names: what a FosRest cmdlet wrote goes back as the API sent it.</para>
/// <para type="description">ConvertTo-Json writes the names objects have, and a module with PascalCase names has CreatedOn where the API
/// has created_on. ConvertTo-FosRestJson writes the API's names for objects a FosRest cmdlet wrote, nested ones included, and dates as
/// ISO 8601; hashtables, Select-Object -Property results and other objects keep the names they have. Several objects from the pipeline
/// are one JSON array.</para>
/// <example><code>Get-FosCloudflareZone | ConvertTo-FosRestJson | Set-Content zones.json</code><para>Saves the zones as Cloudflare sends them.</para></example>
/// </summary>
[Cmdlet(VerbsData.ConvertTo, "FosRestJson")]
[OutputType(typeof(string))]
public sealed class ConvertToFosRestJsonCommand : PSCmdlet
{
    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    private static readonly JsonSerializerOptions Compressed = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    private readonly List<object?> _items = [];

    /// <summary><para type="description">The objects to convert: from the pipeline, or an object or array given.</para></summary>
    [Parameter(Mandatory = true, Position = 0, ValueFromPipeline = true)]
    [AllowNull]
    public object? InputObject { get; set; }

    /// <summary><para type="description">Writes the JSON on one line, without indentation.</para></summary>
    [Parameter] public SwitchParameter Compress { get; set; }

    /// <summary><para type="description">Writes a JSON array even for a single object.</para></summary>
    [Parameter] public SwitchParameter AsArray { get; set; }

    protected override void ProcessRecord() => _items.Add(InputObject);

    protected override void EndProcessing()
    {
        if (_items.Count == 0 && !AsArray) return;
        var node = _items.Count == 1 && !AsArray ? PSJson.ToJsonNode(_items[0]) : new JsonArray(_items.Select(PSJson.ToJsonNode).ToArray());
        WriteObject(node?.ToJsonString(Compress ? Compressed : Indented) ?? "null");
    }
}
