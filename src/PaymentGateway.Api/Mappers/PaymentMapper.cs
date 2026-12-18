using PaymentGateway.Api.Models;
using PaymentGateway.Api.Models.BankSimulator;
using PaymentGateway.Api.Models.Domain;
using PaymentGateway.Api.Models.Requests;
using PaymentGateway.Api.Models.Responses;
using PaymentGateway.Common.Utilities;

using Riok.Mapperly.Abstractions;

namespace PaymentGateway.Api.Mappers;

/// <summary>
/// Compile-time Mapperly mapper for transforming payment requests, domain models, bank payloads, and API responses.
/// </summary>
[Mapper(RequiredMappingStrategy = RequiredMappingStrategy.Target)]
public partial class PaymentMapper
{
    /// <summary>
    /// Maps a merchant payment request to the acquiring bank simulator payload.
    /// </summary>
    /// <param name="request">The validated payment request.</param>
    /// <returns>The bank simulator request payload.</returns>
    [MapPropertyFromSource(nameof(BankSimulatorRequest.ExpiryDate), Use = nameof(FormatExpiryDate))]
    public partial BankSimulatorRequest ToBankSimulatorRequest(PostPaymentRequest request);

    /// <summary>
    /// Maps a validated payment request and acquiring bank outcome into the internal <see cref="Payment"/> domain model.
    /// </summary>
    /// <param name="request">The validated payment request.</param>
    /// <param name="id">The generated payment identifier.</param>
    /// <param name="merchantId">The merchant identifier owning the payment.</param>
    /// <param name="status">The processing outcome (<see cref="PaymentStatus.Authorized"/> or <see cref="PaymentStatus.Declined"/>).</param>
    /// <param name="authorizationCode">The authorization code returned by the acquiring bank, if any.</param>
    /// <param name="createdAtUtc">The UTC timestamp when the payment was recorded.</param>
    /// <returns>The domain payment record.</returns>
    [MapProperty(nameof(PostPaymentRequest.CardNumber), nameof(Payment.CardNumberLastFour), Use = nameof(ExtractLastFour))]
    public partial Payment ToPayment(
        PostPaymentRequest request,
        Guid id,
        string merchantId,
        PaymentStatus status,
        string? authorizationCode,
        DateTimeOffset createdAtUtc);

    /// <summary>
    /// Maps a domain <see cref="Payment"/> to a <see cref="PostPaymentResponse"/>.
    /// </summary>
    /// <param name="payment">The stored payment.</param>
    /// <returns>The API response for a created payment.</returns>
    public partial PostPaymentResponse ToPostPaymentResponse(Payment payment);

    /// <summary>
    /// Maps a domain <see cref="Payment"/> to a <see cref="GetPaymentResponse"/>.
    /// </summary>
    /// <param name="payment">The stored payment.</param>
    /// <returns>The API response for a retrieved payment.</returns>
    public partial GetPaymentResponse ToGetPaymentResponse(Payment payment);

    [UserMapping(Default = false)]
    private static string FormatExpiryDate(PostPaymentRequest request)
    {
        var month = MapRequiredInt(request.ExpiryMonth);
        var year = MapRequiredInt(request.ExpiryYear);
        return $"{month:D2}/{year:D4}";
    }

    [UserMapping(Default = false)]
    private static string ExtractLastFour(string cardNumber)
    {
        return StringMasking.GetLastCharacters(cardNumber, 4);
    }

    private static int MapRequiredInt(int? value)
    {
        return value ?? throw new InvalidOperationException("Validated payment request integer property cannot be null.");
    }
}
