using System.Text.RegularExpressions;

namespace PaymentGateway.Api.Observability;

/// <summary>
/// Shared validator for client-supplied header identifiers (correlation IDs, merchant IDs, and idempotency keys)
/// to prevent log forging, header injection, and oversized dictionary keys.
/// </summary>
internal static partial class SafeHeaderIdentifier
{
    /// <summary>
    /// Validates a correlation or merchant identifier (1 to 64 characters: letters, digits, '.', '_', '-').
    /// </summary>
    public static bool IsValidIdentifier(string? value)
    {
        return !string.IsNullOrWhiteSpace(value) && IdentifierRegex().IsMatch(value);
    }

    /// <summary>
    /// Validates an idempotency key (1 to 128 characters: letters, digits, '.', '_', '-', ':').
    /// </summary>
    public static bool IsValidIdempotencyKey(string? value)
    {
        return !string.IsNullOrWhiteSpace(value) && IdempotencyKeyRegex().IsMatch(value);
    }

    [GeneratedRegex("^[a-zA-Z0-9._-]{1,64}$", RegexOptions.CultureInvariant)]
    private static partial Regex IdentifierRegex();

    [GeneratedRegex("^[a-zA-Z0-9._:-]{1,128}$", RegexOptions.CultureInvariant)]
    private static partial Regex IdempotencyKeyRegex();
}
