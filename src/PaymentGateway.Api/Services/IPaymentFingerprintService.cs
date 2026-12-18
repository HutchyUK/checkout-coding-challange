using System.Security.Cryptography;
using System.Text;

using Microsoft.Extensions.Options;

using PaymentGateway.Api.Configuration;
using PaymentGateway.Api.Models.Requests;
using PaymentGateway.Common.Utilities;

namespace PaymentGateway.Api.Services;

/// <summary>
/// Computes keyed HMAC-SHA256 fingerprints for payment requests without exposing raw PANs to offline brute-force attacks.
/// </summary>
public interface IPaymentFingerprintService
{
    /// <summary>
    /// Computes a merchant-scoped, keyed HMAC-SHA256 fingerprint for the given payment request.
    /// </summary>
    /// <param name="merchantId">The owning merchant identifier.</param>
    /// <param name="request">The validated payment request.</param>
    /// <returns>A 64-character lowercase hexadecimal HMAC-SHA256 digest.</returns>
    string ComputeFingerprint(string merchantId, PostPaymentRequest request);
}

/// <summary>
/// Default HMAC-SHA256 implementation of <see cref="IPaymentFingerprintService"/>.
/// Uses <see cref="PaymentGatewayOptions.FingerprintHashKey"/> when configured, or an ephemeral
/// 256-bit cryptographically random key generated per process instance.
/// </summary>
public sealed class HmacPaymentFingerprintService : IPaymentFingerprintService
{
    private readonly byte[] _keyBytes;

    /// <summary>
    /// Initializes a new instance of the <see cref="HmacPaymentFingerprintService"/> class.
    /// </summary>
    /// <param name="options">Optional payment gateway configuration options.</param>
    /// <param name="logger">Optional logger instance.</param>
    public HmacPaymentFingerprintService(
        IOptions<PaymentGatewayOptions>? options = null,
        ILogger<HmacPaymentFingerprintService>? logger = null)
    {
        var configuredKey = options?.Value.FingerprintHashKey;
        if (!string.IsNullOrWhiteSpace(configuredKey))
        {
            _keyBytes = Encoding.UTF8.GetBytes(configuredKey);
        }
        else
        {
            _keyBytes = RandomNumberGenerator.GetBytes(32);
            logger?.LogInformation(
                "PaymentGateway:FingerprintHashKey is not configured; generated an ephemeral 256-bit HMAC key for this process.");
        }
    }

    /// <inheritdoc />
    public string ComputeFingerprint(string merchantId, PostPaymentRequest request)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(merchantId);
        ArgumentNullException.ThrowIfNull(request);

        var month = request.ExpiryMonth ?? 0;
        var year = request.ExpiryYear ?? 0;
        var amount = request.Amount ?? 0;
        var canonical = $"{merchantId}|{request.CardNumber}|{month:D2}|{year:D4}|{request.Currency}|{amount}";
        return HashingUtility.ComputeHmacSha256Hex(canonical, _keyBytes);
    }
}
