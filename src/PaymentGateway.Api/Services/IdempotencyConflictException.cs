namespace PaymentGateway.Api.Services;

/// <summary>
/// Exception thrown when an <c>Idempotency-Key</c> is reused with a different payment request payload.
/// </summary>
public sealed class IdempotencyConflictException : Exception
{
    /// <summary>
    /// Initializes a new instance of the <see cref="IdempotencyConflictException"/> class.
    /// </summary>
    /// <param name="idempotencyKey">The conflicting idempotency key.</param>
    public IdempotencyConflictException(string idempotencyKey)
        : base($"Idempotency-Key '{idempotencyKey}' was already used with a different payment request payload.")
    {
        IdempotencyKey = idempotencyKey;
    }

    /// <summary>
    /// Gets the conflicting idempotency key.
    /// </summary>
    public string IdempotencyKey { get; }
}
