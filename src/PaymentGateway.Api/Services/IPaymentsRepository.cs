using PaymentGateway.Api.Models.Domain;
using PaymentGateway.Api.Models.Requests;

namespace PaymentGateway.Api.Services;

/// <summary>
/// Repository abstraction for storing, querying, and retrieving processed payments.
/// </summary>
public interface IPaymentsRepository
{
    /// <summary>
    /// Persists a processed payment.
    /// </summary>
    /// <param name="payment">The payment to store.</param>
    void Add(Payment payment);

    /// <summary>
    /// Removes a payment by its identifier (used for atomic batch rollback).
    /// </summary>
    /// <param name="id">The payment identifier to remove.</param>
    void Remove(Guid id);

    /// <summary>
    /// Retrieves a payment by its unique identifier.
    /// </summary>
    /// <param name="id">The payment identifier.</param>
    /// <returns>The stored <see cref="Payment"/>, or <c>null</c> if not found.</returns>
    Payment? Get(Guid id);

    /// <summary>
    /// Checks whether an authorized payment with the same SHA-256 fingerprint exists at or after <paramref name="sinceUtc"/>.
    /// </summary>
    /// <param name="fingerprint">The deterministic SHA-256 payment fingerprint.</param>
    /// <param name="sinceUtc">The start of the duplicate detection window (UTC).</param>
    /// <returns><c>true</c> if a recent matching authorized payment exists; otherwise <c>false</c>.</returns>
    bool HasRecentAuthorizedDuplicate(string fingerprint, DateTimeOffset sinceUtc);

    /// <summary>
    /// Queries stored payments with optional filtering and pagination, ordered newest first.
    /// </summary>
    /// <param name="query">The filter and pagination parameters.</param>
    /// <returns>A <see cref="PaymentQueryResult"/> containing the current page of matching payments and total matching count.</returns>
    PaymentQueryResult Query(PaymentQueryParameters query);
}
