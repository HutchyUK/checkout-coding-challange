using System.Security.Cryptography;
using System.Text;

namespace PaymentGateway.Common.Utilities;

/// <summary>
/// Provides cryptographic hashing utilities for deterministic fingerprinting without storing sensitive plaintext.
/// </summary>
public static class HashingUtility
{
    /// <summary>
    /// Computes a lowercase hexadecimal HMAC-SHA256 digest of the supplied input string using a secret key.
    /// Prefer this over unkeyed SHA-256 whenever hashing low-entropy or sensitive data such as payment attributes.
    /// </summary>
    /// <param name="input">The plaintext string to authenticate and hash.</param>
    /// <param name="key">The secret HMAC key bytes (must be non-empty).</param>
    /// <returns>A 64-character lowercase hexadecimal HMAC-SHA256 digest.</returns>
    public static string ComputeHmacSha256Hex(string input, ReadOnlySpan<byte> key)
    {
        ArgumentNullException.ThrowIfNull(input);

        if (key.IsEmpty)
        {
            throw new ArgumentException("HMAC key must not be empty.", nameof(key));
        }

        var bytes = Encoding.UTF8.GetBytes(input);
        var hash = HMACSHA256.HashData(key, bytes);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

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

    /// <summary>
    /// Compares two digest strings in constant time to prevent timing side-channel leaks.
    /// </summary>
    /// <param name="left">The first digest string.</param>
    /// <param name="right">The second digest string.</param>
    /// <returns><c>true</c> if both strings are equal; otherwise <c>false</c>.</returns>
    public static bool FixedTimeEquals(string left, string right)
    {
        ArgumentNullException.ThrowIfNull(left);
        ArgumentNullException.ThrowIfNull(right);

        var leftBytes = Encoding.UTF8.GetBytes(left);
        var rightBytes = Encoding.UTF8.GetBytes(right);
        return CryptographicOperations.FixedTimeEquals(leftBytes, rightBytes);
    }
}
