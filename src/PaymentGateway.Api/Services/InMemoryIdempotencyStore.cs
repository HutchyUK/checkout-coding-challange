using System.Collections.Concurrent;

using PaymentGateway.Api.Models.Responses;

namespace PaymentGateway.Api.Services;

/// <summary>
/// Thread-safe in-memory idempotency store with per-key locking to prevent concurrent duplicate processing.
/// </summary>
public sealed class InMemoryIdempotencyStore : IIdempotencyStore, IDisposable
{
    private readonly ConcurrentDictionary<string, IdempotencyEntry> _entries = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _locks = new(StringComparer.Ordinal);

    /// <inheritdoc />
    public async Task<ProcessPaymentResult> ExecuteAsync(
        string idempotencyKey,
        string requestHash,
        Func<Task<ProcessPaymentResult>> action,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(idempotencyKey);
        ArgumentException.ThrowIfNullOrWhiteSpace(requestHash);
        ArgumentNullException.ThrowIfNull(action);

        // Fast path: already completed
        if (_entries.TryGetValue(idempotencyKey, out var existing))
        {
            return ResolveExisting(idempotencyKey, requestHash, existing);
        }

        var keyLock = _locks.GetOrAdd(idempotencyKey, static _ => new SemaphoreSlim(1, 1));
        await keyLock.WaitAsync(cancellationToken).ConfigureAwait(false);

        try
        {
            // Double-check after acquiring lock
            if (_entries.TryGetValue(idempotencyKey, out existing))
            {
                return ResolveExisting(idempotencyKey, requestHash, existing);
            }

            var result = await action().ConfigureAwait(false);
            _entries[idempotencyKey] = new IdempotencyEntry(requestHash, result.Response, result.IsDuplicateDeclined);
            return result;
        }
        finally
        {
            keyLock.Release();
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        foreach (var keyLock in _locks.Values)
        {
            keyLock.Dispose();
        }

        _locks.Clear();
    }

    private static ProcessPaymentResult ResolveExisting(
        string idempotencyKey,
        string requestHash,
        IdempotencyEntry existing)
    {
        if (!string.Equals(existing.RequestHash, requestHash, StringComparison.Ordinal))
        {
            throw new IdempotencyConflictException(idempotencyKey);
        }

        return new ProcessPaymentResult(existing.Response, IsReplayed: true, IsDuplicateDeclined: existing.IsDuplicateDeclined);
    }

    private sealed record IdempotencyEntry(
        string RequestHash,
        PostPaymentResponse Response,
        bool IsDuplicateDeclined);
}
