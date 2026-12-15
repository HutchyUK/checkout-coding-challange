using System.Collections.Concurrent;

using PaymentGateway.Api.Models;
using PaymentGateway.Api.Models.Domain;
using PaymentGateway.Api.Models.Requests;

namespace PaymentGateway.Api.Services;

/// <summary>
/// Thread-safe in-memory repository for storing, querying, and retrieving processed payments,
/// with an O(1) secondary index for recent authorized duplicate detection.
/// </summary>
public class PaymentsRepository : IPaymentsRepository
{
    private readonly ConcurrentDictionary<Guid, Payment> _payments = new();
    private readonly ConcurrentDictionary<string, DateTimeOffset> _latestAuthorizedByFingerprint = new(StringComparer.Ordinal);

    /// <inheritdoc />
    public void Add(Payment payment)
    {
        ArgumentNullException.ThrowIfNull(payment);
        _payments[payment.Id] = payment;

        if (payment.Status == PaymentStatus.Authorized && !string.IsNullOrEmpty(payment.Fingerprint))
        {
            _latestAuthorizedByFingerprint.AddOrUpdate(
                payment.Fingerprint,
                payment.CreatedAtUtc,
                (_, existing) => payment.CreatedAtUtc > existing ? payment.CreatedAtUtc : existing);
        }
    }

    /// <inheritdoc />
    public void Remove(Guid id)
    {
        if (!_payments.TryRemove(id, out var removed))
        {
            return;
        }

        if (removed.Status != PaymentStatus.Authorized || string.IsNullOrEmpty(removed.Fingerprint))
        {
            return;
        }

        var latestRemaining = _payments.Values
            .Where(p => p.Status == PaymentStatus.Authorized
                && string.Equals(p.Fingerprint, removed.Fingerprint, StringComparison.Ordinal))
            .Select(p => (DateTimeOffset?)p.CreatedAtUtc)
            .Max();

        if (latestRemaining.HasValue)
        {
            _latestAuthorizedByFingerprint[removed.Fingerprint] = latestRemaining.Value;
        }
        else
        {
            _latestAuthorizedByFingerprint.TryRemove(removed.Fingerprint, out _);
        }
    }

    /// <inheritdoc />
    public Payment? Get(Guid id)
    {
        return _payments.GetValueOrDefault(id);
    }

    /// <inheritdoc />
    public bool HasRecentAuthorizedDuplicate(string fingerprint, DateTimeOffset sinceUtc)
    {
        if (string.IsNullOrEmpty(fingerprint))
        {
            return false;
        }

        return _latestAuthorizedByFingerprint.TryGetValue(fingerprint, out var latest)
            && latest >= sinceUtc;
    }

    /// <inheritdoc />
    public PaymentQueryResult Query(PaymentQueryParameters query)
    {
        ArgumentNullException.ThrowIfNull(query);

        IEnumerable<Payment> filtered = _payments.Values;

        if (query.Status.HasValue)
        {
            filtered = filtered.Where(p => p.Status == query.Status.Value);
        }

        if (!string.IsNullOrWhiteSpace(query.Currency))
        {
            filtered = filtered.Where(p => string.Equals(p.Currency, query.Currency, StringComparison.OrdinalIgnoreCase));
        }

        if (query.MinAmount.HasValue)
        {
            filtered = filtered.Where(p => p.Amount >= query.MinAmount.Value);
        }

        if (query.MaxAmount.HasValue)
        {
            filtered = filtered.Where(p => p.Amount <= query.MaxAmount.Value);
        }

        if (!string.IsNullOrWhiteSpace(query.CardNumberLastFour))
        {
            filtered = filtered.Where(p => string.Equals(p.CardNumberLastFour, query.CardNumberLastFour, StringComparison.Ordinal));
        }

        var ordered = filtered
            .OrderByDescending(p => p.CreatedAtUtc)
            .ToList();

        var totalCount = ordered.Count;
        var offset = (query.Page - 1) * query.PageSize;

        if (offset >= totalCount)
        {
            return new PaymentQueryResult
            {
                Items = Array.Empty<Payment>(),
                TotalCount = totalCount
            };
        }

        var count = Math.Min(query.PageSize, totalCount - offset);
        return new PaymentQueryResult
        {
            Items = ordered.GetRange(offset, count),
            TotalCount = totalCount
        };
    }
}
