using PaymentGateway.Api.Models.Domain;
using PaymentGateway.Api.Models.Requests;
using PaymentGateway.Api.Models.Responses;

namespace PaymentGateway.Api.Services;

/// <summary>
/// Service abstraction for batch payment import via JSON or CSV.
/// </summary>
public interface IPaymentBatchService
{
    /// <summary>
    /// Parses CSV content into batch items for pre-flight count and rate-limit validation.
    /// </summary>
    /// <param name="csvContent">The raw CSV text.</param>
    /// <returns>The number of data rows parsed from the CSV.</returns>
    int CountCsvItems(string csvContent);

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
    /// Imports a batch of payment requests from CSV content (columns: CardNumber,ExpiryMonth,ExpiryYear,Currency,Amount,Cvv).
    /// </summary>
    /// <param name="csvContent">The raw CSV text.</param>
    /// <param name="failOnError">
    /// When <c>true</c>, upfront parse/validation failures abort before calling the bank; mid-batch failures halt
    /// remaining items while preserving any payments already processed by the acquiring bank.
    /// </param>
    /// <param name="merchantId">The owning merchant identifier.</param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>A summary of the batch import outcome and per-item results.</returns>
    Task<ImportPaymentsResponse> ImportPaymentsFromCsvAsync(
        string csvContent,
        bool failOnError,
        string merchantId = Payment.DefaultMerchantId,
        CancellationToken cancellationToken = default);
}
