using System.ComponentModel.DataAnnotations;

using PaymentGateway.Common.Validation;

namespace PaymentGateway.Api.Models.Requests;

/// <summary>
/// Query string parameters for filtering and paginating payment retrieval requests.
/// </summary>
public class PaymentQueryParameters : IValidatableObject
{
    /// <summary>
    /// Optional payment status filter (<see cref="PaymentStatus.Authorized"/> or <see cref="PaymentStatus.Declined"/>).
    /// </summary>
    public PaymentStatus? Status { get; set; }

    /// <summary>
    /// Optional 3-character ISO currency code filter (e.g., GBP, USD, EUR).
    /// </summary>
    [StringLength(3, MinimumLength = 3)]
    public string? Currency { get; set; }

    /// <summary>
    /// Optional inclusive minimum payment amount in minor currency units.
    /// </summary>
    [Range(0, int.MaxValue)]
    public int? MinAmount { get; set; }

    /// <summary>
    /// Optional inclusive maximum payment amount in minor currency units.
    /// </summary>
    [Range(0, int.MaxValue)]
    public int? MaxAmount { get; set; }

    /// <summary>
    /// Optional 4-digit card suffix filter (PCI-DSS safe).
    /// </summary>
    [NumericString(4, 4)]
    public string? CardNumberLastFour { get; set; }

    /// <summary>
    /// 1-based page number (default: 1).
    /// </summary>
    [Range(1, int.MaxValue)]
    public int Page { get; set; } = 1;

    /// <summary>
    /// Number of items per page (1 to 100, default: 20).
    /// </summary>
    [Range(1, 100)]
    public int PageSize { get; set; } = 20;

    /// <inheritdoc />
    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (MinAmount.HasValue && MaxAmount.HasValue && MinAmount.Value > MaxAmount.Value)
        {
            yield return new ValidationResult(
                "MinAmount cannot be greater than MaxAmount.",
                [nameof(MinAmount), nameof(MaxAmount)]);
        }
    }
}
