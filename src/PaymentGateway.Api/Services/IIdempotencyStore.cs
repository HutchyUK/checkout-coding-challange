using PaymentGateway.Api.Models.Responses;

namespace PaymentGateway.Api.Services;

/// <summary>
/// Result of executing a payment operation with optional idempotency protection.
/// </summary>
/// <param name="Response">The payment response.</param>
/// <param name="IsReplayed">True if the response was replayed from an earlier identical idempotent request.</param>
/// <param name="IsDuplicateDeclined">True if the payment was declined due to duplicate payment detection.</param>
public sealed record ProcessPaymentResult(
    PostPaymentResponse Response,
    bool IsReplayed = false,
    bool IsDuplicateDeclined = false);

/// <summary>
/// Thread-safe store for idempotent payment request deduplication.
/// </summary>
public interface IIdempotencyStore
{
    /// <summary>
    /// Executes <paramref name="action"/> at most once for a given <paramref name="idempotencyKey"/>.
    /// Replays the cached response when the same key and request hash are presented again,
    /// or throws <see cref="IdempotencyConflictException"/> if the key is reused with a different request hash.
    /// </summary>
    /// <param name="idempotencyKey">The merchant-supplied idempotency key.</param>
    /// <param name="requestHash">Deterministic SHA-256 hash of the payment request payload.</param>
    /// <param name="action">The factory delegate that processes the payment on first execution.</param>
    /// <param name="cancellationToken">A token to cancel waiting for the per-key lock.</param>
    /// <returns>The processed or replayed payment result.</returns>
    Task<ProcessPaymentResult> ExecuteAsync(
        string idempotencyKey,
        string requestHash,
        Func<Task<ProcessPaymentResult>> action,
        CancellationToken cancellationToken = default);
}
