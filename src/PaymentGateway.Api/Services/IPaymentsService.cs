using PaymentGateway.Api.Models.Domain;
using PaymentGateway.Api.Models.Requests;
using PaymentGateway.Api.Models.Responses;
using PaymentGateway.Common.Models;

namespace PaymentGateway.Api.Services;

/// <summary>
/// Service abstraction for processing and retrieving merchant-scoped card payments.
/// </summary>
public interface IPaymentsService
{
    /// <summary>
    /// Processes a validated card payment through the acquiring bank with optional idempotency
    /// and duplicate payment protection.
    /// </summary>
    /// <param name="request">The validated payment request.</param>
    /// <param name="idempotencyKey">Optional merchant-supplied idempotency key.</param>
    /// <param name="merchantId">The owning merchant identifier.</param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>The processing result including replay indicator.</returns>
    Task<ProcessPaymentResult> ProcessPaymentAsync(
        PostPaymentRequest request,
        string? idempotencyKey = null,
        string merchantId = Payment.DefaultMerchantId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Retrieves the details of a previously processed payment within the specified merchant scope.
    /// </summary>
    /// <param name="id">The unique payment identifier.</param>
    /// <param name="merchantId">The owning merchant identifier.</param>
    /// <returns>The payment details, or <c>null</c> if no payment exists in the merchant's scope.</returns>
    GetPaymentResponse? GetPayment(Guid id, string merchantId = Payment.DefaultMerchantId);

    /// <summary>
    /// Retrieves a paginated, filtered list of previously processed payments for the specified merchant.
    /// </summary>
    /// <param name="query">Filter and pagination parameters.</param>
    /// <param name="merchantId">The owning merchant identifier.</param>
    /// <returns>A paginated response of masked payment details.</returns>
    PagedResponse<GetPaymentResponse> GetPayments(
        PaymentQueryParameters query,
        string merchantId = Payment.DefaultMerchantId);
}
