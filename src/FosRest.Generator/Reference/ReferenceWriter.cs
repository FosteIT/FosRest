using System.Text;
using System.Text.RegularExpressions;
using FosRest.Generator.Help;
using FosRest.Generator.Products;

namespace FosRest.Generator.Reference;

/// <summary>
/// <c>fosrest docs</c>: a product's cmdlet reference, written from its built modules, so the docs say what the modules do
/// after every build:
/// <list type="bullet">
/// <item><c>reference/&lt;Module&gt;.md</c>: each cmdlet's synopsis, syntax and parameters;</item>
/// <item><c>reference/&lt;Module&gt;.json</c>: the cmdlets and parameters callers depend on (<see cref="ModuleSurface"/>), for <c>fosrest diff</c>;</item>
/// <item><c>reference/coverage.md</c>: every API operation and the cmdlet that sends it;</item>
/// <item>the README's part between <c>&lt;!-- fosrest:reference --&gt;</c> and <c>&lt;!-- /fosrest:reference --&gt;</c>:
/// the modules, how much of the API they cover, and the specs they were built from.</item>
/// </list>
/// </summary>
public static partial class ReferenceWriter
{
    public const string Begin = "<!-- fosrest:reference -->";
    public const string End = "<!-- /fosrest:reference -->";

    public sealed record ModuleDocs(string Module, IReadOnlyList<MamlHelpWriter.CmdletDoc> Cmdlets, SortedDictionary<string, SurfaceModel>? Models = null);

    /// <summary>
    /// Every module of a build (<paramref name="buildDir"/>/modules) with cmdlets of its own, read from its PowerShell
    /// assembly, and its client's typed models.
    /// </summary>
    public static List<ModuleDocs> ReadBuild(string buildDir, IReadOnlyCollection<string>? only = null)
    {
        var modulesDir = Path.Combine(buildDir, "modules");
        if (!Directory.Exists(modulesDir)) throw new DirectoryNotFoundException($"No modules in '{modulesDir}' - build first.");
        var engine = Path.Combine(modulesDir, "FosRest.Engine");
        var result = new List<ModuleDocs>();
        foreach (var dir in Directory.GetDirectories(modulesDir).Order(StringComparer.OrdinalIgnoreCase))
        {
            var module = Path.GetFileName(dir);
            if (module == "FosRest.Engine" || only is not null && !only.Contains(module, StringComparer.OrdinalIgnoreCase)) continue;
            var assembly = Path.Combine(dir, module + ".PowerShell.dll");
            if (!File.Exists(assembly)) continue;
            result.Add(new ModuleDocs(module, MamlHelpWriter.Read(assembly, [engine]), ModelReader.ReadModule(dir, [engine])));
        }
        return result;
    }

    /// <summary>
    /// Writes each module's .md and .json into <paramref name="referenceDir"/>, and the coverage report beside them. With
    /// <paramref name="complete"/> (every module was built), a module no longer built loses its files.
    /// </summary>
    public static void Write(string referenceDir, IReadOnlyList<ModuleDocs> modules, string? coverageFile, bool complete)
    {
        Directory.CreateDirectory(referenceDir);
        foreach (var m in modules)
        {
            File.WriteAllText(Path.Combine(referenceDir, m.Module + ".md"), Markdown(m));
            File.WriteAllText(Path.Combine(referenceDir, m.Module + ".json"), ModuleSurface.From(m.Module, m.Cmdlets, m.Models).ToJson());
        }
        if (coverageFile is not null && File.Exists(coverageFile))
            File.WriteAllText(Path.Combine(referenceDir, "coverage.md"), File.ReadAllText(coverageFile).ReplaceLineEndings("\n"));
        if (!complete) return;
        var built = modules.Select(m => m.Module).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var file in Directory.GetFiles(referenceDir, "*.json").Concat(Directory.GetFiles(referenceDir, "*.md")))
        {
            var name = Path.GetFileNameWithoutExtension(file);
            if (name != "coverage" && !built.Contains(name)) File.Delete(file);
        }
    }

    /// <summary>A module's reference page: a table of its cmdlets, then each one's synopsis, syntax and parameters.</summary>
    public static string Markdown(ModuleDocs m)
    {
        var w = new StringBuilder();
        w.AppendLine($"# {m.Module}").AppendLine();
        w.AppendLine($"{m.Cmdlets.Count} cmdlet(s). Written by `fosrest docs` from the built module; it is written again on every build, so don't edit it.").AppendLine();
        w.AppendLine("| Cmdlet | Synopsis |").AppendLine("|---|---|");
        foreach (var c in m.Cmdlets) w.AppendLine($"| [{c.Name}](#{c.Name.ToLowerInvariant()}) | {Cell(c.Synopsis)} |");
        foreach (var c in m.Cmdlets)
        {
            w.AppendLine().AppendLine($"## {c.Name}").AppendLine();
            if (c.Synopsis.Length > 0) w.AppendLine(c.Synopsis).AppendLine();
            w.AppendLine("```powershell");
            foreach (var set in c.Sets.Count > 0 ? c.Sets : ["*"]) w.AppendLine(Syntax(c, set));
            w.AppendLine("```");
            var parameters = c.Parameters.Where(p => p.Name is not ("WhatIf" or "Confirm")).ToList();
            if (parameters.Count > 0)
            {
                w.AppendLine().AppendLine("| Parameter | Type | Description |").AppendLine("|---|---|---|");
                foreach (var p in parameters)
                {
                    var values = p.ValidValues.Count > 0 ? $" One of: {string.Join(", ", p.ValidValues)}." : "";
                    w.AppendLine($"| -{p.Name} | {Cell(p.Type)} | {Cell(FirstSentence(p.Description ?? ""))}{Cell(values)} |");
                }
            }
            foreach (var link in c.Links) w.AppendLine().AppendLine($"[Online documentation]({link})");
        }
        // The same bytes from a build on Linux as on Windows.
        return w.ToString().ReplaceLineEndings("\n");
    }

    private static string Syntax(MamlHelpWriter.CmdletDoc c, string set)
    {
        var parts = new List<string> { c.Name };
        foreach (var p in c.Parameters)
        {
            if (!p.Mandatory.TryGetValue(set, out var mandatory) && !p.Mandatory.TryGetValue("*", out mandatory)) continue;
            var value = p.Type == "SwitchParameter" ? "" : $" <{p.Type}>";
            parts.Add(mandatory ? $"-{p.Name}{value}" : $"[-{p.Name}{value}]");
        }
        parts.Add("[<CommonParameters>]");
        return string.Join(' ', parts);
    }

    /// <summary>
    /// Replaces the README's part between <see cref="Begin"/> and <see cref="End"/>; a README without them is left as it
    /// is. Returns whether it changed.
    /// </summary>
    public static bool UpdateReadme(string readme, IReadOnlyList<(string Module, int Cmdlets)> modules, string referenceLink, string? coverageFile, SpecLock? specs)
    {
        if (!File.Exists(readme)) return false;
        var text = File.ReadAllText(readme);
        var begin = text.IndexOf(Begin, StringComparison.Ordinal);
        var end = text.IndexOf(End, StringComparison.Ordinal);
        if (begin < 0 || end < begin) return false;

        var nl = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        var w = new StringBuilder();
        w.Append(Begin).Append(nl);
        w.Append("| Module | Cmdlets |").Append(nl).Append("|---|---|").Append(nl);
        foreach (var m in modules) w.Append($"| [{m.Module}]({referenceLink}/{m.Module}.md) | {N(m.Cmdlets)} |").Append(nl);
        w.Append(nl);
        if (coverageFile is not null && File.Exists(coverageFile) && CoverageRegex().Match(File.ReadAllText(coverageFile)) is { Success: true } coverage)
            w.Append($"{N(int.Parse(coverage.Groups[1].Value))} of {N(int.Parse(coverage.Groups[2].Value))} API operations have a cmdlet ([which]({referenceLink}/coverage.md)).");
        if (specs is { Specs.Count: > 0 })
        {
            w.Append(specs.Specs.Count <= 20
                ? $" Built from {string.Join(", ", specs.Specs.Select(s => $"{Path.GetFileNameWithoutExtension(s.File)}{(s.Version is null ? "" : $" {s.Version}")}"))}."
                : $" Built from {N(specs.Specs.Count)} spec files{(specs.AzureSpecsCommit is { } commit ? $" of azure-rest-api-specs {commit[..Math.Min(12, commit.Length)]}" : "")}.");
        }
        w.Append(nl).Append(End);

        var updated = text[..begin] + w + text[(end + End.Length)..];
        if (updated == text) return false;
        File.WriteAllText(readme, updated);
        return true;
    }

    // The same on every machine: 1,168, not 1.168 on a Danish one.
    private static string N(int n) => n.ToString("N0", System.Globalization.CultureInfo.InvariantCulture);

    private static string Cell(string s) => s.Replace("|", "\\|").Replace("\r", " ").Replace("\n", " ");

    private static string FirstSentence(string text)
    {
        var end = text.IndexOf(". ", StringComparison.Ordinal);
        return end < 0 ? text : text[..(end + 1)];
    }

    [GeneratedRegex(@"(\d+) of (\d+) operations have a cmdlet")]
    private static partial Regex CoverageRegex();
}
