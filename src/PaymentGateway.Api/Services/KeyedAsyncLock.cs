namespace PaymentGateway.Api.Services;

/// <summary>
/// Reference-counted per-key async lock that automatically removes and disposes idle <see cref="SemaphoreSlim"/>
/// instances once the last waiter exits, preventing unbounded memory growth.
/// </summary>
internal sealed class KeyedAsyncLock : IDisposable
{
    private readonly object _gate = new();
    private readonly Dictionary<string, RefCountedSemaphore> _locks = new(StringComparer.Ordinal);
    private bool _disposed;

    /// <summary>
    /// Gets the current number of active tracked lock entries (primarily for diagnostics and testing).
    /// </summary>
    public int ActiveLockCount
    {
        get
        {
            lock (_gate)
            {
                return _locks.Count;
            }
        }
    }

    /// <summary>
    /// Acquires an exclusive asynchronous lock for <paramref name="key"/> and returns a handle that releases it on disposal.
    /// </summary>
    /// <param name="key">The lock partition key.</param>
    /// <param name="cancellationToken">A token to cancel waiting for the lock.</param>
    /// <returns>A disposable handle that releases the lock.</returns>
    public async Task<IDisposable> AcquireAsync(string key, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(key);

        RefCountedSemaphore entry;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            if (!_locks.TryGetValue(key, out entry!))
            {
                entry = new RefCountedSemaphore();
                _locks[key] = entry;
            }

            entry.RefCount++;
        }

        try
        {
            await entry.Semaphore.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            ReleaseReference(key, entry);
            throw;
        }

        return new Releaser(this, key, entry);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        List<RefCountedSemaphore> remaining;
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            remaining = [.. _locks.Values];
            _locks.Clear();
        }

        foreach (var entry in remaining)
        {
            entry.Semaphore.Dispose();
        }
    }

    private void Release(string key, RefCountedSemaphore entry)
    {
        entry.Semaphore.Release();
        ReleaseReference(key, entry);
    }

    private void ReleaseReference(string key, RefCountedSemaphore entry)
    {
        SemaphoreSlim? toDispose = null;
        lock (_gate)
        {
            entry.RefCount--;
            if (entry.RefCount == 0 && _locks.TryGetValue(key, out var current) && ReferenceEquals(current, entry))
            {
                _locks.Remove(key);
                toDispose = entry.Semaphore;
            }
        }

        toDispose?.Dispose();
    }

    private sealed class RefCountedSemaphore
    {
        public SemaphoreSlim Semaphore { get; } = new(1, 1);

        public int RefCount { get; set; }
    }

    private sealed class Releaser(KeyedAsyncLock owner, string key, RefCountedSemaphore entry) : IDisposable
    {
        private int _released;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _released, 1) == 0)
            {
                owner.Release(key, entry);
            }
        }
    }
}
