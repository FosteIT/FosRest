using System.Net;
using System.Text.RegularExpressions;

namespace FosRest.Generator.Emit;

/// <summary>
/// Spec descriptions are Markdown with HTML mixed in; help text and doc comments are plain paragraphs. Every spec text
/// goes through <see cref="ToPlain"/> on its way into either, so no vendor needs rules of its own.
/// </summary>
internal static partial class Markdown
{
    /// <summary>The longest code sample kept, as a paragraph of its own; longer or multi-line ones are left to the online docs.</summary>
    private const int MaxKeptCodeLength = 160;

    /// <summary>
    /// Plain text, paragraphs separated by blank lines:
    /// <list type="bullet">
    /// <item>HTML: <c>&lt;br&gt;</c>, <c>&lt;p&gt;</c> and list items break lines, <c>&lt;a href&gt;</c> becomes "text (url)", other tags go, entities are decoded.</item>
    /// <item>Code blocks (fenced, or <c>&lt;pre&gt;</c>): a one-line sample stays as its own paragraph, anything longer goes.</item>
    /// <item>Tables: one paragraph per row, "first cell: the rest", after a "Column / Column:" header line.</item>
    /// <item>List items each get a paragraph; <c>[text](url)</c> becomes "text (url)"; <c>**</c>, <c>__</c> and backticks go.</item>
    /// </list>
    /// </summary>
    public static string ToPlain(string text)
    {
        text = text.Replace("\r", "");
        text = PreRegex().Replace(text, m => CodeBlock(WebUtility.HtmlDecode(TagRegex().Replace(m.Groups[1].Value, "")), Introduced(m)));
        text = FenceRegex().Replace(text, m => CodeBlock(m.Groups[1].Value, Introduced(m)));
        text = AnchorRegex().Replace(text, m => Link(TagRegex().Replace(m.Groups[2].Value, ""), m.Groups[1].Value));
        text = BreakRegex().Replace(text, "\n\n");
        text = ListItemTagRegex().Replace(text, "\n\n- ");
        text = TagRegex().Replace(text, "");
        text = WebUtility.HtmlDecode(text);

        var lines = text.Split('\n');
        var output = new List<string>();
        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i];
            if (line.TrimStart().StartsWith('|'))
            {
                var rows = new List<string[]>();
                for (; i < lines.Length && lines[i].TrimStart().StartsWith('|'); i++)
                {
                    var cells = lines[i].Trim().Trim('|').Split('|').Select(c => c.Trim()).ToArray();
                    if (!cells.All(c => SeparatorRegex().IsMatch(c))) rows.Add(cells);
                }
                i--;
                // The header names the columns; each row reads "first cell: the rest".
                var header = rows.Count > 1 ? rows[0] : null;
                output.Add("");
                if (header is not null) output.Add(string.Join(" / ", header.Where(c => c.Length > 0)) + ":");
                foreach (var row in rows.Skip(header is null ? 0 : 1))
                {
                    output.Add("");
                    var rest = row.Skip(1).Where(c => c.Length > 0).ToList();
                    output.Add(rest.Count == 0 ? row[0] : $"{row[0]}: {string.Join("; ", rest)}");
                }
                output.Add("");
            }
            else if (ListItemRegex().IsMatch(line))
            {
                // A list item is a paragraph of its own, or the items would run together.
                output.Add("");
                output.Add("- " + ListItemRegex().Replace(line, "").Trim());
            }
            else
            {
                output.Add(line);
            }
        }

        var plain = string.Join("\n", output);
        plain = LinkRegex().Replace(plain, m => Link(m.Groups[1].Value, m.Groups[2].Value));
        plain = EmphasisRegex().Replace(plain, "");
        plain = UnderscoreEmphasisRegex().Replace(plain, "$1");
        return BlankLinesRegex().Replace(plain, "\n\n").Trim();
    }

    /// <summary>The paragraphs of <see cref="ToPlain"/>'s result, each on one line.</summary>
    public static IEnumerable<string> Paragraphs(string text) =>
        ParagraphRegex().Split(ToPlain(text)).Select(p => WhitespaceRegex().Replace(p, " ").Trim()).Where(p => p.Length > 0);

    /// <summary>
    /// All of <see cref="ToPlain"/>'s result on one line - for a parameter or property description. A list reads
    /// "a, b, c", not "- a - b - c".
    /// </summary>
    public static string OneLine(string text)
    {
        var parts = new List<string>();
        var inList = false;
        foreach (var paragraph in Paragraphs(text))
        {
            var item = paragraph.StartsWith("- ", StringComparison.Ordinal);
            if (item && inList) parts[^1] += ", " + paragraph[2..];
            else parts.Add(item ? paragraph[2..] : paragraph);
            inList = item;
        }
        return string.Join(" ", parts);
    }

    /// <summary>
    /// The first sentence of the first paragraph, ending in a full stop - a synopsis from spec text. Null when the
    /// text has none to give.
    /// </summary>
    public static string? FirstSentence(string text)
    {
        var first = Paragraphs(text).FirstOrDefault();
        if (first is null || first.StartsWith("- ", StringComparison.Ordinal)) return null;
        var end = SentenceEndRegex().Match(first);
        var sentence = (end.Success ? first[..(end.Index + 1)] : first).Trim().TrimEnd(':');
        if (sentence.Length == 0) return null;
        sentence = char.ToUpperInvariant(sentence[0]) + sentence[1..];
        return sentence.EndsWith('.') || sentence.EndsWith('!') || sentence.EndsWith('?') ? sentence : sentence + ".";
    }

    // A long sample goes; if the text said "looks like below:", it says where the sample is instead.
    private static string CodeBlock(string code, bool introduced)
    {
        var lines = code.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).ToList();
        if (lines.Count == 1 && lines[0].Length <= MaxKeptCodeLength) return $"\n\n{lines[0]}\n\n";
        return introduced ? "\n\n(The example is in the online documentation.)\n\n" : "\n\n";
    }

    private static bool Introduced(Match m) => m.Result("$`").TrimEnd().EndsWith(':');

    // A link relative to the vendor's docs site means nothing in a terminal: keep its text only.
    private static string Link(string label, string url) =>
        !Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https") || label.Trim() == url ? label : $"{label} ({url})";

    [GeneratedRegex(@"```[^\n]*\n(.*?)(```|$)", RegexOptions.Singleline)] private static partial Regex FenceRegex();
    [GeneratedRegex(@"<pre[^>]*>(.*?)</pre>", RegexOptions.Singleline | RegexOptions.IgnoreCase)] private static partial Regex PreRegex();
    [GeneratedRegex("<a\\s[^>]*href=[\"']([^\"']+)[\"'][^>]*>(.*?)</a>", RegexOptions.Singleline | RegexOptions.IgnoreCase)] private static partial Regex AnchorRegex();
    [GeneratedRegex(@"<br\s*/?>|</?p\s*/?>", RegexOptions.IgnoreCase)] private static partial Regex BreakRegex();
    [GeneratedRegex(@"<li[^>]*>", RegexOptions.IgnoreCase)] private static partial Regex ListItemTagRegex();
    [GeneratedRegex(@"</?[a-zA-Z][^<>]*>")] private static partial Regex TagRegex();
    [GeneratedRegex(@"^\s*([-*+]|\d+\.)\s+")] private static partial Regex ListItemRegex();
    [GeneratedRegex(@"^:?-{2,}:?$")] private static partial Regex SeparatorRegex();
    [GeneratedRegex(@"\[([^\]]+)\]\(([^)\s]+)\)")] private static partial Regex LinkRegex();
    [GeneratedRegex(@"\*\*|__|`")] private static partial Regex EmphasisRegex();
    [GeneratedRegex(@"(?<!\w)_(?=\S)([^_\n]+?)(?<=\S)_(?!\w)")] private static partial Regex UnderscoreEmphasisRegex();
    [GeneratedRegex(@"\n\s*\n(\s*\n)*")] private static partial Regex BlankLinesRegex();
    [GeneratedRegex(@"\n\s*\n")] private static partial Regex ParagraphRegex();
    [GeneratedRegex(@"\s+")] private static partial Regex WhitespaceRegex();
    [GeneratedRegex(@"[.!?](\s|$)")] private static partial Regex SentenceEndRegex();
}
