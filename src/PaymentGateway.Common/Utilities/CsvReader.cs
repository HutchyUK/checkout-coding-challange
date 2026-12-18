using System.Text;

namespace PaymentGateway.Common.Utilities;

/// <summary>
/// RFC 4180-compliant CSV parser supporting quoted fields, escaped quotes, and embedded newlines inside quotes.
/// </summary>
public static class CsvReader
{
    /// <summary>
    /// Parses CSV text into rows of string columns, skipping empty records outside quoted fields.
    /// </summary>
    /// <param name="csvContent">The raw CSV text.</param>
    /// <param name="hasHeaderRow">Whether the first non-empty record is a header row to skip.</param>
    /// <returns>The parsed data rows as arrays of trimmed field values.</returns>
    public static IReadOnlyList<string[]> Parse(string csvContent, bool hasHeaderRow = true)
    {
        if (string.IsNullOrWhiteSpace(csvContent))
        {
            return Array.Empty<string[]>();
        }

        var rows = new List<string[]>();
        var currentRow = new List<string>();
        var currentField = new StringBuilder();
        var inQuotes = false;
        var fieldWasQuoted = false;
        var skippedHeader = !hasHeaderRow;

        for (var i = 0; i < csvContent.Length; i++)
        {
            var c = csvContent[i];

            if (inQuotes)
            {
                if (c == '"')
                {
                    if (i + 1 < csvContent.Length && csvContent[i + 1] == '"')
                    {
                        currentField.Append('"');
                        i++;
                    }
                    else
                    {
                        inQuotes = false;
                    }
                }
                else
                {
                    currentField.Append(c);
                }

                continue;
            }

            if (c == '"' && currentField.Length == 0)
            {
                inQuotes = true;
                fieldWasQuoted = true;
            }
            else if (c == ',')
            {
                currentRow.Add(currentField.ToString().Trim());
                currentField.Clear();
                fieldWasQuoted = false;
            }
            else if (c is '\r' or '\n')
            {
                if (c == '\r' && i + 1 < csvContent.Length && csvContent[i + 1] == '\n')
                {
                    i++;
                }

                FinalizeRow(rows, currentRow, currentField, fieldWasQuoted, ref skippedHeader);
                fieldWasQuoted = false;
            }
            else
            {
                if (char.IsWhiteSpace(c) && currentField.Length == 0 && !fieldWasQuoted)
                {
                    // Skip leading whitespace before a potential opening quote (e.g., `, "123"`).
                    var nextNonWs = i + 1;
                    while (nextNonWs < csvContent.Length && csvContent[nextNonWs] is ' ' or '\t')
                    {
                        nextNonWs++;
                    }

                    if (nextNonWs < csvContent.Length && csvContent[nextNonWs] == '"')
                    {
                        i = nextNonWs - 1;
                        continue;
                    }
                }

                currentField.Append(c);
            }
        }

        FinalizeRow(rows, currentRow, currentField, fieldWasQuoted, ref skippedHeader);
        return rows;
    }

    private static void FinalizeRow(
        List<string[]> rows,
        List<string> currentRow,
        StringBuilder currentField,
        bool fieldWasQuoted,
        ref bool skippedHeader)
    {
        if (currentRow.Count == 0 && currentField.Length == 0 && !fieldWasQuoted)
        {
            return;
        }

        var trimmedField = currentField.ToString().Trim();
        currentField.Clear();

        if (currentRow.Count == 0 && string.IsNullOrEmpty(trimmedField) && !fieldWasQuoted)
        {
            return;
        }

        currentRow.Add(trimmedField);

        if (!skippedHeader)
        {
            skippedHeader = true;
            currentRow.Clear();
            return;
        }

        rows.Add(currentRow.ToArray());
        currentRow.Clear();
    }
}
