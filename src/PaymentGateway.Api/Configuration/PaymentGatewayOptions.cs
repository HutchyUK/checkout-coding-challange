using System.ComponentModel.DataAnnotations;

namespace PaymentGateway.Api.Configuration;

/// <summary>
/// Configuration settings for Payment Gateway policies (duplicate detection and rate limiting).
/// </summary>
public class PaymentGatewayOptions
{
    /// <summary>
    /// Configuration section name in appsettings.
    /// </summary>
    public const string SectionName = "PaymentGateway";

    /// <summary>
    /// Window in minutes during which an identical authorized payment without a matching Idempotency-Key
    /// is treated as a duplicate and automatically declined.
    /// </summary>
    [Range(1, 1440)]
    public int DuplicateWindowMinutes { get; set; } = 5;

    /// <summary>
    /// Enables or disables fixed-window rate limiting on write endpoints.
    /// </summary>
    public bool RateLimitingEnabled { get; set; } = true;

    /// <summary>
    /// Maximum number of requests allowed per fixed window.
    /// </summary>
    [Range(1, 100000)]
    public int RateLimitPermitLimit { get; set; } = 100;

    /// <summary>
    /// Fixed rate-limiting window duration in seconds.
    /// </summary>
    [Range(1, 3600)]
    public int RateLimitWindowSeconds { get; set; } = 60;
}
