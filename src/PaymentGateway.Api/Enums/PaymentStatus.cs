namespace PaymentGateway.Api.Models;

/// <summary>
/// Represents the processing outcome of a payment request.
/// </summary>
public enum PaymentStatus
{
    /// <summary>
    /// The payment was authorized by the acquiring bank.
    /// </summary>
    Authorized,

    /// <summary>
    /// The payment was declined by the acquiring bank.
    /// </summary>
    Declined,

    /// <summary>
    /// The payment request failed validation and was rejected before contacting the acquiring bank.
    /// </summary>
    Rejected
}
