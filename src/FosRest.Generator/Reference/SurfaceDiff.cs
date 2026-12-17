using System.Text;
using System.Text.RegularExpressions;
using FosRest.Generator.Products;

namespace FosRest.Generator.Reference;

/// <summary>How far a change moves the version: a script that worked may break (Major), can do more (Minor), or neither (Patch).</summary>
public enum Bump { None, Patch, Minor, Major }

/// <summary>One difference between two builds' cmdlets, or (<see cref="Model"/> set) their clients' typed models.</summary>
public sealed record SurfaceChange(Bump Bump, string Module, string? Cmdlet, string Text, string? Model = null);

/// <summary>
/// <c>fosrest diff</c>: what changed for callers between two builds' <see cref="ModuleSurface"/>s, how far that moves the
/// version, and the changelog entry that says so.
/// </summary>
public static partial class SurfaceDiff
{
    /// <summary>
    /// Major: a module, cmdlet or parameter removed, a parameter's type changed, a parameter mandatory where it wasn't, a
    /// parameter set or valid value gone; a model or a model's property removed, or a property's type changed. Minor:
    /// something added, or no longer mandatory. Patch: a synopsis changed. Models are compared only when both builds
    /// recorded them.
    /// </summary>
    public static List<SurfaceChange> Compare(IReadOnlyDictionary<string, ModuleSurface> old, IReadOnlyDictionary<string, ModuleSurface> now)
    {
        var changes = new List<SurfaceChange>();
        foreach (var module in old.Keys.Union(now.Keys, StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase))
        {
            var before = old.GetValueOrDefault(module);
            var after = now.GetValueOrDefault(module);
            if (before is null) { changes.Add(new(Bump.Minor, module, null, $"New module {module}: {after!.Cmdlets.Count} cmdlet(s).")); continue; }
            if (after is null) { changes.Add(new(Bump.Major, module, null, $"Module {module} removed, and its {before.Cmdlets.Count} cmdlet(s).")); continue; }

            var oldCmdlets = new Dictionary<string, SurfaceCmdlet>(before.Cmdlets, StringComparer.OrdinalIgnoreCase);
            var newCmdlets = new Dictionary<string, SurfaceCmdlet>(after.Cmdlets, StringComparer.OrdinalIgnoreCase);
            foreach (var name in oldCmdlets.Keys.Union(newCmdlets.Keys, StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase))
            {
                var was = oldCmdlets.GetValueOrDefault(name);
                var isNow = newCmdlets.GetValueOrDefault(name);
                if (was is null) { changes.Add(new(Bump.Minor, module, name, $"New: {name}{(isNow!.Synopsis.Length > 0 ? $" - {isNow.Synopsis}" : "")}")); continue; }
                if (isNow is null) { changes.Add(new(Bump.Major, module, name, $"Removed: {name}")); continue; }
                changes.AddRange(Parameters(module, name, was, isNow));
                if (was.Synopsis != isNow.Synopsis) changes.Add(new(Bump.Patch, module, name, $"{name}: synopsis now \"{isNow.Synopsis}\""));
            }
            if (before.Models is { } oldModels && after.Models is { } newModels) changes.AddRange(Models(module, oldModels, newModels));
        }
        return changes;
    }

    private static IEnumerable<SurfaceChange> Models(string module, SortedDictionary<string, SurfaceModel> before, SortedDictionary<string, SurfaceModel> after)
    {
        foreach (var name in before.Keys.Union(after.Keys, StringComparer.Ordinal).Order(StringComparer.Ordinal))
        {
            var was = before.GetValueOrDefault(name);
            var isNow = after.GetValueOrDefault(name);
            if (was is null) { yield return new(Bump.Minor, module, null, $"New model {name}", name); continue; }
            if (isNow is null) { yield return new(Bump.Major, module, null, $"Model {name} removed", name); continue; }
            foreach (var property in was.Properties.Keys.Union(isNow.Properties.Keys, StringComparer.Ordinal).Order(StringComparer.Ordinal))
            {
                var oldType = was.Properties.GetValueOrDefault(property);
                var newType = isNow.Properties.GetValueOrDefault(property);
                if (oldType is null) yield return new(Bump.Minor, module, null, $"Model {name}: new property {property} <{newType}>", name);
                else if (newType is null) yield return new(Bump.Major, module, null, $"Model {name}: property {property} removed", name);
                else if (oldType != newType) yield return new(Bump.Major, module, null, $"Model {name}: {property} is now <{newType}>, was <{oldType}>", name);
            }
        }
    }

    private static IEnumerable<SurfaceChange> Parameters(string module, string cmdlet, SurfaceCmdlet was, SurfaceCmdlet isNow)
    {
        var before = new Dictionary<string, SurfaceParameter>(was.Parameters, StringComparer.OrdinalIgnoreCase);
        var after = new Dictionary<string, SurfaceParameter>(isNow.Parameters, StringComparer.OrdinalIgnoreCase);
        foreach (var name in before.Keys.Union(after.Keys, StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase))
        {
            var p = before.GetValueOrDefault(name);
            var q = after.GetValueOrDefault(name);
            if (p is null)
            {
                // Mandatory in a set the cmdlet had: a call that worked now lacks it.
                var breaks = q!.Sets.Any(s => s.Value && (s.Key == "*" ? was.Parameters.Count > 0 : was.Parameters.Values.Any(o => o.Sets.ContainsKey(s.Key))));
                yield return new(breaks ? Bump.Major : Bump.Minor, module, cmdlet, $"{cmdlet}: new {(breaks ? "mandatory " : "")}parameter -{name} <{q.Type}>");
                continue;
            }
            if (q is null) { yield return new(Bump.Major, module, cmdlet, $"{cmdlet}: parameter -{name} removed"); continue; }
            if (!string.Equals(p.Type, q.Type, StringComparison.Ordinal))
                yield return new(Bump.Major, module, cmdlet, $"{cmdlet}: -{name} is now <{q.Type}>, was <{p.Type}>");
            foreach (var set in p.Sets.Keys.Except(q.Sets.Keys).Where(s => s != "*" || q.Sets.Count == 0))
                yield return new(Bump.Major, module, cmdlet, $"{cmdlet}: -{name} no longer in parameter set {set}");
            foreach (var (set, mandatory) in q.Sets)
            {
                var had = p.Sets.TryGetValue(set, out var wasMandatory) || p.Sets.TryGetValue("*", out wasMandatory);
                if (mandatory && had && !wasMandatory) yield return new(Bump.Major, module, cmdlet, $"{cmdlet}: -{name} is now mandatory{(set == "*" ? "" : $" in {set}")}");
                else if (!mandatory && had && wasMandatory) yield return new(Bump.Minor, module, cmdlet, $"{cmdlet}: -{name} is no longer mandatory{(set == "*" ? "" : $" in {set}")}");
            }
            var gone = (p.ValidValues ?? []).Except(q.ValidValues ?? [], StringComparer.OrdinalIgnoreCase).ToList();
            var added = (q.ValidValues ?? []).Except(p.ValidValues ?? [], StringComparer.OrdinalIgnoreCase).ToList();
            // A list of values going away entirely means any value is taken now: nothing breaks.
            if (gone.Count > 0 && q.ValidValues is { Count: > 0 }) yield return new(Bump.Major, module, cmdlet, $"{cmdlet}: -{name} no longer takes {string.Join(", ", gone)}");
            if (added.Count > 0) yield return new(Bump.Minor, module, cmdlet, $"{cmdlet}: -{name} also takes {string.Join(", ", added)}");
        }
    }

    public static Bump BumpOf(IEnumerable<SurfaceChange> changes, IEnumerable<SpecChange> specs) =>
        changes.Select(c => c.Bump).Append(specs.Any() ? Bump.Patch : Bump.None).Max();

    /// <summary>
    /// The version after <paramref name="current"/> for <paramref name="bump"/>. A prerelease counts up its last number
    /// (0.1.0-preview.1 → 0.1.0-preview.2), whatever changed. Before 1.0.0 a breaking change moves the minor version and
    /// anything else the patch version, as Cargo and npm read 0.x.
    /// </summary>
    public static string NextVersion(string current, Bump bump)
    {
        if (bump == Bump.None) return current;
        var m = VersionRegex().Match(current);
        if (!m.Success) throw new ArgumentException($"'{current}' isn't <major>.<minor>.<patch>[-prerelease].");
        if (m.Groups[4].Success)
        {
            var pre = m.Groups[4].Value;
            var number = PrereleaseNumberRegex().Match(pre);
            return $"{m.Groups[1].Value}.{m.Groups[2].Value}.{m.Groups[3].Value}-" +
                (number.Success ? pre[..number.Index] + (int.Parse(number.Value) + 1) : pre + ".1");
        }
        int major = int.Parse(m.Groups[1].Value), minor = int.Parse(m.Groups[2].Value), patch = int.Parse(m.Groups[3].Value);
        if (major == 0) bump = bump == Bump.Major ? Bump.Minor : Bump.Patch;
        return bump switch
        {
            Bump.Major => $"{major + 1}.0.0",
            Bump.Minor => $"{major}.{minor + 1}.0",
            _ => $"{major}.{minor}.{patch + 1}",
        };
    }

    /// <summary>A changelog entry: the APIs that changed, then what callers see - breaking first, then new, then the rest.</summary>
    public static string Entry(string version, DateOnly date, IReadOnlyList<SpecChange> specs, IReadOnlyList<SurfaceChange> changes)
    {
        var w = new StringBuilder();
        w.AppendLine($"## {version} - {date:yyyy-MM-dd}").AppendLine();
        if (specs.Count > 0)
        {
            w.AppendLine("API specs:").AppendLine();
            foreach (var s in specs.Take(30)) w.AppendLine($"- {s}");
            if (specs.Count > 30) w.AppendLine($"- ... and {specs.Count - 30} more");
            w.AppendLine();
        }
        void Section(string title, Bump bump, int max = 100)
        {
            var list = changes.Where(c => c.Bump == bump).ToList();
            if (list.Count == 0) return;
            w.AppendLine($"{title}:").AppendLine();
            foreach (var c in list.Take(max)) w.AppendLine($"- {c.Text}");
            if (list.Count > max) w.AppendLine($"- ... and {list.Count - max} more");
            w.AppendLine();
        }
        Section("Breaking", Bump.Major);
        Section("New", Bump.Minor);
        Section("Changed", Bump.Patch, 30);
        if (specs.Count == 0 && changes.Count == 0) w.AppendLine("No changes.").AppendLine();
        return w.ToString().ReplaceLineEndings("\n");
    }

    /// <summary>
    /// Puts <paramref name="entry"/> at the top of the changelog, under its title, creating the file if needed; the file
    /// keeps its line endings.
    /// </summary>
    public static void Prepend(string changelog, string entry)
    {
        const string title = "# Changelog";
        var original = File.Exists(changelog) ? File.ReadAllText(changelog) : title + "\n";
        var nl = original.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        var text = original.ReplaceLineEndings("\n");
        var at = text.StartsWith(title, StringComparison.Ordinal) ? text.IndexOf('\n') + 1 : 0;
        var rest = text[at..].TrimStart('\n');
        File.WriteAllText(changelog, (text[..at] + "\n" + entry.ReplaceLineEndings("\n") + rest).ReplaceLineEndings(nl));
    }

    /// <summary>Sets <c>"version"</c> in a product file's text, adding it after <c>"name"</c> if it isn't there; comments are kept.</summary>
    public static string SetVersion(string productJson, string version)
    {
        var existing = ProductVersionRegex().Match(productJson);
        if (existing.Success) return productJson[..existing.Groups[1].Index] + version + productJson[(existing.Groups[1].Index + existing.Groups[1].Length)..];
        var name = ProductNameRegex().Match(productJson);
        if (!name.Success) throw new InvalidDataException("The product file has no \"name\" to put \"version\" after.");
        var nl = productJson.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        return productJson[..(name.Index + name.Length)] + $"{nl}{name.Groups[1].Value}\"version\": \"{version}\"," + productJson[(name.Index + name.Length)..];
    }

    [GeneratedRegex(@"^(\d+)\.(\d+)\.(\d+)(?:-([0-9A-Za-z.-]+))?$")]
    private static partial Regex VersionRegex();

    [GeneratedRegex(@"\d+$")]
    private static partial Regex PrereleaseNumberRegex();

    // The product's own: indented two spaces, before "sources".
    [GeneratedRegex(@"(?m)^[ \t]{0,2}""version""\s*:\s*""([^""]*)""")]
    private static partial Regex ProductVersionRegex();

    [GeneratedRegex(@"(?m)^([ \t]{0,2})""name""\s*:\s*""[^""]*"",")]
    private static partial Regex ProductNameRegex();
}
