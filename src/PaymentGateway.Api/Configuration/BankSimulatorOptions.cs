using System.ComponentModel.DataAnnotations;

namespace PaymentGateway.Api.Configuration;

/// <summary>
/// Configuration settings for communicating with the acquiring bank simulator, including resilience thresholds.
/// </summary>
public class BankSimulatorOptions
{
    /// <summary>
    /// Configuration section name in appsettings.
    /// </summary>
    public const string SectionName = "BankSimulator";

    /// <summary>
    /// Base URL of the acquiring bank simulator.
    /// </summary>
    [Required]
    [Url]
    public string BaseUrl { get; set; } = "http://localhost:8080";

    /// <summary>
    /// Per-request HTTP timeout in seconds.
    /// </summary>
    [Range(1, 120)]
    public int TimeoutSeconds { get; set; } = 10;

    /// <summary>
    /// Enables or disables the circuit breaker on acquiring bank calls.
    /// Disable locally if running repeated synthetic test cards ending in '0' that return 503.
    /// </summary>
    public bool CircuitBreakerEnabled { get; set; } = true;

    /// <summary>
    /// Failure ratio (0.1 to 1.0) at which the circuit breaker opens.
    /// </summary>
    [Range(0.1, 1.0)]
    public double CircuitBreakerFailureRatio { get; set; } = 0.5;

    /// <summary>
    /// Minimum number of requests in the sampling window before the circuit breaker evaluates failure ratio.
    /// </summary>
    [Range(2, 1000)]
    public int CircuitBreakerMinimumThroughput { get; set; } = 5;

    /// <summary>
    /// Sampling window duration in seconds for circuit breaker failure ratio evaluation.
    /// </summary>
    [Range(5, 300)]
    public int CircuitBreakerSamplingDurationSeconds { get; set; } = 30;

    /// <summary>
    /// Duration in seconds the circuit breaker stays open before allowing a probe request.
    /// </summary>
    [Range(1, 300)]
    public int CircuitBreakerBreakDurationSeconds { get; set; } = 15;
}
