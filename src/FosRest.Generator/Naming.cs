using System.Text.RegularExpressions;

namespace FosRest.Generator;

/// <summary>The naming rules generated cmdlets and nouns follow - the same rules the PowerShell generator used.</summary>
public static partial class Naming
{
    /// <summary>Splits on anything not a letter or digit and capitalizes each piece's first letter: <c>resource-groups</c> → <c>ResourceGroups</c>.</summary>
    public static string PascalCase(string value)
    {
        var segments = NonAlphanumericRegex().Split(value).Where(s => s.Length > 0).ToList();
        if (segments.Count == 0) return value;
        return string.Concat(segments.Select(s => char.ToUpperInvariant(s[0]) + s[1..]));
    }

    /// <summary>Naive English singular: <c>policies</c> → <c>policy</c>, <c>users</c> → <c>user</c>, <c>access</c> unchanged.</summary>
    /// <param name="english">
    /// Also handle <c>-ches/-shes/-sses/-xes/-zes</c> (<c>branches</c> → <c>branch</c>), <c>-uses</c> (<c>statuses</c> →
    /// <c>status</c>) and leave words ending in <c>-us</c> or <c>-is</c> alone (<c>processingStatus</c>). Off, the rule is the
    /// PowerShell generator's, which existing nouns (Azure's <c>diskAccesse</c>) depend on.
    /// </param>
    public static string Singular(string plural, bool english = false)
    {
        if (string.IsNullOrEmpty(plural)) throw new ArgumentException("Cannot singularize an empty name.", nameof(plural));
        if (english)
        {
            if (plural.EndsWith("series", StringComparison.OrdinalIgnoreCase)) return plural;
            // An acronym, not a plural: dns, sms, secondary_dns, ReverseDns, edns.
            if (!plural.Any(c => "aeiouyAEIOUY".Contains(c)) || plural.EndsWith("dns", StringComparison.OrdinalIgnoreCase)) return plural;
            // An abbreviation whose only vowel is the y before its s: FortiManager's /sys.
            if (plural.EndsWith("ys", StringComparison.OrdinalIgnoreCase) && !plural.Any(c => "aeiouAEIOU".Contains(c))) return plural;
            if (plural.EndsWith("uses", StringComparison.OrdinalIgnoreCase)) return plural[..^2];
            if (EsRegex().IsMatch(plural)) return plural[..^2];
            if (plural.EndsWith("us", StringComparison.OrdinalIgnoreCase) || plural.EndsWith("is", StringComparison.OrdinalIgnoreCase)) return plural;
        }
        if (IesRegex().IsMatch(plural)) return plural[..^3] + "y";
        if (SRegex().IsMatch(plural) && !plural.EndsWith("ss", StringComparison.OrdinalIgnoreCase)) return plural[..^1];
        return plural;
    }

    /// <summary>
    /// Graph-style id parameter: <c>user-id</c> → <c>UserId</c> (a trailing <c>-id</c> dropped, the first letter capitalized, <c>Id</c> appended).
    /// </summary>
    public static string GraphIdParam(string raw)
    {
        var stem = raw.EndsWith("-id", StringComparison.OrdinalIgnoreCase) ? raw[..^3] : raw;
        if (stem.Length > 0 && char.IsAsciiLetterLower(stem[0])) stem = char.ToUpperInvariant(stem[0]) + stem[1..];
        return stem + "Id";
    }

    /// <summary>The <c>{name}</c> placeholders of a path template that are plain identifiers, distinct, in order.</summary>
    public static IReadOnlyList<string> PathParams(string template) =>
        PathParamRegex().Matches(template).Select(m => m.Groups[1].Value).Distinct().ToList();

    /// <summary>A C# identifier for a PowerShell-style name: invalid characters dropped, a leading digit prefixed, keywords escaped.</summary>
    public static string Identifier(string name)
    {
        var cleaned = new string(name.Where(c => char.IsLetterOrDigit(c) || c == '_').ToArray());
        if (cleaned.Length == 0) cleaned = "_";
        if (char.IsDigit(cleaned[0])) cleaned = "_" + cleaned;
        return cleaned;
    }

    /// <summary>A camelCase C# parameter name, escaped with <c>@</c> when it is a keyword.</summary>
    public static string CamelIdentifier(string name)
    {
        var id = Identifier(name);
        id = id.Length > 1 && char.IsUpper(id[0]) && char.IsUpper(id[1]) && !id.Skip(1).Any(char.IsLower)
            ? id.ToLowerInvariant()
            : char.ToLowerInvariant(id[0]) + id[1..];
        return CSharpKeywords.Contains(id) ? "@" + id : id;
    }

    /// <summary>A C# string literal.</summary>
    public static string Literal(string? value) => value is null
        ? "null"
        : "\"" + value.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\r", "\\r").Replace("\n", "\\n").Replace("\t", "\\t") + "\"";

    /// <summary>Text safe inside an XML doc comment, on one line.</summary>
    public static string XmlDoc(string? text) => text is null
        ? string.Empty
        : WhitespaceRegex().Replace(text.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;"), " ").Trim();

    /// <summary>PowerShell's common parameters - a generated parameter with one of these names would break the cmdlet.</summary>
    public static readonly IReadOnlySet<string> CommonParameters = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "Verbose", "Debug", "ErrorAction", "WarningAction", "InformationAction", "ProgressAction", "ErrorVariable", "WarningVariable",
        "InformationVariable", "OutVariable", "OutBuffer", "PipelineVariable", "WhatIf", "Confirm", "UseTransaction",
    };

    private static readonly HashSet<string> CSharpKeywords =
    [
        "abstract", "as", "base", "bool", "break", "byte", "case", "catch", "char", "checked", "class", "const", "continue", "decimal",
        "default", "delegate", "do", "double", "else", "enum", "event", "explicit", "extern", "false", "finally", "fixed", "float", "for",
        "foreach", "goto", "if", "implicit", "in", "int", "interface", "internal", "is", "lock", "long", "namespace", "new", "null",
        "object", "operator", "out", "override", "params", "private", "protected", "public", "readonly", "ref", "return", "sbyte",
        "sealed", "short", "sizeof", "stackalloc", "static", "string", "struct", "switch", "this", "throw", "true", "try", "typeof",
        "uint", "ulong", "unchecked", "unsafe", "ushort", "using", "virtual", "void", "volatile", "while",
    ];

    [GeneratedRegex("[^A-Za-z0-9]+")] private static partial Regex NonAlphanumericRegex();
    [GeneratedRegex("[a-z]ies$", RegexOptions.IgnoreCase)] private static partial Regex IesRegex();
    [GeneratedRegex("(ch|sh|ss|x|z)es$", RegexOptions.IgnoreCase)] private static partial Regex EsRegex();
    [GeneratedRegex("[a-z]s$", RegexOptions.IgnoreCase)] private static partial Regex SRegex();
    [GeneratedRegex(@"\{(\w+)\}")] private static partial Regex PathParamRegex();
    [GeneratedRegex(@"\s+")] private static partial Regex WhitespaceRegex();
}
