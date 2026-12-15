using System.Text.Json.Serialization;

namespace PaymentGateway.Api.Models.BankSimulator;

/// <summary>
/// Request payload sent to the acquiring bank simulator.
/// </summary>
public class BankSimulatorRequest
{
    /// <summary>
    /// Full card number.
    /// </summary>
    [JsonPropertyName("card_number")]
    public string CardNumber { get; set; } = string.Empty;

    /// <summary>
    /// Card expiry date formatted as MM/yyyy.
    /// </summary>
    [JsonPropertyName("expiry_date")]
    public string ExpiryDate { get; set; } = string.Empty;

    /// <summary>
    /// Three-character ISO 4217 currency code.
    /// </summary>
    [JsonPropertyName("currency")]
    public string Currency { get; set; } = string.Empty;

    /// <summary>
    /// Payment amount in minor currency units.
    /// </summary>
    [JsonPropertyName("amount")]
    public int Amount { get; set; }

    /// <summary>
    /// Card verification value.
    /// </summary>
    [JsonPropertyName("cvv")]
    public string Cvv { get; set; } = string.Empty;
}
