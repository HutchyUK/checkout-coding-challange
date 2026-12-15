using System.Net;

namespace PaymentGateway.Api.Clients;

/// <summary>
/// Exception thrown when the acquiring bank simulator is unavailable, timed out, or circuit-broken.
/// </summary>
public sealed class BankSimulatorUnavailableException : Exception
{
    /// <summary>
    /// Initializes a new instance of the <see cref="BankSimulatorUnavailableException"/> class.
    /// </summary>
    /// <param name="message">The diagnostic error message.</param>
    /// <param name="statusCode">The HTTP status code returned by the bank simulator, if available.</param>
    /// <param name="retryAfterSeconds">Optional retry-after hint in seconds (e.g., when circuit breaker is open).</param>
    /// <param name="innerException">The underlying exception, if any.</param>
    public BankSimulatorUnavailableException(
        string message,
        HttpStatusCode? statusCode = null,
        int? retryAfterSeconds = null,
        Exception? innerException = null)
        : base(message, innerException)
    {
        StatusCode = statusCode;
        RetryAfterSeconds = retryAfterSeconds;
    }

    /// <summary>
    /// Gets the HTTP status code returned by the acquiring bank simulator, if any.
    /// </summary>
    public HttpStatusCode? StatusCode { get; }

    /// <summary>
    /// Gets the suggested retry delay in seconds, if applicable.
    /// </summary>
    public int? RetryAfterSeconds { get; }
}
