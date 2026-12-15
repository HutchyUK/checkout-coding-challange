namespace PaymentGateway.Api.Models.Responses;

/// <summary>
/// Error response returned when a payment request is rejected due to validation failures.
/// </summary>
public class RejectedPaymentResponse : ApiErrorResponse
{
    /// <summary>
    /// Payment status indicating the request was rejected before contacting the acquiring bank.
    /// </summary>
    public PaymentStatus Status { get; set; } = PaymentStatus.Rejected;

    /// <summary>
    /// Validation errors keyed by field name.
    /// </summary>
    public IDictionary<string, string[]> Errors { get; set; } = new Dictionary<string, string[]>();
}
