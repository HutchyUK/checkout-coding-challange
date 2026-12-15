using System.Globalization;

using PaymentGateway.Api.Models.Requests;
using PaymentGateway.Common.Utilities;

namespace PaymentGateway.Api.Services;

/// <summary>
/// Represents a single parsed item in a batch import, capturing either a mapped request or a row-level parse error.
/// </summary>
internal sealed record ParsedBatchItem(int Index, PostPaymentRequest? Request, string? ParseError);

/// <summary>
/// Parses CSV payment batch payloads into <see cref="ParsedBatchItem"/> entries.
/// </summary>
internal static class CsvPaymentParser
{
    private const int ExpectedColumnCount = 6;

    public static IReadOnlyList<ParsedBatchItem> Parse(string csvContent)
    {
        var rows = CsvReader.Parse(csvContent, hasHeaderRow: true);
        var items = new List<ParsedBatchItem>(rows.Count);

        for (var i = 0; i < rows.Count; i++)
        {
            var row = rows[i];
            if (row.Length != ExpectedColumnCount)
            {
                items.Add(new ParsedBatchItem(
                    i,
                    null,
                    $"Expected {ExpectedColumnCount} CSV columns (CardNumber,ExpiryMonth,ExpiryYear,Currency,Amount,Cvv) but found {row.Length}."));
                continue;
            }

            if (!int.TryParse(row[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var expiryMonth))
            {
                items.Add(new ParsedBatchItem(i, null, $"Invalid ExpiryMonth value '{row[1]}'."));
                continue;
            }

            if (!int.TryParse(row[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out var expiryYear))
            {
                items.Add(new ParsedBatchItem(i, null, $"Invalid ExpiryYear value '{row[2]}'."));
                continue;
            }

            if (!int.TryParse(row[4], NumberStyles.Integer, CultureInfo.InvariantCulture, out var amount))
            {
                items.Add(new ParsedBatchItem(i, null, $"Invalid Amount value '{row[4]}'."));
                continue;
            }

            items.Add(new ParsedBatchItem(
                i,
                new PostPaymentRequest
                {
                    CardNumber = row[0],
                    ExpiryMonth = expiryMonth,
                    ExpiryYear = expiryYear,
                    Currency = row[3],
                    Amount = amount,
                    Cvv = row[5]
                },
                null));
        }

        return items;
    }
}
