using System.Text.RegularExpressions;

namespace FosRest.Generator.Products;

/// <summary>A source's include and exclude globs: <c>*</c> matches within one path segment, <c>**</c> across segments.</summary>
internal static class PathFilter
{
    /// <summary>Whether a resource stays: its list or item path matches an include (or there are none), and neither matches an exclude.</summary>
    public static bool Keep(SourceDefinition source, string? itemPath, string listPath)
    {
        bool Any(IEnumerable<string> globs) => globs.Any(g => Matches(g, listPath) || (itemPath is not null && Matches(g, itemPath)));
        return (source.Include.Count == 0 || Any(source.Include)) && !Any(source.Exclude);
    }

    public static bool Matches(string glob, string path) =>
        Regex.IsMatch(path, "^" + Regex.Escape(glob).Replace(@"\*\*", "\u0001").Replace(@"\*", "[^/]*").Replace("\u0001", ".*") + "$", RegexOptions.IgnoreCase);
}
