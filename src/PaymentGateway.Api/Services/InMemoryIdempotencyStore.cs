using System.Collections.Concurrent;

using Microsoft.Extensions.Options;

using PaymentGateway.Api.Clients;
using PaymentGateway.Api.Configuration;
using PaymentGateway.Api.Models.Domain;
using PaymentGateway.Api.Models.Responses;
using PaymentGateway.Common.Utilities;

namespace PaymentGateway.Api.Services;

/// <summary>
/// Thread-safe, bounded, TTL-expiring in-memory idempotency store with reference-counted per-key locking
/// to prevent concurrent duplicate processing and memory leaks.
/// </summary>
public sealed class InMemoryIdempotencyStore : IIdempotencyStore, IDisposable
{
    private readonly ConcurrentDictionary<string, IdempotencyEntry> _entries = new(StringComparer.Ordinal);
    private readonly KeyedAsyncLock _locks = new();
    private readonly TimeProvider _timeProvider;
    private readonly TimeSpan _entryTtl;
    private readonly int _maxEntries;

    /// <summary>
    /// Initializes a new instance of the <see cref="InMemoryIdempotencyStore"/> class.
    /// </summary>
    /// <param name="timeProvider">Optional time provider for deterministic TTL expiration in tests.</param>
    /// <param name="options">Optional payment gateway options configuring TTL and max capacity.</param>
    public InMemoryIdempotencyStore(
        TimeProvider? timeProvider = null,
        IOptions<PaymentGatewayOptions>? options = null)
    {
        _timeProvider = timeProvider ?? TimeProvider.System;
        var resolvedOptions = options?.Value ?? new PaymentGatewayOptions();
        _entryTtl = TimeSpan.FromMinutes(resolvedOptions.IdempotencyTtlMinutes);
        _maxEntries = resolvedOptions.MaxIdempotencyEntries;
    }

    /// <summary>
    /// Gets the number of entries currently stored (for diagnostics and testing).
    /// </summary>
    public int EntryCount => _entries.Count;

    /// <summary>
    /// Gets the number of currently active per-key locks (for diagnostics and testing).
    /// </summary>
    public int ActiveLockCount => _locks.ActiveLockCount;

    /// <inheritdoc />
    public async Task<ProcessPaymentResult> ExecuteAsync(
        string idempotencyKey,
        string requestHash,
        Func<Task<ProcessPaymentResult>> action,
        string merchantId = Payment.DefaultMerchantId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(idempotencyKey);
        ArgumentException.ThrowIfNullOrWhiteSpace(requestHash);
        ArgumentNullException.ThrowIfNull(action);
        ArgumentException.ThrowIfNullOrWhiteSpace(merchantId);

        var scopedKey = $"{merchantId}\0{idempotencyKey}";
        var now = _timeProvider.GetUtcNow();

        // Fast path: already completed and not expired
        if (TryGetActiveEntry(scopedKey, now, out var existing))
        {
            return ResolveExisting(idempotencyKey, requestHash, existing);
        }

        using var keyLock = await _locks.AcquireAsync(scopedKey, cancellationToken).ConfigureAwait(false);

        now = _timeProvider.GetUtcNow();

        // Double-check after acquiring lock
        if (TryGetActiveEntry(scopedKey, now, out existing))
        {
            return ResolveExisting(idempotencyKey, requestHash, existing);
        }

        try
        {
            var result = await action().ConfigureAwait(false);
            var storedAt = _timeProvider.GetUtcNow();
            StoreEntry(
                scopedKey,
                new IdempotencyEntry(
                    requestHash,
                    result.Response,
                    IsIndeterminateTimeout: false,
                    storedAt,
                    storedAt.Add(_entryTtl)));

            return result;
        }
        catch (BankSimulatorTimeoutException)
        {
            // A timeout leaves the bank authorization state unknown; cache the indeterminate outcome for this
            // Idempotency-Key so a blind retry cannot charge the card a second time.
            var storedAt = _timeProvider.GetUtcNow();
            StoreEntry(
                scopedKey,
                new IdempotencyEntry(
                    requestHash,
                    Response: null,
                    IsIndeterminateTimeout: true,
                    storedAt,
                    storedAt.Add(_entryTtl)));

            throw;
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        _locks.Dispose();
        _entries.Clear();
    }

    private bool TryGetActiveEntry(string scopedKey, DateTimeOffset now, out IdempotencyEntry entry)
    {
        if (_entries.TryGetValue(scopedKey, out entry!))
        {
            if (entry.ExpiresAtUtc > now)
            {
                return true;
            }

            _entries.TryRemove(new KeyValuePair<string, IdempotencyEntry>(scopedKey, entry));
        }

        entry = null!;
        return false;
    }

    private void StoreEntry(string scopedKey, IdempotencyEntry entry)
    {
        if (_entries.Count >= _maxEntries)
        {
            EvictExpiredAndOverflow(entry.CreatedAtUtc);
        }

        _entries[scopedKey] = entry;
    }

    private void EvictExpiredAndOverflow(DateTimeOffset now)
    {
        foreach (var kvp in _entries)
        {
            if (kvp.Value.ExpiresAtUtc <= now)
            {
                _entries.TryRemove(kvp);
            }
        }

        var overflow = _entries.Count - _maxEntries + 1;
        if (overflow <= 0)
        {
            return;
        }

        var oldestKeys = _entries
            .OrderBy(kvp => kvp.Value.CreatedAtUtc)
            .Take(overflow)
            .Select(kvp => kvp.Key)
            .ToList();

        foreach (var key in oldestKeys)
        {
            _entries.TryRemove(key, out _);
        }
    }

    private static ProcessPaymentResult ResolveExisting(
        string idempotencyKey,
        string requestHash,
        IdempotencyEntry existing)
    {
        if (!HashingUtility.FixedTimeEquals(existing.RequestHash, requestHash))
        {
            throw new IdempotencyConflictException(idempotencyKey);
        }

        if (existing.IsIndeterminateTimeout)
        {
            throw new BankSimulatorTimeoutException(
                "The previous request for this Idempotency-Key timed out at the acquiring bank; payment outcome is unknown and requires reconciliation before retrying.");
        }

        return new ProcessPaymentResult(existing.Response!, IsReplayed: true);
    }

    private sealed record IdempotencyEntry(
        string RequestHash,
        PostPaymentResponse? Response,
        bool IsIndeterminateTimeout,
        DateTimeOffset CreatedAtUtc,
        DateTimeOffset ExpiresAtUtc);
}
