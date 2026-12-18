using PaymentGateway.Api.Models.Domain;
using PaymentGateway.Api.Models.Responses;

namespace PaymentGateway.Api.Services;

/// <summary>
/// Result of executing a payment operation with optional idempotency protection.
/// </summary>
/// <param name="Response">The payment response.</param>
/// <param name="IsReplayed">True if the response was replayed from an earlier identical idempotent request.</param>
public sealed record ProcessPaymentResult(
    PostPaymentResponse Response,
    bool IsReplayed = false);

/// <summary>
/// Thread-safe store for idempotent payment request deduplication.
/// </summary>
public interface IIdempotencyStore
{
    /// <summary>
    /// Executes <paramref name="action"/> at most once for a given merchant and <paramref name="idempotencyKey"/>.
    /// Replays the cached response when the same key and request hash are presented again within TTL,
    /// throws <see cref="IdempotencyConflictException"/> if the key is reused with a different request hash,
    /// and guards against blind retries after an ambiguous upstream bank timeout.
    /// </summary>
    /// <param name="idempotencyKey">The merchant-supplied idempotency key.</param>
    /// <param name="requestHash">Keyed HMAC-SHA256 digest of the payment request payload.</param>
    /// <param name="action">The factory delegate that processes the payment on first execution.</param>
    /// <param name="merchantId">The owning merchant identifier for tenant isolation.</param>
    /// <param name="cancellationToken">A token to cancel waiting for the per-key lock.</param>
    /// <returns>The processed or replayed payment result.</returns>
    Task<ProcessPaymentResult> ExecuteAsync(
        string idempotencyKey,
        string requestHash,
        Func<Task<ProcessPaymentResult>> action,
        string merchantId = Payment.DefaultMerchantId,
        CancellationToken cancellationToken = default);
}
