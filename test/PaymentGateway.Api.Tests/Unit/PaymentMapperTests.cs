using PaymentGateway.Api.Mappers;
using PaymentGateway.Api.Models;
using PaymentGateway.Api.Models.BankSimulator;
using PaymentGateway.Api.Models.Domain;
using PaymentGateway.Api.Models.Requests;
using PaymentGateway.Api.Models.Responses;

namespace PaymentGateway.Api.Tests.Unit;

public class PaymentMapperTests
{
    private readonly PaymentMapper _mapper = new();

    [Fact]
    public void ToBankSimulatorRequest_FormatsSingleDigitExpiryMonthWithLeadingZero()
    {
        var request = new PostPaymentRequest
        {
            CardNumber = "2222405343248877",
            ExpiryMonth = 4,
            ExpiryYear = 2028,
            Currency = "GBP",
            Amount = 1050,
            Cvv = "012"
        };

        var result = _mapper.ToBankSimulatorRequest(request);

        Assert.Equal("2222405343248877", result.CardNumber);
        Assert.Equal("04/2028", result.ExpiryDate);
        Assert.Equal("GBP", result.Currency);
        Assert.Equal(1050, result.Amount);
        Assert.Equal("012", result.Cvv);
    }

    [Fact]
    public void ToPayment_ExtractsExactLastFourCharactersPreservingLeadingZeros()
    {
        var id = Guid.NewGuid();
        var request = new PostPaymentRequest
        {
            CardNumber = "2222405343240042",
            ExpiryMonth = 11,
            ExpiryYear = 2028,
            Currency = "USD",
            Amount = 500,
            Cvv = "123"
        };

        var now = new DateTimeOffset(2026, 12, 12, 10, 0, 0, TimeSpan.Zero);
        var payment = _mapper.ToPayment(request, id, "merchant-1", PaymentStatus.Authorized, "auth-123", now);

        Assert.Equal(id, payment.Id);
        Assert.Equal("merchant-1", payment.MerchantId);
        Assert.Equal(PaymentStatus.Authorized, payment.Status);
        Assert.Equal("0042", payment.CardNumberLastFour);
        Assert.Equal(11, payment.ExpiryMonth);
        Assert.Equal(2028, payment.ExpiryYear);
        Assert.Equal("USD", payment.Currency);
        Assert.Equal(500, payment.Amount);
        Assert.Equal("auth-123", payment.AuthorizationCode);
        Assert.Equal(now, payment.CreatedAtUtc);
    }

    [Fact]
    public void ToPostAndGetPaymentResponses_MapDomainPaymentPreservingLeadingZeros()
    {
        var payment = new Payment
        {
            Id = Guid.NewGuid(),
            MerchantId = "merchant-1",
            Status = PaymentStatus.Declined,
            CardNumberLastFour = "0042",
            ExpiryMonth = 8,
            ExpiryYear = 2029,
            Currency = "EUR",
            Amount = 2500
        };

        var postResponse = _mapper.ToPostPaymentResponse(payment);
        var getResponse = _mapper.ToGetPaymentResponse(payment);

        Assert.Equal(payment.Id, postResponse.Id);
        Assert.Equal(PaymentStatus.Declined, postResponse.Status);
        Assert.Equal("0042", postResponse.CardNumberLastFour);
        Assert.Equal(8, postResponse.ExpiryMonth);
        Assert.Equal(2029, postResponse.ExpiryYear);
        Assert.Equal("EUR", postResponse.Currency);
        Assert.Equal(2500, postResponse.Amount);

        Assert.Equal(payment.Id, getResponse.Id);
        Assert.Equal(PaymentStatus.Declined, getResponse.Status);
        Assert.Equal("0042", getResponse.CardNumberLastFour);
        Assert.Equal(8, getResponse.ExpiryMonth);
        Assert.Equal(2029, getResponse.ExpiryYear);
        Assert.Equal("EUR", getResponse.Currency);
        Assert.Equal(2500, getResponse.Amount);
    }
}
