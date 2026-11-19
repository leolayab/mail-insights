using System.Text;

namespace MailInsights.Evals;

/// <summary>
/// Renders a padded pipe table: valid Markdown for report-latest.md and readable as-is in a terminal.
/// Pipes and line breaks inside cells are escaped so a cell can never break the table.
/// </summary>
public static class TextTable
{
    public static string Render(IReadOnlyList<string> headers, IEnumerable<IReadOnlyList<string>> rows)
    {
        ArgumentNullException.ThrowIfNull(headers);
        ArgumentNullException.ThrowIfNull(rows);

        var cells = rows.ToList().Select(r => r.Select(Clean).ToList()).ToList();
        var widths = headers
            .Select((h, i) => Math.Max(3, Math.Max(h.Length, cells.Count == 0 ? 0 : cells.Max(r => i < r.Count ? r[i].Length : 0))))
            .ToList();

        var sb = new StringBuilder();
        Line(sb, headers.Select(Clean).ToList(), widths);
        sb.Append('|');
        foreach (var width in widths)
        {
            sb.Append(' ').Append(new string('-', width)).Append(" |");
        }

        sb.AppendLine();
        foreach (var row in cells)
        {
            Line(sb, row, widths);
        }

        return sb.ToString();
    }

    private static void Line(StringBuilder sb, IReadOnlyList<string> row, IReadOnlyList<int> widths)
    {
        sb.Append('|');
        for (var i = 0; i < widths.Count; i++)
        {
            sb.Append(' ').Append((i < row.Count ? row[i] : string.Empty).PadRight(widths[i])).Append(" |");
        }

        sb.AppendLine();
    }

    private static string Clean(string? cell) =>
        (cell ?? string.Empty).Replace("|", "\\|", StringComparison.Ordinal).Replace("\r", " ", StringComparison.Ordinal).Replace("\n", " ", StringComparison.Ordinal);
}
