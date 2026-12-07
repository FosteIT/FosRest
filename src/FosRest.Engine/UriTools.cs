using System.Text.RegularExpressions;
using System.Web;

namespace FosRest.Engine;

/// <summary>URL helpers the request engine and generated clients share. All dependency-free string work.</summary>
public static partial class UriTools
{
    /// <summary>
    /// Sets one query parameter, replacing it if present, leaving path, other parameters and fragment untouched.
    /// Used by computed paging to bump the page parameter without disturbing the caller's own query string.
    /// </summary>
    public static string SetQueryParam(string uri, string name, string value)
    {
        var encodedName = Uri.EscapeDataString(name);
        var pair = $"{encodedName}={Uri.EscapeDataString(value)}";

        var fragment = string.Empty;
        var hash = uri.IndexOf('#');
        if (hash >= 0)
        {
            fragment = uri[hash..];
            uri = uri[..hash];
        }

        var q = uri.IndexOf('?');
        if (q < 0) return $"{uri}?{pair}{fragment}";

        var segments = uri[(q + 1)..].Split('&', StringSplitOptions.RemoveEmptyEntries).ToList();
        var index = segments.FindIndex(s =>
        {
            var segmentName = s.Split('=', 2)[0];
            return segmentName == encodedName || Uri.UnescapeDataString(segmentName) == name;
        });
        if (index >= 0) segments[index] = pair;
        else segments.Add(pair);

        return $"{uri[..q]}?{string.Join('&', segments)}{fragment}";
    }

    /// <summary>Appends <c>name=value</c> (value URL-encoded) with <c>?</c> or <c>&amp;</c> as the URI needs.</summary>
    public static string AppendQuery(string uri, string name, string value) =>
        $"{uri}{(uri.Contains('?') ? '&' : '?')}{name}={Uri.EscapeDataString(value)}";

    /// <summary>The <c>rel="next"</c> URL in an RFC 5988 Link header, matched on its <c>&lt;...&gt;</c> brackets since URLs may contain commas.</summary>
    public static string? GetLinkHeaderNext(string? headerValue)
    {
        if (string.IsNullOrWhiteSpace(headerValue)) return null;
        foreach (Match m in LinkRegex().Matches(headerValue))
        {
            var rels = m.Groups["rel"].Value.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (rels.Contains("next", StringComparer.OrdinalIgnoreCase)) return m.Groups["url"].Value;
        }
        return null;
    }

    /// <summary>
    /// Builds a resource path with OData query options (<c>$select</c>, <c>$expand</c>, <c>$filter</c>, <c>$top</c>,
    /// <c>$orderby</c>, <c>$count</c>), each only when given.
    /// </summary>
    public static string BuildODataUri(
        string resource,
        IEnumerable<string>? select = null,
        IEnumerable<string>? expand = null,
        string? filter = null,
        int? top = null,
        string? orderBy = null,
        bool count = false,
        bool encodeFilter = false)
    {
        var query = new List<string>();
        if (select?.ToList() is { Count: > 0 } s) query.Add("$select=" + string.Join(',', s));
        if (expand?.ToList() is { Count: > 0 } e) query.Add("$expand=" + string.Join(',', e));
        if (!string.IsNullOrEmpty(filter)) query.Add("$filter=" + (encodeFilter ? HttpUtility.UrlEncode(filter) : filter));
        if (top is > 0) query.Add("$top=" + top.Value);
        if (!string.IsNullOrEmpty(orderBy)) query.Add("$orderby=" + orderBy);
        if (count) query.Add("$count=true");

        if (query.Count == 0) return resource;
        return $"{resource}{(resource.Contains('?') ? '&' : '?')}{string.Join('&', query)}";
    }

    /// <summary>
    /// Replaces each <c>{name}</c> in a path template with its URL-escaped value. Throws when a placeholder has no value,
    /// so a missing identifier fails loudly instead of hitting a wrong URL. A placeholder in single quotes is an OData string
    /// key (<c>customers('{number}')</c>): a quote in its value is doubled, as OData escapes it.
    /// </summary>
    public static string ExpandPath(string template, IReadOnlyDictionary<string, string?> values) =>
        PlaceholderRegex().Replace(template, m =>
        {
            var name = m.Groups[1].Value;
            if (!values.TryGetValue(name, out var value) || value is null)
                throw new ArgumentException($"No value for path parameter '{name}' in '{template}'.", nameof(values));
            var end = m.Index + m.Length;
            if (m.Index > 0 && template[m.Index - 1] == '\'' && end < template.Length && template[end] == '\'') value = value.Replace("'", "''", StringComparison.Ordinal);
            return Uri.EscapeDataString(value);
        });

    [GeneratedRegex("""<(?<url>[^>]+)>\s*;\s*rel="?(?<rel>[^";]+)"?""")]
    private static partial Regex LinkRegex();

    [GeneratedRegex(@"\{([^{}]+)\}")]
    private static partial Regex PlaceholderRegex();
}
