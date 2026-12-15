using PaymentGateway.Api.Models.Requests;
using PaymentGateway.Api.Models.Responses;
using PaymentGateway.Common.Models;

namespace PaymentGateway.Api.Services;

/// <summary>
/// Service abstraction for processing, querying, importing, and retrieving card payments.
/// </summary>
public interface IPaymentsService
{
    /// <summary>
    /// Processes a validated card payment through the acquiring bank with optional idempotency
    /// and duplicate payment protection.
    /// </summary>
    /// <param name="request">The validated payment request.</param>
    /// <param name="idempotencyKey">Optional merchant-supplied idempotency key.</param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>The processing result including replay and duplicate flags.</returns>
    Task<ProcessPaymentResult> ProcessPaymentAsync(
        PostPaymentRequest request,
        string? idempotencyKey = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Retrieves the details of a previously processed payment.
    /// </summary>
    /// <param name="id">The unique payment identifier.</param>
    /// <returns>The payment details, or <c>null</c> if no payment exists with the specified identifier.</returns>
    GetPaymentResponse? GetPayment(Guid id);

    /// <summary>
    /// Retrieves a paginated, filtered list of previously processed payments.
    /// </summary>
    /// <param name="query">Filter and pagination parameters.</param>
    /// <returns>A paginated response of masked payment details.</returns>
    PagedResponse<GetPaymentResponse> GetPayments(PaymentQueryParameters query);

    /// <summary>
    /// Imports a batch of payment requests with configurable fail-fast or partial-success semantics.
    /// </summary>
    /// <param name="requests">The payment requests to import.</param>
    /// <param name="failOnError">When <c>true</c>, any validation or processing failure rolls back the entire batch.</param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>A summary of the batch import outcome and per-item results.</returns>
    Task<ImportPaymentsResponse> ImportPaymentsAsync(
        IReadOnlyList<PostPaymentRequest> requests,
        bool failOnError,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Imports a batch of payment requests from CSV content (columns: CardNumber,ExpiryMonth,ExpiryYear,Currency,Amount,Cvv).
    /// </summary>
    /// <param name="csvContent">The raw CSV text.</param>
    /// <param name="failOnError">When <c>true</c>, any parse, validation, or processing failure rolls back the entire batch.</param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>A summary of the batch import outcome and per-item results.</returns>
    Task<ImportPaymentsResponse> ImportPaymentsFromCsvAsync(
        string csvContent,
        bool failOnError,
        CancellationToken cancellationToken = default);
}
