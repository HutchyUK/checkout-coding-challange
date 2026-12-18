using System.ComponentModel.DataAnnotations;

using PaymentGateway.Common.Validation;

namespace PaymentGateway.Api.Models.Requests;

/// <summary>
/// Represents a merchant request to process a card payment.
/// </summary>
[FutureMonthYear(nameof(ExpiryMonth), nameof(ExpiryYear))]
public class PostPaymentRequest
{
    /// <summary>
    /// The full card number (14 to 19 numeric digits).
    /// </summary>
    /// <example>2222405343248877</example>
    [Required]
    [NumericString(14, 19)]
    public string CardNumber { get; set; } = string.Empty;

    /// <summary>
    /// The card expiry month (1 to 12).
    /// </summary>
    /// <example>12</example>
    [Required]
    [Range(1, 12)]
    public int? ExpiryMonth { get; set; }

    /// <summary>
    /// The four-digit card expiry year. Combined with <see cref="ExpiryMonth"/>, must be the current month or in the future.
    /// </summary>
    /// <example>2028</example>
    [Required]
    [Range(1, 9999)]
    public int? ExpiryYear { get; set; }

    /// <summary>
    /// The 3-character ISO 4217 currency code. Supported values: GBP, USD, EUR.
    /// </summary>
    /// <example>GBP</example>
    [Required]
    [StringLength(3, MinimumLength = 3)]
    [AllowedStringValues("GBP", "USD", "EUR")]
    public string Currency { get; set; } = string.Empty;

    /// <summary>
    /// The payment amount in minor currency units (e.g., 1050 represents 10.50).
    /// </summary>
    /// <example>1050</example>
    [Required]
    [Range(1, int.MaxValue)]
    public int? Amount { get; set; }

    /// <summary>
    /// The card verification value (3 to 4 numeric digits).
    /// </summary>
    /// <example>123</example>
    [Required]
    [NumericString(3, 4)]
    public string Cvv { get; set; } = string.Empty;
}
