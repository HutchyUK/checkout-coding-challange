namespace PaymentGateway.Api.Services;

/// <summary>
/// Exception thrown when heuristic duplicate protection blocks an identical unkeyed payment request
/// within the configured duplicate window.
/// </summary>
public sealed class DuplicatePaymentException : Exception
{
    /// <summary>
    /// Initializes a new instance of the <see cref="DuplicatePaymentException"/> class.
    /// </summary>
    public DuplicatePaymentException()
        : base("A matching authorized payment was recently processed. Supply a unique Idempotency-Key to submit an intentional repeat payment.")
    {
    }
}
