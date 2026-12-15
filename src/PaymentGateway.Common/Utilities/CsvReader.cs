using System.Text;

namespace PaymentGateway.Common.Utilities;

/// <summary>
/// Lightweight CSV parser supporting optional quoted fields and header rows.
/// </summary>
public static class CsvReader
{
    /// <summary>
    /// Parses CSV text into rows of string columns, skipping empty lines.
    /// </summary>
    /// <param name="csvContent">The raw CSV text.</param>
    /// <param name="hasHeaderRow">Whether the first non-empty line is a header row to skip.</param>
    /// <returns>The parsed data rows as arrays of trimmed field values.</returns>
    public static IReadOnlyList<string[]> Parse(string csvContent, bool hasHeaderRow = true)
    {
        if (string.IsNullOrWhiteSpace(csvContent))
        {
            return Array.Empty<string[]>();
        }

        var rows = new List<string[]>();
        using var reader = new StringReader(csvContent);
        var skippedHeader = !hasHeaderRow;

        while (reader.ReadLine() is { } line)
        {
            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            if (!skippedHeader)
            {
                skippedHeader = true;
                continue;
            }

            rows.Add(ParseLine(line));
        }

        return rows;
    }

    private static string[] ParseLine(string line)
    {
        var fields = new List<string>();
        var current = new StringBuilder();
        var inQuotes = false;

        for (var i = 0; i < line.Length; i++)
        {
            var c = line[i];

            if (inQuotes)
            {
                if (c == '"' && i + 1 < line.Length && line[i + 1] == '"')
                {
                    current.Append('"');
                    i++;
                }
                else if (c == '"')
                {
                    inQuotes = false;
                }
                else
                {
                    current.Append(c);
                }
            }
            else if (c == '"')
            {
                inQuotes = true;
            }
            else if (c == ',')
            {
                fields.Add(current.ToString().Trim());
                current.Clear();
            }
            else
            {
                current.Append(c);
            }
        }

        fields.Add(current.ToString().Trim());
        return fields.ToArray();
    }
}
