using System.Threading.RateLimiting;

using Microsoft.Extensions.Options;

using PaymentGateway.Api.Configuration;

namespace PaymentGateway.Api.Observability;

/// <summary>
/// Result of attempting to acquire write-endpoint rate limit permits.
/// </summary>
/// <param name="IsAcquired">True if all requested permits were acquired.</param>
/// <param name="RetryAfterSeconds">Suggested wait time in seconds when rejected.</param>
public readonly record struct RateLimitAttemptResult(bool IsAcquired, int RetryAfterSeconds = 0);

/// <summary>
/// Per-client-IP rate limiter supporting weighted permit acquisition so batch imports cannot bypass write quotas.
/// </summary>
public interface IPaymentWriteRateLimiter
{
    /// <summary>
    /// Attempts to acquire <paramref name="permitCount"/> permits for <paramref name="partitionKey"/>.
    /// </summary>
    /// <param name="partitionKey">Client partition key (typically remote IP address).</param>
    /// <param name="permitCount">Number of permits to consume (1 for single payments, N for batch imports).</param>
    /// <returns>The acquisition result including a retry-after hint when rejected.</returns>
    RateLimitAttemptResult AttemptAcquire(string partitionKey, int permitCount = 1);
}

/// <summary>
/// Fixed-window implementation of <see cref="IPaymentWriteRateLimiter"/> backed by <see cref="PartitionedRateLimiter{TResource}"/>.
/// </summary>
public sealed class PaymentWriteRateLimiter : IPaymentWriteRateLimiter, IDisposable
{
    private readonly PaymentGatewayOptions _options;
    private readonly PartitionedRateLimiter<string> _limiter;

    /// <summary>
    /// Initializes a new instance of the <see cref="PaymentWriteRateLimiter"/> class.
    /// </summary>
    /// <param name="options">Payment gateway rate-limiting configuration options.</param>
    public PaymentWriteRateLimiter(IOptions<PaymentGatewayOptions> options)
    {
        _options = options?.Value ?? throw new ArgumentNullException(nameof(options));

        _limiter = PartitionedRateLimiter.Create<string, string>(partitionKey =>
        {
            if (!_options.RateLimitingEnabled)
            {
                return RateLimitPartition.GetNoLimiter("disabled");
            }

            return RateLimitPartition.GetFixedWindowLimiter(partitionKey, _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = _options.RateLimitPermitLimit,
                Window = TimeSpan.FromSeconds(_options.RateLimitWindowSeconds),
                QueueLimit = 0,
                AutoReplenishment = true
            });
        });
    }

    /// <inheritdoc />
    public RateLimitAttemptResult AttemptAcquire(string partitionKey, int permitCount = 1)
    {
        if (!_options.RateLimitingEnabled)
        {
            return new RateLimitAttemptResult(IsAcquired: true);
        }

        var requiredPermits = Math.Max(1, permitCount);

        // FixedWindowRateLimiter throws if permitCount > PermitLimit; reject cleanly with Retry-After instead.
        if (requiredPermits > _options.RateLimitPermitLimit)
        {
            return new RateLimitAttemptResult(
                IsAcquired: false,
                RetryAfterSeconds: Math.Max(1, _options.RateLimitWindowSeconds));
        }

        using var lease = _limiter.AttemptAcquire(partitionKey, requiredPermits);
        if (lease.IsAcquired)
        {
            return new RateLimitAttemptResult(IsAcquired: true);
        }

        var retryAfterSeconds = _options.RateLimitWindowSeconds;
        if (lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter))
        {
            retryAfterSeconds = Math.Max(1, (int)Math.Ceiling(retryAfter.TotalSeconds));
        }

        return new RateLimitAttemptResult(IsAcquired: false, RetryAfterSeconds: retryAfterSeconds);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        _limiter.Dispose();
    }
}
