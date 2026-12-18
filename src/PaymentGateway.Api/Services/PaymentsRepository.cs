using System.Collections.Concurrent;

using PaymentGateway.Api.Models.Domain;
using PaymentGateway.Api.Models.Requests;

namespace PaymentGateway.Api.Services;

/// <summary>
/// Thread-safe, append-only in-memory repository for storing, querying, and retrieving merchant-scoped payments.
/// </summary>
public class PaymentsRepository : IPaymentsRepository
{
    private readonly ConcurrentDictionary<Guid, Payment> _payments = new();

    /// <inheritdoc />
    public void Add(Payment payment)
    {
        ArgumentNullException.ThrowIfNull(payment);
        _payments[payment.Id] = payment;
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
}
