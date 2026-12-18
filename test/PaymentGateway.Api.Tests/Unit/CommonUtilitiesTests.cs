using System.Text;

using Microsoft.Extensions.Options;

using PaymentGateway.Api.Clients;
using PaymentGateway.Api.Configuration;
using PaymentGateway.Api.Models;
using PaymentGateway.Api.Models.Domain;
using PaymentGateway.Api.Models.Requests;
using PaymentGateway.Api.Models.Responses;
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
    public void HashingUtility_ProducesDeterministicKeyedHmacSha256Hex()
    {
        var key1 = Encoding.UTF8.GetBytes("super-secret-key-1");
        var key2 = Encoding.UTF8.GetBytes("super-secret-key-2");

        var hash1 = HashingUtility.ComputeHmacSha256Hex("default|2222405343248877|12|2028|GBP|1050", key1);
        var hash2 = HashingUtility.ComputeHmacSha256Hex("default|2222405343248877|12|2028|GBP|1050", key1);
        var hashDifferentInput = HashingUtility.ComputeHmacSha256Hex("default|2222405343248877|12|2028|GBP|1051", key1);
        var hashDifferentKey = HashingUtility.ComputeHmacSha256Hex("default|2222405343248877|12|2028|GBP|1050", key2);

        Assert.Equal(64, hash1.Length);
        Assert.Equal(hash1, hash2);
        Assert.True(HashingUtility.FixedTimeEquals(hash1, hash2));
        Assert.False(HashingUtility.FixedTimeEquals(hash1, hashDifferentInput));
        Assert.NotEqual(hash1, hashDifferentInput);
        Assert.NotEqual(hash1, hashDifferentKey);
    }

    [Fact]
    public void HashingUtility_ComputeSha256Hex_ProducesDeterministicDigest()
    {
        var hash1 = HashingUtility.ComputeSha256Hex("test-payload");
        var hash2 = HashingUtility.ComputeSha256Hex("test-payload");
        var hash3 = HashingUtility.ComputeSha256Hex("other-payload");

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
    public void CsvReader_ParsesQuotedFieldsContainingEmbeddedNewlinesAndEscapedQuotes()
    {
        var csv = "Col1,Col2,Col3\r\n\"line1\nline2\",\"has \"\"quotes\"\"\",plain\r\n\"a\r\nb\",c,d\r\n";

        var rows = CsvReader.Parse(csv, hasHeaderRow: true);

        Assert.Equal(2, rows.Count);
        Assert.Equal(["line1\nline2", "has \"quotes\"", "plain"], rows[0]);
        Assert.Equal(["a\r\nb", "c", "d"], rows[1]);
    }

    [Fact]
    public void PaymentsRepository_StoresQueriesFiltersAndIsolatesByMerchant()
    {
        var repository = new PaymentsRepository();
        var now = DateTimeOffset.UtcNow;

        var p1 = new Payment
        {
            Id = Guid.NewGuid(),
            MerchantId = "merchant-a",
            Status = PaymentStatus.Authorized,
            CardNumberLastFour = "8877",
            ExpiryMonth = 12,
            ExpiryYear = 2028,
            Currency = "GBP",
            Amount = 500,
            CreatedAtUtc = now.AddMinutes(-2)
        };
        var p2 = new Payment
        {
            Id = Guid.NewGuid(),
            MerchantId = "merchant-a",
            Status = PaymentStatus.Declined,
            CardNumberLastFour = "8877",
            ExpiryMonth = 12,
            ExpiryYear = 2028,
            Currency = "USD",
            Amount = 1500,
            CreatedAtUtc = now.AddMinutes(-1)
        };
        var p3 = new Payment
        {
            Id = Guid.NewGuid(),
            MerchantId = "merchant-b",
            Status = PaymentStatus.Authorized,
            CardNumberLastFour = "8877",
            ExpiryMonth = 12,
            ExpiryYear = 2028,
            Currency = "GBP",
            Amount = 500,
            CreatedAtUtc = now
        };

        repository.Add(p1);
        repository.Add(p2);
        repository.Add(p3);

        Assert.Equal(p1.Id, repository.Get(p1.Id, "merchant-a")?.Id);
        Assert.Null(repository.Get(p1.Id, "merchant-b"));
        Assert.Null(repository.Get(Guid.NewGuid(), "merchant-a"));

        var queryA = repository.Query(new PaymentQueryParameters
        {
            CardNumberLastFour = "8877",
            MinAmount = 1000,
            Status = PaymentStatus.Declined
        }, "merchant-a");

        Assert.Equal(1, queryA.TotalCount);
        Assert.Single(queryA.Items);
        Assert.Equal(p2.Id, queryA.Items[0].Id);

        var queryB = repository.Query(new PaymentQueryParameters(), "merchant-b");
        Assert.Equal(1, queryB.TotalCount);
        Assert.Equal(p3.Id, queryB.Items[0].Id);
    }

    [Fact]
    public async Task DuplicatePaymentGuard_BlocksWithinWindowAndAllowsAfterWindowExpires()
    {
        var clock = new MutableTimeProvider(new DateTimeOffset(2026, 12, 18, 12, 0, 0, TimeSpan.Zero));
        var options = Options.Create(new PaymentGatewayOptions { DuplicateWindowMinutes = 5 });

        using var guard = new DuplicatePaymentGuard(clock, options);
        var calls = 0;

        await guard.ExecuteGuardedAsync("fp-1", () =>
        {
            calls++;
            return Task.FromResult(new ProcessPaymentResult(new PostPaymentResponse { Id = Guid.NewGuid(), Status = PaymentStatus.Authorized }));
        });

        // Within 5m window -> blocked
        clock.Advance(TimeSpan.FromMinutes(3));
        await Assert.ThrowsAsync<DuplicatePaymentException>(() =>
            guard.ExecuteGuardedAsync("fp-1", () =>
            {
                calls++;
                return Task.FromResult(new ProcessPaymentResult(new PostPaymentResponse { Id = Guid.NewGuid(), Status = PaymentStatus.Authorized }));
            }));

        Assert.Equal(1, calls);

        // Past 5m window -> allowed
        clock.Advance(TimeSpan.FromMinutes(3));
        await guard.ExecuteGuardedAsync("fp-1", () =>
        {
            calls++;
            return Task.FromResult(new ProcessPaymentResult(new PostPaymentResponse { Id = Guid.NewGuid(), Status = PaymentStatus.Authorized }));
        });

        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task InMemoryIdempotencyStore_ExpiresEntriesAfterTtlEvictsOverflowAndCleansUpLocks()
    {
        var clock = new MutableTimeProvider(new DateTimeOffset(2026, 12, 18, 12, 0, 0, TimeSpan.Zero));
        var options = Options.Create(new PaymentGatewayOptions
        {
            IdempotencyTtlMinutes = 10,
            MaxIdempotencyEntries = 2
        });

        using var store = new InMemoryIdempotencyStore(clock, options);
        var calls = 0;

        var first = await store.ExecuteAsync("k1", "hash-1", () =>
        {
            calls++;
            return Task.FromResult(new ProcessPaymentResult(new PostPaymentResponse { Id = Guid.NewGuid() }));
        });

        Assert.Equal(1, calls);
        Assert.Equal(0, store.ActiveLockCount);

        // Within TTL -> replayed
        clock.Advance(TimeSpan.FromMinutes(5));
        var replay = await store.ExecuteAsync("k1", "hash-1", () =>
        {
            calls++;
            return Task.FromResult(new ProcessPaymentResult(new PostPaymentResponse { Id = Guid.NewGuid() }));
        });

        Assert.True(replay.IsReplayed);
        Assert.Equal(first.Response.Id, replay.Response.Id);
        Assert.Equal(1, calls);

        // Add k2 and k3 to trigger MaxIdempotencyEntries (2) overflow eviction
        clock.Advance(TimeSpan.FromMinutes(1));
        await store.ExecuteAsync("k2", "hash-2", () =>
            Task.FromResult(new ProcessPaymentResult(new PostPaymentResponse { Id = Guid.NewGuid() })));
        clock.Advance(TimeSpan.FromMinutes(1));
        await store.ExecuteAsync("k3", "hash-3", () =>
            Task.FromResult(new ProcessPaymentResult(new PostPaymentResponse { Id = Guid.NewGuid() })));

        Assert.True(store.EntryCount <= 2);

        // Past TTL -> expired and re-executed
        clock.Advance(TimeSpan.FromMinutes(11));
        var afterExpiry = await store.ExecuteAsync("k3", "hash-3", () =>
        {
            calls++;
            return Task.FromResult(new ProcessPaymentResult(new PostPaymentResponse { Id = Guid.NewGuid() }));
        });

        Assert.False(afterExpiry.IsReplayed);
        Assert.Equal(2, calls);
        Assert.Equal(0, store.ActiveLockCount);
    }

    [Fact]
    public async Task InMemoryIdempotencyStore_CachesIndeterminateTimeoutToPreventDoubleCharging()
    {
        using var store = new InMemoryIdempotencyStore();
        var calls = 0;

        await Assert.ThrowsAsync<BankSimulatorTimeoutException>(() =>
            store.ExecuteAsync("timeout-key", "hash-timeout", () =>
            {
                calls++;
                throw new BankSimulatorTimeoutException("Bank timed out");
            }));

        // Retrying the same key must NOT re-invoke the bank action
        await Assert.ThrowsAsync<BankSimulatorTimeoutException>(() =>
            store.ExecuteAsync("timeout-key", "hash-timeout", () =>
            {
                calls++;
                return Task.FromResult(new ProcessPaymentResult(new PostPaymentResponse { Id = Guid.NewGuid() }));
            }));

        Assert.Equal(1, calls);
    }

    private sealed class MutableTimeProvider(DateTimeOffset current) : TimeProvider
    {
        private DateTimeOffset _current = current;

        public override DateTimeOffset GetUtcNow() => _current;

        public void Advance(TimeSpan delta) => _current = _current.Add(delta);
    }
}
