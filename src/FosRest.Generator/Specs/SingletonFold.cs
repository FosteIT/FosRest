using System.Text.Json.Nodes;

namespace FosRest.Generator.Specs;

/// <summary>
/// A singleton beside the collection it is one of, as Microsoft Graph has them: <c>/me/calendar</c> (the default calendar)
/// beside <c>/me/calendars/{calendar-id}</c>, <c>/sites/{site-id}/termStore</c> beside <c>.../termStores/{store-id}</c>.
/// Both name the same things, so without this one of each pair has no cmdlet. Folded:
/// <list type="bullet">
/// <item>a path below the singleton whose twin below the item exists is left out, and the twin's placeholder is optional
/// (<see cref="JsonRpcSpec.OptionalPrefixExtension"/>, as FortiManager's ADOM is): <c>Get-FosGraphMeCalendarEvent</c>
/// lists the default calendar's events, <c>-CalendarId</c> another's;</item>
/// <item>the singleton itself stays, named the default one: <c>Get-FosGraphMeDefaultCalendar</c>.</item>
/// </list>
/// What was left out is listed in <see cref="FoldedExtension"/>, so coverage can tell which cmdlet sends it.
/// </summary>
public static class SingletonFold
{
    /// <summary>On the document: each left-out path, its twin and the methods it had - <c>{ path: { twin, param, methods } }</c>.</summary>
    public const string FoldedExtension = "x-fosrest-folded";

    private static readonly string[] Methods = ["get", "put", "post", "delete", "patch"];

    /// <summary>Folds <paramref name="document"/>'s singleton/collection pairs; <paramref name="singular"/> makes a path segment singular.</summary>
    public static void Fold(JsonObject document, Func<string, string> singular)
    {
        if (document["paths"] is not JsonObject paths) return;
        var pairs = Pairs(paths.Select(p => p.Key).ToList(), singular);
        if (pairs.Count == 0) return;

        var folded = new JsonObject();
        foreach (var (prefix, without) in pairs)
        {
            var param = prefix[(prefix.LastIndexOf('{') + 1)..^1];
            var twins = new List<(string Path, string TwinPath, JsonObject Twin, List<string> Methods)>();
            foreach (var path in paths.Select(p => p.Key).Where(p => p.StartsWith(without + "/", StringComparison.Ordinal)).ToList())
            {
                var twinPath = prefix + path[without.Length..];
                if (paths[twinPath] is not JsonObject twin || twin.Any(o => o.Value is JsonObject op && op.ContainsKey(JsonRpcSpec.OptionalPrefixExtension))) continue;
                twins.Add((path, twinPath, twin, [.. Methods.Where(m => paths[path] is JsonObject item && item.ContainsKey(m))]));
            }
            // All or nothing: a method a twin hasn't would have no cmdlet, and a path left beside its folded twins would take
            // their noun (the singleton's events/{id} named, the calendars' events left without) - so the pair isn't folded.
            if (twins.All(t => t.Methods.All(t.Twin.ContainsKey)))
                foreach (var (path, twinPath, twin, methods) in twins)
                {
                    paths.Remove(path);
                    folded[path] = new JsonObject { ["twin"] = twinPath, ["param"] = param, ["methods"] = new JsonArray([.. methods.Select(m => (JsonNode)m)]) };
                    foreach (var (_, operation) in twin)
                        if (operation is JsonObject op) op[JsonRpcSpec.OptionalPrefixExtension] = new JsonObject { ["prefix"] = prefix, ["without"] = without };
                }
            // The singleton itself: the default one. Its Get names the resource (ODataSpec's singular, which Make reads).
            if (paths[without] is JsonObject single && single["get"] is JsonObject get)
            {
                var name = without[(without.LastIndexOf('/') + 1)..];
                get[ODataSpec.SingularExtension] = "Default" + Naming.PascalCase(get[ODataSpec.SingularExtension]?.GetValue<string>() ?? singular(name));
            }
        }
        if (folded.Count > 0) document[FoldedExtension] = folded;
    }

    /// <summary>
    /// Each singleton path (<c>/me/calendar</c>, its segment not followed by a placeholder) with the item path of the
    /// collection it is one of (<c>/me/calendars/{calendar-id}</c>): the same path before it, a segment whose singular it
    /// is, and one placeholder. Outer pairs first, so a path folds at its first singleton.
    /// </summary>
    internal static List<(string Prefix, string Without)> Pairs(IReadOnlyList<string> paths, Func<string, string> singular)
    {
        static bool Placeholder(string s) => s.StartsWith('{') && s.EndsWith('}');
        static bool Word(string s) => !Placeholder(s) && !s.Contains('.') && !s.Contains('(') && !s.Contains('$');

        // (the path before, the singular) → the collection's item prefix, e.g. ("/me", "calendar") → /me/calendars/{calendar-id}.
        var items = new Dictionary<(string, string), (string Prefix, string Segment)>();
        foreach (var path in paths)
        {
            var segments = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
            for (var i = 0; i + 1 < segments.Length; i++)
            {
                if (!Word(segments[i]) || !Placeholder(segments[i + 1])) continue;
                var key = ("/" + string.Join('/', segments.Take(i)), singular(segments[i]).ToLowerInvariant());
                items.TryAdd(key, ("/" + string.Join('/', segments.Take(i + 2)), segments[i]));
            }
        }

        var pairs = new HashSet<(string, string)>();
        foreach (var path in paths)
        {
            var segments = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
            for (var i = 0; i < segments.Length; i++)
            {
                if (!Word(segments[i]) || (i + 1 < segments.Length && Placeholder(segments[i + 1]))) continue;
                var before = "/" + string.Join('/', segments.Take(i));
                if (!items.TryGetValue((before, segments[i].ToLowerInvariant()), out var item) || string.Equals(item.Segment, segments[i], StringComparison.OrdinalIgnoreCase)) continue;
                pairs.Add((item.Prefix, (before == "/" ? "" : before) + "/" + segments[i]));
            }
        }
        return [.. pairs.OrderBy(p => p.Item2.Count(c => c == '/')).ThenBy(p => p.Item2, StringComparer.Ordinal)];
    }
}
