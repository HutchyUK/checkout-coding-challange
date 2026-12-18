using PaymentGateway.Api.Models.Domain;
using PaymentGateway.Api.Models.Requests;
using PaymentGateway.Api.Models.Responses;

namespace PaymentGateway.Api.Services;

/// <summary>
/// Represents a pre-parsed CSV payment batch so the caller can enforce batch size limits and
/// item-weighted rate limits without parsing the CSV payload twice.
/// </summary>
public sealed class ParsedCsvBatch
{
    internal ParsedCsvBatch(IReadOnlyList<ParsedBatchItem> items)
    {
        Items = items;
    }

    internal IReadOnlyList<ParsedBatchItem> Items { get; }

    /// <summary>
    /// Gets the number of data rows parsed from the CSV payload.
    /// </summary>
    public int Count => Items.Count;
}

/// <summary>
/// Service abstraction for batch payment import via JSON or CSV.
/// </summary>
public interface IPaymentBatchService
{
    /// <summary>
    /// Parses CSV content once into a <see cref="ParsedCsvBatch"/> for pre-flight validation and import.
    /// </summary>
    /// <param name="csvContent">The raw CSV text.</param>
    /// <returns>The parsed CSV batch.</returns>
    ParsedCsvBatch ParseCsv(string csvContent);

    /// <summary>
    /// Imports a batch of payment requests with configurable fail-fast or partial-success semantics.
    /// </summary>
    /// <param name="requests">The payment requests to import.</param>
    /// <param name="failOnError">
    /// When <c>true</c>, upfront validation failures abort before calling the bank; mid-batch failures halt remaining
    /// items while preserving any payments already processed by the acquiring bank.
    /// </param>
    /// <param name="merchantId">The owning merchant identifier.</param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>A summary of the batch import outcome and per-item results.</returns>
    Task<ImportPaymentsResponse> ImportPaymentsAsync(
        IReadOnlyList<PostPaymentRequest> requests,
        bool failOnError,
        string merchantId = Payment.DefaultMerchantId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Imports a pre-parsed CSV payment batch with configurable fail-fast or partial-success semantics.
    /// </summary>
    /// <param name="batch">The pre-parsed CSV batch returned by <see cref="ParseCsv"/>.</param>
    /// <param name="failOnError">
    /// When <c>true</c>, upfront parse/validation failures abort before calling the bank; mid-batch failures halt
    /// remaining items while preserving any payments already processed by the acquiring bank.
    /// </param>
    /// <param name="merchantId">The owning merchant identifier.</param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>A summary of the batch import outcome and per-item results.</returns>
    Task<ImportPaymentsResponse> ImportPaymentsAsync(
        ParsedCsvBatch batch,
        bool failOnError,
        string merchantId = Payment.DefaultMerchantId,
        CancellationToken cancellationToken = default);
}
