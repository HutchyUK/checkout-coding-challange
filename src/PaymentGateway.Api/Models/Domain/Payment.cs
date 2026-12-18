namespace PaymentGateway.Api.Models.Domain;

/// <summary>
/// Internal domain representation of a processed payment stored by the gateway.
/// </summary>
public class Payment
{
    /// <summary>
    /// Default merchant scope used when no explicit merchant identifier is supplied.
    /// </summary>
    public const string DefaultMerchantId = "default";

    /// <summary>
    /// Unique identifier for the payment.
    /// </summary>
    public Guid Id { get; set; }

    /// <summary>
    /// Identifier of the merchant owning this payment record for tenant isolation.
    /// </summary>
    public string MerchantId { get; set; } = DefaultMerchantId;

    /// <summary>
    /// Processing status returned by the acquiring bank (<see cref="PaymentStatus.Authorized"/> or <see cref="PaymentStatus.Declined"/>).
    /// </summary>
    public PaymentStatus Status { get; set; }

    /// <summary>
    /// Exact last four digits of the card number, preserved as a 4-character string (including leading zeros).
    /// </summary>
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

    /// <summary>
    /// Authorization code returned by the acquiring bank when authorized.
    /// </summary>
    public string? AuthorizationCode { get; set; }

    /// <summary>
    /// UTC timestamp when the payment was recorded by the gateway.
    /// </summary>
    public DateTimeOffset CreatedAtUtc { get; set; }
}
