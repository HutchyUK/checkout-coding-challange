using System.ComponentModel.DataAnnotations;

namespace PaymentGateway.Common.Validation;

/// <summary>
/// Validates that a string value matches one of the configured allowed values.
/// </summary>
[AttributeUsage(AttributeTargets.Property | AttributeTargets.Field | AttributeTargets.Parameter)]
public sealed class AllowedStringValuesAttribute : ValidationAttribute
{
    private readonly HashSet<string> _allowedValues;

    /// <summary>
    /// Initializes a new instance of the <see cref="AllowedStringValuesAttribute"/> class.
    /// </summary>
    /// <param name="allowedValues">The set of permitted string values.</param>
    public AllowedStringValuesAttribute(params string[] allowedValues)
    {
        ArgumentNullException.ThrowIfNull(allowedValues);

        AllowedValues = allowedValues;
        _allowedValues = new HashSet<string>(allowedValues, StringComparer.Ordinal);
        ErrorMessage = $"The {{0}} field must be one of the following values: {string.Join(", ", AllowedValues)}.";
    }

    /// <summary>
    /// Gets the permitted string values.
    /// </summary>
    public IReadOnlyList<string> AllowedValues { get; }

    /// <summary>
    /// Gets or sets a value indicating whether comparison ignores character casing.
    /// </summary>
    public bool IgnoreCase { get; init; }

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

        if (IgnoreCase)
        {
            return AllowedValues.Any(allowed => string.Equals(allowed, text, StringComparison.OrdinalIgnoreCase));
        }

        return _allowedValues.Contains(text);
    }
}
