using System.Text.RegularExpressions;
using System.Text.Json.Nodes;
using FosRest.Generator.Drafting;
using FosRest.Generator.Model;
using FosRest.Generator.Specs;

namespace FosRest.Generator.Products;

/// <summary>What became of a spec operation (<see cref="OperationCoverage"/>).</summary>
public enum CoverageStatus
{
    /// <summary>A cmdlet sends it.</summary>
    Covered,
    /// <summary>A cmdlet sends the same operation on another key's path (<c>/incidents/number/{number}</c> beside <c>/incidents/id/{id}</c>).</summary>
    SameByAnotherKey,
    /// <summary>A cmdlet sends the same path from another spec file (another version of the API, or a file that repeats it).</summary>
    OtherSpecFile,
    /// <summary>Left out by the source's <c>include</c> or <c>exclude</c>.</summary>
    Excluded,
    /// <summary>Its verb isn't one the source (or <c>--verbs</c>) asks for.</summary>
    VerbNotWanted,
    /// <summary>No cmdlet sends it.</summary>
    Missing,
}

/// <summary>One operation of a spec - a method on a path, as the drafter reads the spec - and what became of it.</summary>
public sealed record OperationCoverage(string Spec, string Method, string Path, CoverageStatus Status, string? Cmdlet, string? Reason);

public static partial class ProductDrafter
{
    private static readonly string[] HttpMethods = ["get", "post", "put", "patch", "delete"];

    /// <summary>The verbs (<see cref="SourceDefinition.Verbs"/>) under which a cmdlet could send a method.</summary>
    private static string[] VerbsFor(string method) => method switch
    {
        "get" => ["Get"],
        "post" => ["New", "Operations"],
        "delete" => ["Remove", "Operations"],
        _ => ["New", "Set", "Operations"],
    };

    /// <summary>What drafting decided about one operation, where it knew: (document, "method path") → the outcome.</summary>
    private sealed class CoverageNotes
    {
        private readonly Dictionary<(JsonObject, string), (CoverageStatus Status, string? Cmdlet, string? Reason)> _notes = new();
        public void Note(JsonObject document, string method, string path, CoverageStatus status, string? cmdlet, string? reason = null)
        {
            lock (_notes)
            {
                // A cmdlet beats anything said about the operation before it got one.
                var key = (document, method + " " + path);
                if (_notes.TryGetValue(key, out var old) && old.Status == CoverageStatus.Covered) return;
                _notes[key] = (status, cmdlet, reason);
            }
        }
        public bool TryGet(JsonObject document, string method, string path, out (CoverageStatus Status, string? Cmdlet, string? Reason) note) =>
            _notes.TryGetValue((document, method + " " + path), out note);
        public IEnumerable<(JsonObject Document, string Method, string Path, string Cmdlet)> Covered() =>
            _notes.Where(n => n.Value.Status == CoverageStatus.Covered).Select(n =>
            {
                var space = n.Key.Item2.IndexOf(' ');
                return (n.Key.Item1, n.Key.Item2[..space], n.Key.Item2[(space + 1)..], n.Value.Cmdlet!);
            });
    }

    /// <summary>
    /// A candidate drafting left out. The same names by another key (<c>/incidents/number/{number}</c> beside
    /// <c>/incidents/id/{id}</c>), or by a key the kept one takes as a query parameter (Cloudflare's
    /// <c>/radar/http/top/ases/os/{os}</c> beside <c>/radar/http/top/ases?os=</c>), is reached through it; anything
    /// else is missing - a noun by path names it apart.
    /// </summary>
    private static (CoverageStatus, string?, string?) Dropped(Candidate c, IReadOnlyList<Candidate> kept, string prefix)
    {
        static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
        var twin = c.PathNoun is null ? null : kept.FirstOrDefault(d => ReferenceEquals(d.Document, c.Document) && Same(d.Module, c.Module) && d.PathNoun is not null && Same(d.PathNoun, c.PathNoun));
        if (twin is not null)
        {
            // The spec's own placeholders, any spelling (Graph's {user-id}).
            static List<string> Keys(string path) => Regex.Matches(path, @"\{([^}/]+)\}").Select(m => m.Groups[1].Value).Distinct().ToList();
            static string Plain(string name) => name.Replace("_", "").Replace("-", "").ToLowerInvariant();
            var mine = Keys(c.ItemPath ?? c.ListPath);
            // Like with like: a list alone against the kept one's list.
            var theirs = Keys(c.ItemPath is null ? twin.ListPath : twin.ItemPath ?? twin.ListPath);
            var query = QueryNames(c.Document, twin.ListPath).Select(Plain).ToHashSet();
            var unreached = mine.Count <= theirs.Count ? [] : mine.Where(k => !theirs.Any(t => Plain(t) == Plain(k)) && !query.Contains(Plain(k))).ToList();
            if (unreached.Count == 0) return (CoverageStatus.SameByAnotherKey, $"Get-{prefix}{twin.FinalNoun}", null);
            return (CoverageStatus.Missing, null, $"taken for the same as {twin.ListPath}, which can't take {string.Join(", ", unreached)}: name it apart (nouns)");
        }
        var other = kept.FirstOrDefault(d => Same(d.Module, c.Module) && Same(d.DefaultNoun, c.DefaultNoun));
        return (CoverageStatus.Missing, null, $"its noun {c.DefaultNoun} went to {other?.ItemPath ?? other?.ListPath ?? "another path"}");
    }

    /// <summary>The query parameters a path's GET takes, the path's own included.</summary>
    private static IEnumerable<string> QueryNames(JsonObject document, string path)
    {
        var item = document.Obj("paths").Prop(path);
        var parameters = (item.Arr("parameters") ?? []).Concat(item.Prop("get").Arr("parameters") ?? []);
        foreach (var p in parameters)
        {
            var resolved = p.Str("$ref") is { } reference ? Json.ResolveRef(document, reference) : p;
            if (string.Equals(resolved.Str("in"), "query", StringComparison.OrdinalIgnoreCase) && resolved.Str("name") is { } name) yield return name;
        }
    }

    /// <summary>The operations a drafted resource's cmdlets send, in the spec's own paths.</summary>
    private static void NoteResource(CoverageNotes notes, Candidate c, ResourceConfig config)
    {
        string Cmdlet(string verb) => $"{verb}-{config.Prefix}{config.Noun}";
        if (config.Verbs.Contains("Get"))
        {
            notes.Note(c.Document, "get", c.ListPath, CoverageStatus.Covered, Cmdlet("Get"));
            if (c.ItemPath is not null) notes.Note(c.Document, "get", c.ItemPath, CoverageStatus.Covered, Cmdlet("Get"));
        }
        if (config.Verbs.Contains("New"))
        {
            if (string.Equals(config.CreateVerb, "Put", StringComparison.OrdinalIgnoreCase) && c.ItemPath is not null) notes.Note(c.Document, "put", c.ItemPath, CoverageStatus.Covered, Cmdlet("New"));
            else notes.Note(c.Document, "post", c.ListPath, CoverageStatus.Covered, Cmdlet("New"));
        }
        if (c.ItemPath is null) return;
        if (config.Verbs.Contains("Set")) notes.Note(c.Document, (config.UpdateVerb ?? "patch").ToLowerInvariant(), c.ItemPath, CoverageStatus.Covered, Cmdlet("Set"));
        if (config.Verbs.Contains("Remove")) notes.Note(c.Document, "delete", c.ItemPath, CoverageStatus.Covered, Cmdlet("Remove"));
    }

    /// <summary>
    /// Every operation of every spec read, and what became of it: the cmdlet that sends it, the one that sends its twin by
    /// another key or from another spec file, the product setting that left it out, or why there is none.
    /// </summary>
    private static List<OperationCoverage> Coverage(IReadOnlyList<SpecFile> specs, CoverageNotes notes, DraftOptions options)
    {
        // Covered operations by key shape within a document, and by path shape in any document of the same engine - not
        // Graph's beta cmdlets for a v1.0 path: they send it to beta.
        var engineOf = new Dictionary<JsonObject, string>(ReferenceEqualityComparer.Instance);
        foreach (var spec in specs) engineOf.TryAdd(spec.Document, spec.Source.Engine?.Name ?? "");
        string Shape(JsonObject document, string method, string path) => $"{engineOf.GetValueOrDefault(document, "")}|{method} {PathShape.Of(path)}";
        var byKey = new Dictionary<(JsonObject, string), string>();
        var byShape = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (document, method, path, cmdlet) in notes.Covered())
        {
            byKey.TryAdd((document, method + " " + KeyShape(path).ToLowerInvariant()), cmdlet);
            byShape.TryAdd(Shape(document, method, path), cmdlet);
        }

        var coverage = new List<OperationCoverage>();
        foreach (var spec in specs.DistinctBy(s => s.Document, ReferenceEqualityComparer.Instance))
        {
            var (source, document) = (spec.Source, spec.Document);
            if (document.Obj("paths") is not { } paths) continue;
            var label = spec.Label;
            var verbs = VerbsOf(source, options);
            var first = coverage.Count;
            foreach (var (path, ops) in paths)
            {
                foreach (var method in HttpMethods)
                {
                    if (!ops.Has(method)) continue;
                    OperationCoverage Of(CoverageStatus status, string? cmdlet, string? reason = null) => new(label, method.ToUpperInvariant(), path, status, cmdlet, reason);
                    var noted = notes.TryGet(document, method, path, out var note);
                    if (noted && note.Status != CoverageStatus.Missing)
                        coverage.Add(Of(note.Status, note.Cmdlet, note.Reason));
                    else if (byKey.TryGetValue((document, method + " " + KeyShape(path).ToLowerInvariant()), out var twin))
                        coverage.Add(Of(CoverageStatus.SameByAnotherKey, twin));
                    else if (byShape.TryGetValue(Shape(document, method, path), out var other))
                        coverage.Add(Of(CoverageStatus.OtherSpecFile, other));
                    else if (!PathFilter.Keep(source, null, path))
                        coverage.Add(Of(CoverageStatus.Excluded, null, "include/exclude"));
                    else if (verbs is not null && !VerbsFor(method).Any(v => verbs.Contains(v, StringComparer.OrdinalIgnoreCase)))
                        coverage.Add(Of(CoverageStatus.VerbNotWanted, null, $"verbs: {string.Join(", ", verbs)}"));
                    else if (noted && note.Reason is { } reason)
                        coverage.Add(Of(CoverageStatus.Missing, note.Cmdlet, reason));
                    else
                        coverage.Add(Of(CoverageStatus.Missing, null,
                            method == "get" ? (source.NestedResources ? "not a resource the drafter recognised" : "not a top-level resource (nestedResources is off)")
                            : source.OperationCmdlets ? "no resource's New, Set or Remove sends it, and no operation cmdlet was made"
                            : "not a resource's New, Set or Remove (operationCmdlets is off)"));
                }
            }

            // Paths a singleton fold left out (SingletonFold): sent by their twin's cmdlet, without the twin's id.
            if (document.Obj(SingletonFold.FoldedExtension) is not { } folded) continue;
            var rows = coverage.Skip(first).ToDictionary(r => (r.Method, r.Path));
            foreach (var (path, info) in folded)
            {
                var twin = info.Str("twin")!;
                foreach (var method in info.Arr("methods")?.Select(m => m.AsString()).OfType<string>() ?? [])
                {
                    var sent = rows.TryGetValue((method.ToUpperInvariant(), twin), out var row) && row.Cmdlet is not null
                        && row.Status is CoverageStatus.Covered or CoverageStatus.SameByAnotherKey or CoverageStatus.OtherSpecFile;
                    coverage.Add(sent
                        ? new(label, method.ToUpperInvariant(), path, CoverageStatus.SameByAnotherKey, row!.Cmdlet, $"{twin} without its {{{info.Str("param")}}}")
                        : new(label, method.ToUpperInvariant(), path, CoverageStatus.Missing, null, $"folded into {twin}, which no cmdlet sends"));
                }
            }
        }
        return coverage;
    }
}
