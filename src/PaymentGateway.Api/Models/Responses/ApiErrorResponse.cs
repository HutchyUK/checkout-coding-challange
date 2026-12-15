namespace PaymentGateway.Api.Models.Responses;

/// <summary>
/// Standard error response returned across all Payment Gateway endpoints.
/// </summary>
public class ApiErrorResponse
{
    /// <summary>
    /// A human-readable summary of the error.
    /// </summary>
    public string Message { get; set; } = string.Empty;

    /// <summary>
    /// Correlation identifier for tracing this request across logs.
    /// </summary>
    public string? CorrelationId { get; set; }
}
