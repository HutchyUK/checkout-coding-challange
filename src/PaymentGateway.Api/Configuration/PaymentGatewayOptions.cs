using System.ComponentModel.DataAnnotations;

namespace PaymentGateway.Api.Configuration;

/// <summary>
/// Configuration settings for Payment Gateway policies (duplicate protection, idempotency, batch limits, and rate limiting).
/// </summary>
public class PaymentGatewayOptions
{
    /// <summary>
    /// Configuration section name in appsettings.
    /// </summary>
    public const string SectionName = "PaymentGateway";

    /// <summary>
    /// Window in minutes during which an identical authorized payment without a matching Idempotency-Key
    /// is rejected as a duplicate (HTTP 409 Conflict). Set to <c>0</c> to disable heuristic duplicate blocking.
    /// </summary>
    [Range(0, 1440)]
    public int DuplicateWindowMinutes { get; set; } = 5;

    /// <summary>
    /// Optional secret key used for keyed HMAC-SHA256 payment request fingerprinting.
    /// When omitted, a cryptographically random 256-bit ephemeral key is generated per process instance.
    /// </summary>
    public string? FingerprintHashKey { get; set; }

    /// <summary>
    /// Time-to-live in minutes for cached idempotency responses before eviction.
    /// </summary>
    [Range(1, 10080)]
    public int IdempotencyTtlMinutes { get; set; } = 60;

    /// <summary>
    /// Maximum number of idempotency entries retained in memory before oldest/expired entries are evicted.
    /// </summary>
    [Range(100, 1000000)]
    public int MaxIdempotencyEntries { get; set; } = 10000;

    /// <summary>
    /// Maximum number of payment items permitted in a single JSON or CSV batch import request.
    /// </summary>
    [Range(1, 500)]
    public int MaxBatchSize { get; set; } = 50;

    /// <summary>
    /// Maximum number of concurrent acquiring bank requests when processing a batch with <c>failOnError=false</c>.
    /// </summary>
    [Range(1, 16)]
    public int MaxBatchConcurrency { get; set; } = 4;

    /// <summary>
    /// Enables or disables fixed-window rate limiting on write endpoints.
    /// </summary>
    public bool RateLimitingEnabled { get; set; } = true;

    /// <summary>
    /// Maximum number of payment permits allowed per fixed window per client IP.
    /// Single payments consume 1 permit; batch imports consume N permits (one per item).
    /// </summary>
    [Range(1, 100000)]
    public int RateLimitPermitLimit { get; set; } = 100;

    /// <summary>
    /// Fixed rate-limiting window duration in seconds.
    /// </summary>
    [Range(1, 3600)]
    public int RateLimitWindowSeconds { get; set; } = 60;
}
