using System.Text.RegularExpressions;

namespace FosRest.Generator.Drafting;

/// <summary>
/// What a path looks like once placeholder names stop mattering. Specs name the same parent differently from one path
/// to the next (<c>/incidents/id/{id}/actions</c>, <c>/incidents/id/{incidentid}/actions/{actionid}</c>), so nested
/// resources are matched by shape, and their names come from the literal segments.
/// </summary>
internal static partial class PathShape
{
    private static readonly string[] KeyWords = ["identifier", "number", "id"];

    /// <summary><c>/incidents/id/{}/actions</c> for <c>/incidents/id/{incidentid}/actions/</c>: placeholders unnamed, no trailing slash.</summary>
    public static string Of(string path) => PlaceholderRegex().Replace(path.TrimEnd('/'), "{}");

    public static bool IsPlaceholder(string segment) => segment.StartsWith('{') && segment.EndsWith('}');

    /// <summary>
    /// The segments that name things: not placeholders, not versions (<c>/reporting/1.0.0/roles</c>), and not key
    /// segments - the <c>id</c> in <c>/incidents/id/{id}</c>, which says which key follows rather than what it is - nor
    /// punctuation (Cloudflare's <c>/dataset/-/groups</c>).
    /// </summary>
    public static List<string> NameSegments(string path)
    {
        var segments = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        return segments.Where((_, i) => IsName(segments, i)).Select(Word).ToList();
    }

    /// <summary>
    /// The word a segment names things by: an OData action or function without its namespace and arguments - Graph's
    /// <c>microsoft.graph.permanentDelete</c> is permanentDelete, <c>microsoft.graph.getByIds(ids='{ids}')</c> getByIds.
    /// </summary>
    public static string Word(string segment)
    {
        if (IsPlaceholder(segment)) return segment;
        var call = segment.IndexOf('(');
        var name = call > 0 ? segment[..call] : segment;
        return Regex.IsMatch(name, @"^[A-Za-z]\w*(\.[A-Za-z]\w*)+$") ? name[(name.LastIndexOf('.') + 1)..] : name;
    }

    private static bool IsName(string[] segments, int i) =>
        !IsPlaceholder(segments[i]) && !VersionRegex().IsMatch(segments[i]) && !IsKeySegment(segments, i) && segments[i].Any(char.IsLetterOrDigit);

    /// <summary>
    /// The names before the resource that say whose it is: from the collection owning the last placeholder before it
    /// (<c>/assets/{id}/history/currentItems</c>: assets, history), or the one segment before it when no placeholder
    /// comes first (<c>/incidents/call_types</c>: incidents).
    /// </summary>
    public static List<string> ParentNames(string path)
    {
        var segments = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        bool IsName(int i) => PathShape.IsName(segments, i);
        var resource = Enumerable.Range(0, segments.Length).LastOrDefault(IsName, -1);
        if (resource < 0) return [];
        var placeholder = Enumerable.Range(0, resource).LastOrDefault(i => IsPlaceholder(segments[i]), -1);
        var owner = placeholder < 0 ? -1 : Enumerable.Range(0, placeholder).LastOrDefault(IsName, -1);
        var names = Enumerable.Range(0, resource).Where(IsName).ToList();
        return owner < 0 ? names.TakeLast(1).Select(i => Word(segments[i])).ToList() : names.Where(i => i >= owner).Select(i => Word(segments[i])).ToList();
    }

    /// <summary>
    /// A literal followed by a placeholder, naming the key rather than a collection: <c>id/{id}</c>, <c>number/{number}</c>,
    /// <c>templateId/{templateId}</c>, Cloudflare's <c>/top/ases/os/{os}</c>. A collection named after its own entries with
    /// more below them (FortiManager's <c>pkg/{pkg}/firewall/policy</c>, <c>sdn-connector/{sdn-connector}/nic</c>) is a name.
    /// </summary>
    private static bool IsKeySegment(string[] segments, int i)
    {
        if (i + 1 >= segments.Length || !IsPlaceholder(segments[i + 1]) || IsPlaceholder(segments[i])) return false;
        var placeholder = segments[i + 1][1..^1];
        if (KeyWords.Contains(segments[i], StringComparer.OrdinalIgnoreCase)) return true;
        if (!string.Equals(segments[i], placeholder, StringComparison.OrdinalIgnoreCase)) return false;
        return i + 2 >= segments.Length || KeyWords.Any(k => segments[i].EndsWith(k, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Parameter names for a nested path's placeholders. A parent's generic key takes its collection's name
    /// (<c>/incidents/id/{id}/actions</c> → <c>IncidentId</c>, <c>/requesterChanges/{entityId}/...</c> → <c>RequesterChangeId</c>),
    /// and a key spelled after its collection gets proper casing (<c>{incidentid}</c> → <c>IncidentId</c>). The trailing
    /// placeholder, <paramref name="trailing"/>, keeps a generic name: it is the resource's own <c>-Id</c>.
    /// </summary>
    public static Dictionary<string, string> ParameterNames(string path, string? trailing)
    {
        var names = new Dictionary<string, string>(StringComparer.Ordinal);
        var segments = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        for (var i = 0; i < segments.Length; i++)
        {
            // Every placeholder of the segment: one, or a key of several ({event_t}.{event_n}).
            if (!segments[i].Contains('{')) continue;
            var collection = Enumerable.Range(0, i).Reverse().Select(j => (j, s: segments[j]))
                .FirstOrDefault(x => !IsPlaceholder(x.s) && !VersionRegex().IsMatch(x.s) && !IsKeySegment(segments, x.j)).s;
            foreach (var token in PlaceholderRegex().Matches(segments[i]).Select(m => m.Value[1..^1]))
                names[token] = Name(token, collection, isTrailing: token == trailing);
        }
        return names;
    }

    private static string Name(string token, string? collection, bool isTrailing)
    {
        var pascal = Naming.PascalCase(token);
        if (collection is null) return pascal;
        var owner = Naming.PascalCase(Naming.Singular(collection, english: true));
        foreach (var key in KeyWords)
        {
            if (!token.EndsWith(key, StringComparison.OrdinalIgnoreCase)) continue;
            var prefix = token[..^key.Length];
            var keyName = key == "id" ? "Id" : Naming.PascalCase(key);
            if (prefix.Length == 0 || prefix.Equals("entity", StringComparison.OrdinalIgnoreCase))
                return isTrailing ? pascal : owner + keyName;
            if (prefix.Equals(owner, StringComparison.OrdinalIgnoreCase) || prefix.Equals(collection, StringComparison.OrdinalIgnoreCase))
                return owner + keyName;
            return pascal;
        }
        return pascal;
    }

    [GeneratedRegex(@"\{[^}/]+\}")] private static partial Regex PlaceholderRegex();
    [GeneratedRegex(@"^v?\d+([._-]\d+)*$")] private static partial Regex VersionRegex();
}
