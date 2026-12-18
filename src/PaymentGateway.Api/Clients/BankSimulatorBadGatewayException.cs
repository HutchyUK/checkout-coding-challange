using System.Net;

namespace PaymentGateway.Api.Clients;

/// <summary>
/// Exception thrown when the acquiring bank simulator returns a gateway/protocol error
/// (such as HTTP 400 Bad Request or an unreadable response body) rather than a transient outage.
/// </summary>
public sealed class BankSimulatorBadGatewayException : Exception
{
    /// <summary>
    /// Initializes a new instance of the <see cref="BankSimulatorBadGatewayException"/> class.
    /// </summary>
    /// <param name="message">The diagnostic error message.</param>
    /// <param name="statusCode">The HTTP status code returned by the bank simulator, if available.</param>
    /// <param name="innerException">The underlying exception, if any.</param>
    public BankSimulatorBadGatewayException(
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
