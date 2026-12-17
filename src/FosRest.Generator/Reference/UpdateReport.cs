using System.Text;
using System.Text.RegularExpressions;
using FosRest.Generator.Products;

namespace FosRest.Generator.Reference;

/// <summary>
/// What an API update changed, for its pull request (<c>fosrest diff --markdown</c>): a title, and a body with the specs
/// that changed, what changed for callers - breaking first - and the coverage before and after.
/// </summary>
public static partial class UpdateReport
{
    /// <summary><c>coverage.md</c>'s count, and its operations without a cmdlet.</summary>
    public sealed record Coverage(int Sent, int Total, IReadOnlyList<CoverageRow> Missing);

    public sealed record CoverageRow(string Spec, string Method, string Path, string Why);

    /// <summary>A product's <c>coverage.md</c> read back; null when there is none or it isn't one.</summary>
    public static Coverage? ParseCoverage(string? markdown)
    {
        if (markdown is null || CoverageRegex().Match(markdown) is not { Success: true } summary) return null;
        var missing = new List<CoverageRow>();
        var spec = "";
        foreach (var line in markdown.ReplaceLineEndings("\n").Split('\n'))
        {
            if (line.StartsWith("## ", StringComparison.Ordinal)) { spec = line[3..].Trim(); continue; }
            if (!line.StartsWith("| ", StringComparison.Ordinal)) continue;
            // | Method | `Path` | Status | Cmdlet | Why |, with | in a cell written \|.
            var cells = UnescapedBarRegex().Split(line.Trim().Trim('|')).Select(c => c.Trim().Replace("\\|", "|")).ToArray();
            if (cells.Length < 5 || cells[2] != "Missing") continue;
            missing.Add(new CoverageRow(spec, cells[0], cells[1].Trim('`'), cells[4]));
        }
        return new Coverage(int.Parse(summary.Groups[1].Value), int.Parse(summary.Groups[2].Value), missing);
    }

    /// <summary>
    /// <c>TOPdesk API update: change 1.42.0 -&gt; 1.43.0 (minor, 0.2.0)</c>: the specs that changed (by name, up to three),
    /// how far the version moves, and to what.
    /// </summary>
    public static string Title(string product, IReadOnlyList<SpecChange> specs, Bump bump, string version)
    {
        var what = specs.Count switch
        {
            0 => "no spec changes",
            <= 3 => string.Join(", ", specs.Select(Short)),
            _ => $"{specs.Count} API specs",
        };
        return $"{product} API update: {what} ({bump.ToString().ToLowerInvariant()}, {version})";

        static string Short(SpecChange s)
        {
            var name = System.IO.Path.GetFileNameWithoutExtension(s.File);
            return s.Kind switch
            {
                "added" => $"{name} added",
                "removed" => $"{name} removed",
                _ when s.From != s.To => $"{name} {s.From ?? "?"} -> {s.To ?? "?"}",
                _ => $"{name} changed",
            };
        }
    }

    /// <summary>The pull request's body.</summary>
    public static string Body(string product, string from, string to, Bump bump, IReadOnlyList<SpecChange> specs,
        IReadOnlyList<SurfaceChange> changes, Coverage? before, Coverage? after, bool modelsCompared)
    {
        var w = new StringBuilder();
        var breaking = changes.Count(c => c.Bump == Bump.Major);
        w.Append($"{product}'s API specs changed. Built and tested again, this moves the version from **{from}** to **{to}** ({bump.ToString().ToLowerInvariant()})");
        w.Append(breaking > 0 ? $": **{N(breaking)} breaking change(s)** - scripts or code that use them may stop working.\n\n" : ".\n\n");

        if (specs.Count > 0)
        {
            w.Append("### API specs\n\n| Spec | | Was | Now |\n|---|---|---|---|\n");
            foreach (var s in specs.Take(100)) w.Append($"| `{Cell(s.File)}` | {s.Kind} | {Cell(s.From ?? "")} | {Cell(s.To ?? "")} |\n");
            if (specs.Count > 100) w.Append($"| ... and {N(specs.Count - 100)} more | | | |\n");
            w.Append('\n');
        }

        void Section(string title, Bump level, int max)
        {
            var list = changes.Where(c => c.Bump == level).ToList();
            if (list.Count == 0) return;
            var cmdlets = list.Count(c => c.Model is null);
            w.Append($"### {title} ({N(cmdlets)} cmdlet, {N(list.Count - cmdlets)} model)\n\n");
            foreach (var c in list.OrderBy(c => c.Model is null ? 0 : 1).Take(max)) w.Append($"- {c.Text}\n");
            if (list.Count > max) w.Append($"- ... and {N(list.Count - max)} more: see the changes to `reference/`\n");
            w.Append('\n');
        }
        Section("Breaking", Bump.Major, 200);
        Section("New", Bump.Minor, 100);
        Section("Changed", Bump.Patch, 50);
        if (changes.Count == 0) w.Append("No cmdlet or model changed: only the specs.\n\n");
        if (!modelsCompared) w.Append("The models aren't compared this time: the reference had no record of them yet.\n\n");

        if (after is not null)
        {
            w.Append("### Coverage\n\n");
            w.Append(before is null
                ? $"{N(after.Sent)} of {N(after.Total)} operations have a cmdlet.\n"
                : $"{N(after.Sent)} of {N(after.Total)} operations have a cmdlet (was {N(before.Sent)} of {N(before.Total)}).\n");
            var known = (before?.Missing ?? []).Select(Key).ToHashSet(StringComparer.Ordinal);
            var gone = after.Missing.Where(m => !known.Contains(Key(m))).ToList();
            if (gone.Count > 0)
            {
                w.Append("\nNew operations without a cmdlet:\n\n");
                foreach (var m in gone.Take(50)) w.Append($"- `{m.Method} {Cell(m.Path)}` ({Cell(m.Spec)}): {m.Why}\n");
                if (gone.Count > 50) w.Append($"- ... and {N(gone.Count - 50)} more: see `reference/coverage.md`\n");
            }
            w.Append('\n');
        }
        return w.ToString();

        static string Key(CoverageRow r) => $"{r.Spec} {r.Method} {r.Path}";
    }

    private static string N(int n) => n.ToString("N0", System.Globalization.CultureInfo.InvariantCulture);

    private static string Cell(string s) => s.Replace("|", "\\|").Replace("\r", " ").Replace("\n", " ");

    [GeneratedRegex(@"(\d+) of (\d+) operations have a cmdlet")]
    private static partial Regex CoverageRegex();

    [GeneratedRegex(@"(?<!\\)\|")]
    private static partial Regex UnescapedBarRegex();
}
