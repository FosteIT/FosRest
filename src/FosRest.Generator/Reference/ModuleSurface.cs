using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using FosRest.Generator.Help;

namespace FosRest.Generator.Reference;

/// <summary>A parameter as callers see it: its type, and per parameter set (<c>*</c>: every set) whether it is mandatory.</summary>
public sealed class SurfaceParameter
{
    public string Type { get; set; } = "";
    public SortedDictionary<string, bool> Sets { get; set; } = new(StringComparer.Ordinal);
    public List<string>? ValidValues { get; set; }
}

/// <summary>One cmdlet as callers see it.</summary>
public sealed class SurfaceCmdlet
{
    public string Synopsis { get; set; } = "";
    public SortedDictionary<string, SurfaceParameter> Parameters { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

/// <summary>One typed model of a module's client as .NET callers see it: its properties and their types.</summary>
public sealed class SurfaceModel
{
    public SortedDictionary<string, string> Properties { get; set; } = new(StringComparer.Ordinal);
}

/// <summary>
/// A built module's cmdlets and their parameters - what a caller's script depends on - and its client's typed models -
/// what a .NET caller's code depends on - as <c>reference/&lt;Module&gt;.json</c>
/// in the product's folder. Committed with the product, so the next build is compared with it (<c>fosrest diff</c>) to
/// tell what was added, removed or changed, and so how far the version moves.
/// </summary>
public sealed class ModuleSurface
{
    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        NewLine = "\n",
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        // Synopses keep their quotes and ampersands readable.
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public string Module { get; set; } = "";
    public SortedDictionary<string, SurfaceCmdlet> Cmdlets { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>The client's typed models by class name; null for a client without them (or a file written before models were recorded).</summary>
    public SortedDictionary<string, SurfaceModel>? Models { get; set; }

    public static ModuleSurface From(string module, IEnumerable<MamlHelpWriter.CmdletDoc> cmdlets, SortedDictionary<string, SurfaceModel>? models = null)
    {
        var surface = new ModuleSurface { Module = module, Models = models is { Count: > 0 } ? models : null };
        foreach (var c in cmdlets)
        {
            var cmdlet = new SurfaceCmdlet { Synopsis = c.Synopsis };
            foreach (var p in c.Parameters)
            {
                cmdlet.Parameters[p.Name] = new SurfaceParameter
                {
                    Type = p.Type,
                    Sets = new SortedDictionary<string, bool>(p.Mandatory.ToDictionary(kv => kv.Key, kv => kv.Value), StringComparer.Ordinal),
                    ValidValues = p.ValidValues.Count > 0 ? [.. p.ValidValues] : null,
                };
            }
            surface.Cmdlets[c.Name] = cmdlet;
        }
        return surface;
    }

    public static ModuleSurface Parse(string json) => JsonSerializer.Deserialize<ModuleSurface>(json, Json) ?? new ModuleSurface();

    public static ModuleSurface Load(string path) => Parse(File.ReadAllText(path));

    public string ToJson() => JsonSerializer.Serialize(this, Json) + "\n";
}
