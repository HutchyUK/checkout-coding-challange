using PaymentGateway.Api.Models;
using PaymentGateway.Api.Models.Domain;
using PaymentGateway.Api.Models.Requests;
using PaymentGateway.Api.Services;
using PaymentGateway.Common.Utilities;

namespace PaymentGateway.Api.Tests.Unit;

public class CommonUtilitiesTests
{
    [Theory]
    [InlineData("2222405343248877", 4, "8877")]
    [InlineData("2222405343240042", 4, "0042")]
    [InlineData("1234", 4, "1234")]
    [InlineData("12", 4, "12")]
    [InlineData("1234", 0, "")]
    public void GetLastCharacters_ReturnsExpectedTrailingSubstring(string input, int count, string expected)
    {
        var result = StringMasking.GetLastCharacters(input, count);

        Assert.Equal(expected, result);
    }

    [Fact]
    public void GetLastCharacters_WhenNegativeCount_ThrowsArgumentOutOfRangeException()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => StringMasking.GetLastCharacters("1234", -1));
    }

    [Fact]
    public void HashingUtility_ProducesDeterministicSha256Hex()
    {
        var hash1 = HashingUtility.ComputeSha256Hex("2222405343248877|12|2028|GBP|1050");
        var hash2 = HashingUtility.ComputeSha256Hex("2222405343248877|12|2028|GBP|1050");
        var hash3 = HashingUtility.ComputeSha256Hex("2222405343248877|12|2028|GBP|1051");

        Assert.Equal(64, hash1.Length);
        Assert.Equal(hash1, hash2);
        Assert.NotEqual(hash1, hash3);
    }

    [Fact]
    public void CsvReader_ParsesHeaderAndQuotedFields()
    {
        var csv = """
            CardNumber,ExpiryMonth,ExpiryYear,Currency,Amount,Cvv
            "2222405343248877", 12, 2028, GBP, 1050, "123"

            2222405343248878,1,2029,USD,2500,456
            """;

        var rows = CsvReader.Parse(csv, hasHeaderRow: true);

        Assert.Equal(2, rows.Count);
        Assert.Equal(["2222405343248877", "12", "2028", "GBP", "1050", "123"], rows[0]);
        Assert.Equal(["2222405343248878", "1", "2029", "USD", "2500", "456"], rows[1]);
    }

    [Fact]
    public void PaymentsRepository_StoresQueriesAndFiltersPayments()
    {
        var repository = new PaymentsRepository();
        var now = DateTimeOffset.UtcNow;

        var p1 = new Payment
        {
            Id = Guid.NewGuid(),
            Status = PaymentStatus.Authorized,
            CardNumberLastFour = "8877",
            ExpiryMonth = 12,
            ExpiryYear = 2028,
            Currency = "GBP",
            Amount = 500,
            Fingerprint = "fp-1",
            CreatedAtUtc = now.AddMinutes(-2)
        };
        var p2 = new Payment
        {
            Id = Guid.NewGuid(),
            Status = PaymentStatus.Declined,
            CardNumberLastFour = "8877",
            ExpiryMonth = 12,
            ExpiryYear = 2028,
            Currency = "USD",
            Amount = 1500,
            Fingerprint = "fp-2",
            CreatedAtUtc = now.AddMinutes(-1)
        };

        repository.Add(p1);
        repository.Add(p2);

        Assert.Equal(p1.Id, repository.Get(p1.Id)?.Id);
        Assert.Null(repository.Get(Guid.NewGuid()));
        Assert.True(repository.HasRecentAuthorizedDuplicate("fp-1", now.AddMinutes(-5)));
        Assert.False(repository.HasRecentAuthorizedDuplicate("fp-2", now.AddMinutes(-5)));

        var queryResult = repository.Query(new PaymentQueryParameters
        {
            CardNumberLastFour = "8877",
            MinAmount = 1000,
            Status = PaymentStatus.Declined
        });

        Assert.Equal(1, queryResult.TotalCount);
        Assert.Single(queryResult.Items);
        Assert.Equal(p2.Id, queryResult.Items[0].Id);
    }
}
