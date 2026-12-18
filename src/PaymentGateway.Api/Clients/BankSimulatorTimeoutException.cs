using System.Net;

namespace PaymentGateway.Api.Clients;

/// <summary>
/// Exception thrown when a request to the acquiring bank simulator times out, leaving the payment outcome unknown.
/// </summary>
public sealed class BankSimulatorTimeoutException : Exception
{
    /// <summary>
    /// Initializes a new instance of the <see cref="BankSimulatorTimeoutException"/> class.
    /// </summary>
    /// <param name="message">The diagnostic error message.</param>
    /// <param name="statusCode">The HTTP status code returned by the bank simulator, if available.</param>
    /// <param name="innerException">The underlying exception, if any.</param>
    public BankSimulatorTimeoutException(
        string message,
        HttpStatusCode? statusCode = null,
        Exception? innerException = null)
        : base(message, innerException)
    {
        StatusCode = statusCode;
    }

    /// <summary>
    /// Gets the HTTP status code returned by the acquiring bank simulator, if any.
    /// </summary>
    public HttpStatusCode? StatusCode { get; }
}
