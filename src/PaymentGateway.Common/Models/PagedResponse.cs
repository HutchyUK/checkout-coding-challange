namespace PaymentGateway.Common.Models;

/// <summary>
/// Generic paginated response envelope.
/// </summary>
/// <typeparam name="T">The item type.</typeparam>
public class PagedResponse<T>
{
    /// <summary>
    /// The items on the current page.
    /// </summary>
    public IReadOnlyList<T> Items { get; set; } = Array.Empty<T>();

    /// <summary>
    /// The current 1-based page number.
    /// </summary>
    public int Page { get; set; }

    /// <summary>
    /// The maximum number of items per page.
    /// </summary>
    public int PageSize { get; set; }

    /// <summary>
    /// The total number of matching items across all pages.
    /// </summary>
    public int TotalCount { get; set; }

    /// <summary>
    /// The total number of available pages.
    /// </summary>
    public int TotalPages => PageSize > 0 ? (int)Math.Ceiling(TotalCount / (double)PageSize) : 0;
}
