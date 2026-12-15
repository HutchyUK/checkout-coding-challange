using System.ComponentModel.DataAnnotations;

namespace PaymentGateway.Common.Validation;

/// <summary>
/// Validates that a string contains only ASCII numeric digits (0-9) and falls within an optional length range.
/// </summary>
[AttributeUsage(AttributeTargets.Property | AttributeTargets.Field | AttributeTargets.Parameter)]
public sealed class NumericStringAttribute : ValidationAttribute
{
    /// <summary>
    /// Initializes a new instance of the <see cref="NumericStringAttribute"/> class.
    /// </summary>
    /// <param name="minLength">The minimum allowed length of the numeric string.</param>
    /// <param name="maxLength">The maximum allowed length of the numeric string.</param>
    public NumericStringAttribute(int minLength, int maxLength)
    {
        if (minLength < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(minLength), "Minimum length cannot be negative.");
        }

        if (maxLength < minLength)
        {
            throw new ArgumentOutOfRangeException(nameof(maxLength), "Maximum length cannot be less than minimum length.");
        }

        MinLength = minLength;
        MaxLength = maxLength;
        ErrorMessage = $"The {{0}} field must be between {MinLength} and {MaxLength} numeric characters.";
    }

    /// <summary>
    /// Gets the minimum allowed length.
    /// </summary>
    public int MinLength { get; }

    /// <summary>
    /// Gets the maximum allowed length.
    /// </summary>
    public int MaxLength { get; }

    /// <inheritdoc />
    public override bool IsValid(object? value)
    {
        if (value is null)
        {
            return true;
        }

        if (value is not string text)
        {
            return false;
        }

        if (text.Length < MinLength || text.Length > MaxLength)
        {
            return false;
        }

        foreach (var character in text)
        {
            if (character is < '0' or > '9')
            {
                return false;
            }
        }

        return true;
    }
}
