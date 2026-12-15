using System.Security.Cryptography;
using System.Text;

namespace PaymentGateway.Common.Utilities;

/// <summary>
/// Provides cryptographic hashing utilities for deterministic fingerprinting without storing sensitive plaintext.
/// </summary>
public static class HashingUtility
{
    /// <summary>
    /// Computes a lowercase hexadecimal SHA-256 digest of the supplied input string.
    /// </summary>
    /// <param name="input">The plaintext string to hash.</param>
    /// <returns>A 64-character lowercase hexadecimal SHA-256 hash.</returns>
    public static string ComputeSha256Hex(string input)
    {
        ArgumentNullException.ThrowIfNull(input);

        var bytes = Encoding.UTF8.GetBytes(input);
        var hash = SHA256.HashData(bytes);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }
}
