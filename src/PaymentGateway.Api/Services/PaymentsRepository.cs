using System.Collections.Concurrent;

using PaymentGateway.Api.Models;
using PaymentGateway.Api.Models.Domain;
using PaymentGateway.Api.Models.Requests;

namespace PaymentGateway.Api.Services;

/// <summary>
/// Thread-safe, append-only in-memory repository for storing, querying, and retrieving merchant-scoped payments,
/// with an O(1) in-memory secondary index for recent authorized duplicate detection.
/// </summary>
public class PaymentsRepository : IPaymentsRepository
{
    private const int FingerprintPruneThreshold = 1024;
    private static readonly TimeSpan MaxFingerprintRetention = TimeSpan.FromHours(24);

    private readonly ConcurrentDictionary<Guid, Payment> _payments = new();
    private readonly ConcurrentDictionary<string, DateTimeOffset> _latestAuthorizedByFingerprint = new(StringComparer.Ordinal);

    /// <inheritdoc />
    public void Add(Payment payment, string? authorizedFingerprint = null)
    {
        ArgumentNullException.ThrowIfNull(payment);
        _payments[payment.Id] = payment;

        if (payment.Status == PaymentStatus.Authorized && !string.IsNullOrEmpty(authorizedFingerprint))
        {
            if (_latestAuthorizedByFingerprint.Count >= FingerprintPruneThreshold)
            {
                PruneExpiredFingerprints(payment.CreatedAtUtc - MaxFingerprintRetention);
            }

            _latestAuthorizedByFingerprint.AddOrUpdate(
                authorizedFingerprint,
                payment.CreatedAtUtc,
                (_, existing) => payment.CreatedAtUtc > existing ? payment.CreatedAtUtc : existing);
        }
    }

    /// <inheritdoc />
    public Payment? Get(Guid id, string merchantId = Payment.DefaultMerchantId)
    {
        if (!_payments.TryGetValue(id, out var payment))
        {
            return null;
        }

        return string.Equals(payment.MerchantId, merchantId, StringComparison.Ordinal)
            ? payment
            : null;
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
    public PaymentQueryResult Query(PaymentQueryParameters query, string merchantId = Payment.DefaultMerchantId)
    {
        ArgumentNullException.ThrowIfNull(query);

        IEnumerable<Payment> filtered = _payments.Values
            .Where(p => string.Equals(p.MerchantId, merchantId, StringComparison.Ordinal));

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

    private void PruneExpiredFingerprints(DateTimeOffset cutoffUtc)
    {
        foreach (var kvp in _latestAuthorizedByFingerprint)
        {
            if (kvp.Value < cutoffUtc)
            {
                _latestAuthorizedByFingerprint.TryRemove(kvp);
            }
        }
    }
}
