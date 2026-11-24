using System.Text.RegularExpressions;

namespace FosRest.Generator.Emit;

/// <summary>Spec descriptions are Markdown; help text is plain paragraphs. Tables, links and emphasis made readable.</summary>
internal static partial class Markdown
{
    /// <summary>
    /// Plain text with paragraphs separated by blank lines: a table becomes one paragraph per row (<c>Operator: With read
    /// permission ...</c>), <c>[text](url)</c> becomes <c>text (url)</c>, and <c>**</c>, <c>__</c> and backticks go.
    /// </summary>
    public static string ToPlain(string text)
    {
        var lines = text.Replace("\r", "").Split('\n');
        var output = new List<string>();
        for (var i = 0; i < lines.Length; i++)
        {
            if (!lines[i].TrimStart().StartsWith('|'))
            {
                output.Add(lines[i]);
                continue;
            }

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

        var plain = string.Join("\n", output);
        plain = LinkRegex().Replace(plain, m => m.Groups[1].Value == m.Groups[2].Value ? m.Groups[2].Value : $"{m.Groups[1].Value} ({m.Groups[2].Value})");
        return EmphasisRegex().Replace(plain, "");
    }

    [GeneratedRegex(@"^:?-{2,}:?$")] private static partial Regex SeparatorRegex();
    [GeneratedRegex(@"\[([^\]]+)\]\(([^)\s]+)\)")] private static partial Regex LinkRegex();
    [GeneratedRegex(@"\*\*|__|`")] private static partial Regex EmphasisRegex();
}
