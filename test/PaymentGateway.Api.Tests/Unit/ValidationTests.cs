using System.ComponentModel.DataAnnotations;

using Moq;

using PaymentGateway.Api.Models.Requests;

namespace PaymentGateway.Api.Tests.Unit;

public class ValidationTests
{
    private static readonly DateTimeOffset FixedUtcNow = new(2026, 12, 12, 10, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData("2222405343248871", 12, 2026, "GBP", 1, "123")]
    [InlineData("2222405343248872", 1, 2027, "USD", 1050, "0123")]
    [InlineData("12345678901230", 6, 2028, "EUR", 99999, "000")]
    [InlineData("1234567890123456789", 12, 2030, "GBP", 100, "9999")]
    public void ValidPaymentRequest_PassesValidation(
        string cardNumber,
        int expiryMonth,
        int expiryYear,
        string currency,
        int amount,
        string cvv)
    {
        var request = new PostPaymentRequest
        {
            CardNumber = cardNumber,
            ExpiryMonth = expiryMonth,
            ExpiryYear = expiryYear,
            Currency = currency,
            Amount = amount,
            Cvv = cvv
        };

        var results = Validate(request);

        Assert.Empty(results);
    }

    [Fact]
    public void MissingNumericFields_FailWithRequiredErrorsInsteadOfRangeErrors()
    {
        var request = CreateValidRequest();
        request.Amount = null;
        request.ExpiryMonth = null;
        request.ExpiryYear = null;

        var results = Validate(request);

        var amountError = Assert.Single(results, r => r.MemberNames.Contains(nameof(PostPaymentRequest.Amount)));
        var monthError = Assert.Single(results, r => r.MemberNames.Contains(nameof(PostPaymentRequest.ExpiryMonth)));
        var yearError = Assert.Single(results, r => r.MemberNames.Contains(nameof(PostPaymentRequest.ExpiryYear)));

        Assert.Contains("required", amountError.ErrorMessage, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("required", monthError.ErrorMessage, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("required", yearError.ErrorMessage, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("")]
    [InlineData("1234567890123")]
    [InlineData("12345678901234567890")]
    [InlineData("222240534324887a")]
    [InlineData("2222 4053 4324 8877")]
    public void InvalidCardNumber_FailsValidation(string cardNumber)
    {
        var request = CreateValidRequest();
        request.CardNumber = cardNumber;

        var results = Validate(request);

        Assert.Contains(results, r => r.MemberNames.Contains(nameof(PostPaymentRequest.CardNumber)));
    }

    [Theory]
    [InlineData(0, 2027)]
    [InlineData(13, 2027)]
    [InlineData(11, 2026)]
    [InlineData(12, 2025)]
    public void InvalidOrPastExpiry_FailsValidation(int expiryMonth, int expiryYear)
    {
        var request = CreateValidRequest();
        request.ExpiryMonth = expiryMonth;
        request.ExpiryYear = expiryYear;

        var results = Validate(request);

        Assert.NotEmpty(results);
    }

    [Theory]
    [InlineData("")]
    [InlineData("GB")]
    [InlineData("GBPP")]
    [InlineData("JPY")]
    [InlineData("gbp")]
    public void InvalidCurrency_FailsValidation(string currency)
    {
        var request = CreateValidRequest();
        request.Currency = currency;

        var results = Validate(request);

        Assert.Contains(results, r => r.MemberNames.Contains(nameof(PostPaymentRequest.Currency)));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(-1050)]
    public void InvalidAmount_FailsValidation(int amount)
    {
        var request = CreateValidRequest();
        request.Amount = amount;

        var results = Validate(request);

        Assert.Contains(results, r => r.MemberNames.Contains(nameof(PostPaymentRequest.Amount)));
    }

    [Theory]
    [InlineData("")]
    [InlineData("12")]
    [InlineData("12345")]
    [InlineData("12a")]
    public void InvalidCvv_FailsValidation(string cvv)
    {
        var request = CreateValidRequest();
        request.Cvv = cvv;

        var results = Validate(request);

        Assert.Contains(results, r => r.MemberNames.Contains(nameof(PostPaymentRequest.Cvv)));
    }

    private static PostPaymentRequest CreateValidRequest()
    {
        return new PostPaymentRequest
        {
            CardNumber = "2222405343248877",
            ExpiryMonth = 12,
            ExpiryYear = 2027,
            Currency = "GBP",
            Amount = 1050,
            Cvv = "123"
        };
    }

    private static List<ValidationResult> Validate(PostPaymentRequest request)
    {
        var serviceProviderMock = new Mock<IServiceProvider>();
        serviceProviderMock
            .Setup(sp => sp.GetService(typeof(TimeProvider)))
            .Returns(new FixedTimeProvider(FixedUtcNow));

        var context = new ValidationContext(request, serviceProviderMock.Object, items: null);
        var results = new List<ValidationResult>();
        Validator.TryValidateObject(request, context, results, validateAllProperties: true);
        return results;
    }

    private sealed class FixedTimeProvider(DateTimeOffset utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => utcNow;
    }
}
