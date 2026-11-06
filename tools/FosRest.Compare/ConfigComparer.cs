using System.Text;
using FosRest.Generator.Model;

namespace FosRest.Compare;

/// <summary>A difference, filed under a category so a report can count and explain them.</summary>
public sealed record Difference(string Category, string Subject, string Detail);

/// <summary>Compares two sets of drafted resource configs, resource by resource and property by property.</summary>
public static class ConfigComparer
{
    public static List<ResourceConfig> LoadAll(IEnumerable<string> paths) =>
        paths.SelectMany(p => Directory.Exists(p) ? Directory.GetFiles(p, "*.json") : [p]).SelectMany(ResourceConfig.Load).ToList();

    public static (List<Difference> Differences, int Matched) Compare(IReadOnlyList<ResourceConfig> oldConfigs, IReadOnlyList<ResourceConfig> newConfigs)
    {
        static string Key(ResourceConfig c) => $"{c.Module}/{c.Noun}".ToLowerInvariant();
        var diffs = new List<Difference>();

        // The PowerShell generator wrote a later duplicate over an earlier one's file; keep the last as it did. When the new
        // side kept several drafts of a noun (one per spec file defining it), compare against the one drafted from the
        // same file as the old - same API version and paths - since which file wins was arbitrary in the old generator.
        var oldByKey = oldConfigs.GroupBy(Key).ToDictionary(g => g.Key, g => g.Last());
        var newGroups = newConfigs.GroupBy(Key).ToDictionary(g => g.Key, g => g.ToList());
        var newByKey = newGroups.ToDictionary(g => g.Key, g =>
        {
            if (g.Value.Count == 1 || !oldByKey.TryGetValue(g.Key, out var o)) return g.Value[^1];
            return g.Value.FirstOrDefault(n => SameSource(o, n)) ?? g.Value.FirstOrDefault(n => n.ApiVersion == o.ApiVersion) ?? g.Value[0];
        });
        static bool SameSource(ResourceConfig a, ResourceConfig b) =>
            a.ApiVersion == b.ApiVersion
            && string.Equals(a.ResourcePathTemplate, b.ResourcePathTemplate, StringComparison.OrdinalIgnoreCase)
            && string.Equals(a.ListPathTemplate, b.ListPathTemplate, StringComparison.OrdinalIgnoreCase);

        foreach (var key in oldByKey.Keys.Except(newByKey.Keys).Order())
            diffs.Add(new("resource only in old", key, oldByKey[key].ResourcePathTemplate ?? oldByKey[key].ListPathTemplate ?? ""));
        foreach (var key in newByKey.Keys.Except(oldByKey.Keys).Order())
            diffs.Add(new("resource only in new", key, newByKey[key].ResourcePathTemplate ?? newByKey[key].ListPathTemplate ?? ""));

        var matched = 0;
        foreach (var key in oldByKey.Keys.Intersect(newByKey.Keys).Order())
        {
            var (o, n) = (oldByKey[key], newByKey[key]);
            var before = diffs.Count;
            void Field(string name, string? a, string? b)
            {
                if (!string.Equals(a ?? "", b ?? "", StringComparison.Ordinal)) diffs.Add(new($"{name} differs", key, $"old '{a}' / new '{b}'"));
            }
            Field("resourcePathTemplate", o.ResourcePathTemplate, n.ResourcePathTemplate);
            Field("listPathTemplate", o.ListPathTemplate, n.ListPathTemplate);
            Field("idParam", o.IdParam, n.IdParam);
            Field("apiVersion", o.ApiVersion, n.ApiVersion);
            Field("verbs", string.Join(',', o.Verbs), string.Join(',', n.Verbs));
            Field("createVerb", o.CreateVerb, n.CreateVerb);
            Field("updateVerb", o.UpdateVerb, n.UpdateVerb);
            Field("area", o.Area, n.Area);

            var oldProps = o.Properties.GroupBy(p => p.JsonName).ToDictionary(g => g.Key, g => g.Last());
            var newProps = n.Properties.GroupBy(p => p.JsonName).ToDictionary(g => g.Key, g => g.Last());
            foreach (var name in oldProps.Keys.Except(newProps.Keys)) diffs.Add(new("property only in old", key, name));
            foreach (var name in newProps.Keys.Except(oldProps.Keys)) diffs.Add(new("property only in new", key, name));
            foreach (var name in oldProps.Keys.Intersect(newProps.Keys))
            {
                var (op, np) = (oldProps[name], newProps[name]);
                if (op.Param != np.Param) diffs.Add(new("property param differs", key, $"{name}: old {op.Param} / new {np.Param}"));
                if (op.Type != np.Type) diffs.Add(new($"property type {op.Type} -> {np.Type}", key, name));
                if (op.RequiredForNew != np.RequiredForNew) diffs.Add(new("property requiredForNew differs", key, name));
                if (op.ExcludeFromSet != np.ExcludeFromSet) diffs.Add(new("property excludeFromSet differs", key, name));
            }
            if (diffs.Count == before) matched++;
        }
        return (diffs, matched);
    }

    public static string Report(string title, int oldCount, int newCount, int matched, IReadOnlyList<Difference> diffs, int examples = 5)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"## {title}").AppendLine();
        sb.AppendLine($"Resources: old {oldCount}, new {newCount}, identical {matched}.").AppendLine();
        if (diffs.Count == 0) return sb.AppendLine("No differences.").ToString();

        sb.AppendLine("| Difference | Count | Examples |").AppendLine("|---|---|---|");
        foreach (var g in diffs.GroupBy(d => d.Category).OrderByDescending(g => g.Count()))
        {
            var sample = string.Join("; ", g.Take(examples).Select(d => $"`{d.Subject}` {d.Detail}".Replace("|", "\\|")));
            sb.AppendLine($"| {g.Key} | {g.Count()} | {sample} |");
        }
        return sb.ToString();
    }
}
