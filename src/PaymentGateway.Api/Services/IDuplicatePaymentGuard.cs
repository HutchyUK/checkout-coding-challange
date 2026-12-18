using System.Collections.Concurrent;

using Microsoft.Extensions.Options;

using PaymentGateway.Api.Configuration;
using PaymentGateway.Api.Models;

namespace PaymentGateway.Api.Services;

/// <summary>
/// Concurrency-safe guard that prevents identical unkeyed payment requests from double-charging
/// within the configured duplicate protection window.
/// </summary>
public interface IDuplicatePaymentGuard
{
    /// <summary>
    /// Serializes check-and-execute per keyed fingerprint so simultaneous identical unkeyed requests
    /// cannot race past duplicate detection.
    /// </summary>
    /// <param name="fingerprint">The merchant-scoped keyed HMAC-SHA256 payment fingerprint.</param>
    /// <param name="action">The payment authorization delegate to run if no recent duplicate exists.</param>
    /// <param name="cancellationToken">A token to cancel waiting for the fingerprint lock.</param>
    /// <returns>The processed payment result.</returns>
    Task<ProcessPaymentResult> ExecuteGuardedAsync(
        string fingerprint,
        Func<Task<ProcessPaymentResult>> action,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Records an authorized payment fingerprint in the in-memory duplicate window index.
    /// </summary>
    /// <param name="fingerprint">The merchant-scoped keyed HMAC-SHA256 payment fingerprint.</param>
    /// <param name="authorizedAtUtc">The UTC timestamp when the payment was authorized.</param>
    void RecordAuthorized(string fingerprint, DateTimeOffset authorizedAtUtc);
}

/// <summary>
/// In-memory implementation of <see cref="IDuplicatePaymentGuard"/> using reference-counted per-fingerprint locks
/// and bounded timestamp tracking.
/// </summary>
public sealed class DuplicatePaymentGuard : IDuplicatePaymentGuard, IDisposable
{
    private const int PruneThreshold = 1024;
    private static readonly TimeSpan MaxRetention = TimeSpan.FromHours(24);

    private readonly ConcurrentDictionary<string, DateTimeOffset> _latestAuthorizedByFingerprint = new(StringComparer.Ordinal);
    private readonly KeyedAsyncLock _locks = new();
    private readonly TimeProvider _timeProvider;
    private readonly PaymentGatewayOptions _options;
    private readonly ILogger<DuplicatePaymentGuard>? _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="DuplicatePaymentGuard"/> class.
    /// </summary>
    /// <param name="timeProvider">Optional time provider for deterministic window evaluation.</param>
    /// <param name="options">Optional payment gateway options.</param>
    /// <param name="logger">Optional logger instance.</param>
    public DuplicatePaymentGuard(
        TimeProvider? timeProvider = null,
        IOptions<PaymentGatewayOptions>? options = null,
        ILogger<DuplicatePaymentGuard>? logger = null)
    {
        _timeProvider = timeProvider ?? TimeProvider.System;
        _options = options?.Value ?? new PaymentGatewayOptions();
        _logger = logger;
    }

    /// <inheritdoc />
    public async Task<ProcessPaymentResult> ExecuteGuardedAsync(
        string fingerprint,
        Func<Task<ProcessPaymentResult>> action,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fingerprint);
        ArgumentNullException.ThrowIfNull(action);

        if (_options.DuplicateWindowMinutes <= 0)
        {
            return await action().ConfigureAwait(false);
        }

        using var keyLock = await _locks.AcquireAsync(fingerprint, cancellationToken).ConfigureAwait(false);

        var now = _timeProvider.GetUtcNow();
        var windowStart = now.AddMinutes(-_options.DuplicateWindowMinutes);

        if (_latestAuthorizedByFingerprint.TryGetValue(fingerprint, out var latest) && latest >= windowStart)
        {
            _logger?.LogWarning(
                "Blocked duplicate unkeyed payment within {WindowMinutes}m window.",
                _options.DuplicateWindowMinutes);

            throw new DuplicatePaymentException();
        }

        var result = await action().ConfigureAwait(false);
        if (result.Response.Status == PaymentStatus.Authorized)
        {
            RecordAuthorized(fingerprint, _timeProvider.GetUtcNow());
        }

        return result;
    }

    /// <inheritdoc />
    public void RecordAuthorized(string fingerprint, DateTimeOffset authorizedAtUtc)
    {
        if (string.IsNullOrWhiteSpace(fingerprint))
        {
            return;
        }

        if (_latestAuthorizedByFingerprint.Count >= PruneThreshold)
        {
            var cutoff = authorizedAtUtc - MaxRetention;
            foreach (var kvp in _latestAuthorizedByFingerprint)
            {
                if (kvp.Value < cutoff)
                {
                    _latestAuthorizedByFingerprint.TryRemove(kvp);
                }
            }
        }

        _latestAuthorizedByFingerprint.AddOrUpdate(
            fingerprint,
            authorizedAtUtc,
            (_, existing) => authorizedAtUtc > existing ? authorizedAtUtc : existing);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        _locks.Dispose();
        _latestAuthorizedByFingerprint.Clear();
    }
}
