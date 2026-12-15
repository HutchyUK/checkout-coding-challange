namespace PaymentGateway.Common.Utilities;

/// <summary>
/// Provides reusable string masking and extraction helpers.
/// </summary>
public static class StringMasking
{
    /// <summary>
    /// Extracts the last <paramref name="count"/> characters from <paramref name="value"/>.
    /// </summary>
    /// <param name="value">The input string.</param>
    /// <param name="count">The number of trailing characters to return.</param>
    /// <returns>The trailing substring of length <paramref name="count"/>, or the full string if shorter.</returns>
    public static string GetLastCharacters(string value, int count)
    {
        ArgumentException.ThrowIfNullOrEmpty(value);

        if (count < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(count), "Count cannot be negative.");
        }

        return value.Length <= count ? value : value[^count..];
    }
}
