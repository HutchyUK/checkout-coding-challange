namespace PaymentGateway.Api.Models.Responses;

/// <summary>
/// Response returned after a payment has been processed by the acquiring bank.
/// </summary>
public class PostPaymentResponse
{
    /// <summary>
    /// Unique identifier of the created payment.
    /// </summary>
    public Guid Id { get; set; }

    /// <summary>
    /// Processing status of the payment (<see cref="PaymentStatus.Authorized"/> or <see cref="PaymentStatus.Declined"/>).
    /// </summary>
    public PaymentStatus Status { get; set; }

    /// <summary>
    /// Last four digits of the card number used for the payment, preserved as a 4-character string (including leading zeros).
    /// </summary>
    /// <example>0041</example>
    public string CardNumberLastFour { get; set; } = string.Empty;

    /// <summary>
    /// Card expiry month (1-12).
    /// </summary>
    public int ExpiryMonth { get; set; }

    /// <summary>
    /// Card expiry year.
    /// </summary>
    public int ExpiryYear { get; set; }

    /// <summary>
    /// Three-character ISO 4217 currency code.
    /// </summary>
    public string Currency { get; set; } = string.Empty;

    /// <summary>
    /// Payment amount in minor currency units.
    /// </summary>
    public int Amount { get; set; }
}
