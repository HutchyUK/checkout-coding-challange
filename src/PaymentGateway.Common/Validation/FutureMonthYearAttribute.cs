using System.ComponentModel.DataAnnotations;
using System.Reflection;

namespace PaymentGateway.Common.Validation;

/// <summary>
/// Validates that a month/year property pair represents the current month or a future month.
/// </summary>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = false)]
public sealed class FutureMonthYearAttribute : ValidationAttribute
{
    /// <summary>
    /// Initializes a new instance of the <see cref="FutureMonthYearAttribute"/> class.
    /// </summary>
    /// <param name="monthPropertyName">The name of the integer month property (1-12).</param>
    /// <param name="yearPropertyName">The name of the integer year property.</param>
    public FutureMonthYearAttribute(string monthPropertyName, string yearPropertyName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(monthPropertyName);
        ArgumentException.ThrowIfNullOrWhiteSpace(yearPropertyName);

        MonthPropertyName = monthPropertyName;
        YearPropertyName = yearPropertyName;
        ErrorMessage = "The expiry date must be in the current month or in the future.";
    }

    /// <summary>
    /// Gets the name of the month property.
    /// </summary>
    public string MonthPropertyName { get; }

    /// <summary>
    /// Gets the name of the year property.
    /// </summary>
    public string YearPropertyName { get; }

    /// <inheritdoc />
    protected override ValidationResult? IsValid(object? value, ValidationContext validationContext)
    {
        if (value is null)
        {
            return ValidationResult.Success;
        }

        var type = value.GetType();
        var monthProperty = type.GetProperty(MonthPropertyName);
        var yearProperty = type.GetProperty(YearPropertyName);

        if (monthProperty is null || yearProperty is null)
        {
            return new ValidationResult($"Properties '{MonthPropertyName}' and '{YearPropertyName}' must exist on '{type.Name}'.");
        }

        if (monthProperty.GetValue(value) is not int month || yearProperty.GetValue(value) is not int year)
        {
            return ValidationResult.Success;
        }

        // Defer out-of-range month validation to property-level RangeAttribute to avoid duplicate errors.
        if (month is < 1 or > 12)
        {
            return ValidationResult.Success;
        }

        var timeProvider = validationContext.GetService(typeof(TimeProvider)) as TimeProvider
            ?? TimeProvider.System;

        var now = timeProvider.GetUtcNow();
        var isCurrentOrFuture = year > now.Year || (year == now.Year && month >= now.Month);

        return isCurrentOrFuture
            ? ValidationResult.Success
            : new ValidationResult(ErrorMessage, [MonthPropertyName, YearPropertyName]);
    }
}
