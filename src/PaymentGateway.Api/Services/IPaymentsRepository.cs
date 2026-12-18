using PaymentGateway.Api.Models.Domain;
using PaymentGateway.Api.Models.Requests;

namespace PaymentGateway.Api.Services;

/// <summary>
/// Append-only repository abstraction for storing, querying, and retrieving merchant-scoped processed payments.
/// </summary>
public interface IPaymentsRepository
{
    /// <summary>
    /// Persists a processed payment.
    /// </summary>
    /// <param name="payment">The payment to store.</param>
    void Add(Payment payment);

    /// <summary>
    /// Retrieves a payment by its unique identifier within the specified merchant scope.
    /// </summary>
    /// <param name="id">The payment identifier.</param>
    /// <param name="merchantId">The owning merchant identifier.</param>
    /// <returns>The stored <see cref="Payment"/>, or <c>null</c> if not found in the merchant's scope.</returns>
    Payment? Get(Guid id, string merchantId = Payment.DefaultMerchantId);

    /// <summary>
    /// Queries stored payments for the specified merchant with optional filtering and pagination, ordered newest first.
    /// </summary>
    /// <param name="query">The filter and pagination parameters.</param>
    /// <param name="merchantId">The owning merchant identifier.</param>
    /// <returns>A <see cref="PaymentQueryResult"/> containing the current page of matching payments and total matching count.</returns>
    PaymentQueryResult Query(PaymentQueryParameters query, string merchantId = Payment.DefaultMerchantId);
}
