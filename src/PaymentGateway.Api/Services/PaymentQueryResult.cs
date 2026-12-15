using PaymentGateway.Api.Models.Domain;

namespace PaymentGateway.Api.Services;

/// <summary>
/// Represents the result of a filtered and paginated payment query against the repository.
/// </summary>
public sealed class PaymentQueryResult
{
    /// <summary>
    /// The payments on the requested page.
    /// </summary>
    public IReadOnlyList<Payment> Items { get; init; } = Array.Empty<Payment>();

    /// <summary>
    /// The total number of matching payments across all pages.
    /// </summary>
    public int TotalCount { get; init; }
}
