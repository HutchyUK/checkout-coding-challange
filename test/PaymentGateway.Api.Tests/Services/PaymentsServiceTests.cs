using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

using Moq;

using PaymentGateway.Api.Clients;
using PaymentGateway.Api.Configuration;
using PaymentGateway.Api.Mappers;
using PaymentGateway.Api.Models;
using PaymentGateway.Api.Models.BankSimulator;
using PaymentGateway.Api.Models.Domain;
using PaymentGateway.Api.Models.Requests;
using PaymentGateway.Api.Observability;
using PaymentGateway.Api.Services;

namespace PaymentGateway.Api.Tests.Services;

public class PaymentsServiceTests : IDisposable
{
    private readonly Mock<IBankSimulatorClient> _bankClientMock = new();
    private readonly Mock<IPaymentsRepository> _repositoryMock = new();
    private readonly InMemoryIdempotencyStore _idempotencyStore = new();
    private readonly HmacPaymentFingerprintService _fingerprintService = new(
        Options.Create(new PaymentGatewayOptions { FingerprintHashKey = "test-hmac-secret-key" }));
    private readonly KeyedAsyncLock _duplicateLock = new();
    private readonly PaymentMapper _mapper = new();
    private readonly PaymentMetrics _metrics = new();
    private readonly PaymentsService _sut;

    public PaymentsServiceTests()
    {
        _sut = new PaymentsService(
            _bankClientMock.Object,
            _repositoryMock.Object,
            _idempotencyStore,
            _fingerprintService,
            _duplicateLock,
            _mapper,
            _metrics,
            TimeProvider.System,
            Options.Create(new PaymentGatewayOptions { DuplicateWindowMinutes = 5 }),
            NullLogger<PaymentsService>.Instance);
    }

    public void Dispose()
    {
        _idempotencyStore.Dispose();
        _duplicateLock.Dispose();
        _metrics.Dispose();
    }

    [Fact]
    public async Task ProcessPaymentAsync_WhenBankAuthorizes_StoresAndReturnsAuthorizedPayment()
    {
        var request = CreateRequest("2222405343240077");
        _bankClientMock
            .Setup(c => c.ProcessPaymentAsync(It.IsAny<BankSimulatorRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new BankSimulatorResponse
            {
                Authorized = true,
                AuthorizationCode = "auth-code-1"
            });

        var result = await _sut.ProcessPaymentAsync(request);
        var response = result.Response;

        Assert.False(result.IsReplayed);
        Assert.NotEqual(Guid.Empty, response.Id);
        Assert.Equal(PaymentStatus.Authorized, response.Status);
        Assert.Equal("0077", response.CardNumberLastFour);
        Assert.Equal(request.ExpiryMonth, response.ExpiryMonth);
        Assert.Equal(request.ExpiryYear, response.ExpiryYear);
        Assert.Equal(request.Currency, response.Currency);
        Assert.Equal(request.Amount, response.Amount);

        _repositoryMock.Verify(
            r => r.Add(
                It.Is<Payment>(p =>
                    p.Id == response.Id &&
                    p.MerchantId == Payment.DefaultMerchantId &&
                    p.Status == PaymentStatus.Authorized &&
                    p.CardNumberLastFour == "0077" &&
                    p.AuthorizationCode == "auth-code-1"),
                It.Is<string?>(fp => !string.IsNullOrEmpty(fp))),
            Times.Once);
    }

    [Fact]
    public async Task ProcessPaymentAsync_WhenBankDeclines_StoresAndReturnsDeclinedPayment()
    {
        var request = CreateRequest("2222405343248878");
        _bankClientMock
            .Setup(c => c.ProcessPaymentAsync(It.IsAny<BankSimulatorRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new BankSimulatorResponse
            {
                Authorized = false,
                AuthorizationCode = string.Empty
            });

        var result = await _sut.ProcessPaymentAsync(request);

        Assert.Equal(PaymentStatus.Declined, result.Response.Status);
        Assert.Equal("8878", result.Response.CardNumberLastFour);

        _repositoryMock.Verify(
            r => r.Add(
                It.Is<Payment>(p => p.Id == result.Response.Id && p.Status == PaymentStatus.Declined),
                null),
            Times.Once);
    }

    [Fact]
    public async Task ProcessPaymentAsync_WhenUnkeyedDuplicateDetected_ThrowsDuplicatePaymentExceptionWithoutCallingBankOrStoring()
    {
        var request = CreateRequest("2222405343248877");
        _repositoryMock
            .Setup(r => r.HasRecentAuthorizedDuplicate(It.IsAny<string>(), It.IsAny<DateTimeOffset>()))
            .Returns(true);

        await Assert.ThrowsAsync<DuplicatePaymentException>(() => _sut.ProcessPaymentAsync(request));

        _bankClientMock.Verify(
            c => c.ProcessPaymentAsync(It.IsAny<BankSimulatorRequest>(), It.IsAny<CancellationToken>()),
            Times.Never);

        _repositoryMock.Verify(
            r => r.Add(It.IsAny<Payment>(), It.IsAny<string?>()),
            Times.Never);
    }

    [Fact]
    public async Task ProcessPaymentAsync_WhenNewIdempotencyKeySupplied_AllowsGenuineRepeatPurchase()
    {
        var request = CreateRequest("2222405343248877");
        _repositoryMock
            .Setup(r => r.HasRecentAuthorizedDuplicate(It.IsAny<string>(), It.IsAny<DateTimeOffset>()))
            .Returns(true);
        _bankClientMock
            .Setup(c => c.ProcessPaymentAsync(It.IsAny<BankSimulatorRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new BankSimulatorResponse { Authorized = true, AuthorizationCode = "auth-repeat" });

        var result = await _sut.ProcessPaymentAsync(request, idempotencyKey: "coffee-order-2");

        Assert.False(result.IsReplayed);
        Assert.Equal(PaymentStatus.Authorized, result.Response.Status);
        _bankClientMock.Verify(
            c => c.ProcessPaymentAsync(It.IsAny<BankSimulatorRequest>(), It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact]
    public async Task ProcessPaymentAsync_WhenSameIdempotencyKeyAndPayload_ReplaysWithoutCallingBankTwice()
    {
        var request = CreateRequest("2222405343248877");
        _bankClientMock
            .Setup(c => c.ProcessPaymentAsync(It.IsAny<BankSimulatorRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new BankSimulatorResponse { Authorized = true, AuthorizationCode = "auth-1" });

        var first = await _sut.ProcessPaymentAsync(request, idempotencyKey: "idem-key-1");
        var second = await _sut.ProcessPaymentAsync(request, idempotencyKey: "idem-key-1");

        Assert.False(first.IsReplayed);
        Assert.True(second.IsReplayed);
        Assert.Equal(first.Response.Id, second.Response.Id);

        _bankClientMock.Verify(
            c => c.ProcessPaymentAsync(It.IsAny<BankSimulatorRequest>(), It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact]
    public async Task ProcessPaymentAsync_WhenSameIdempotencyKeyDifferentPayload_ThrowsIdempotencyConflictException()
    {
        var request1 = CreateRequest("2222405343248877");
        var request2 = CreateRequest("2222405343248877");
        request2.Amount = 9999;

        _bankClientMock
            .Setup(c => c.ProcessPaymentAsync(It.IsAny<BankSimulatorRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new BankSimulatorResponse { Authorized = true, AuthorizationCode = "auth-1" });

        await _sut.ProcessPaymentAsync(request1, idempotencyKey: "idem-key-conflict");

        await Assert.ThrowsAsync<IdempotencyConflictException>(
            () => _sut.ProcessPaymentAsync(request2, idempotencyKey: "idem-key-conflict"));
    }

    [Fact]
    public async Task ProcessPaymentAsync_WhenBankUnavailable_DoesNotStoreAndRethrows()
    {
        var request = CreateRequest("2222405343248870");
        _bankClientMock
            .Setup(c => c.ProcessPaymentAsync(It.IsAny<BankSimulatorRequest>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new BankSimulatorUnavailableException("Bank returned 503"));

        await Assert.ThrowsAsync<BankSimulatorUnavailableException>(() => _sut.ProcessPaymentAsync(request));

        _repositoryMock.Verify(r => r.Add(It.IsAny<Payment>(), It.IsAny<string?>()), Times.Never);
    }

    [Fact]
    public void GetPayment_WhenPaymentExists_ReturnsMappedResponse()
    {
        var id = Guid.NewGuid();
        _repositoryMock
            .Setup(r => r.Get(id, Payment.DefaultMerchantId))
            .Returns(new Payment
            {
                Id = id,
                Status = PaymentStatus.Authorized,
                CardNumberLastFour = "0123",
                ExpiryMonth = 5,
                ExpiryYear = 2028,
                Currency = "GBP",
                Amount = 200
            });

        var result = _sut.GetPayment(id);

        Assert.NotNull(result);
        Assert.Equal(id, result.Id);
        Assert.Equal(PaymentStatus.Authorized, result.Status);
        Assert.Equal("0123", result.CardNumberLastFour);
    }

    [Fact]
    public void GetPayment_WhenPaymentDoesNotExist_ReturnsNull()
    {
        var id = Guid.NewGuid();
        _repositoryMock.Setup(r => r.Get(id, Payment.DefaultMerchantId)).Returns((Payment?)null);

        var result = _sut.GetPayment(id);

        Assert.Null(result);
    }

    private static PostPaymentRequest CreateRequest(string cardNumber)
    {
        return new PostPaymentRequest
        {
            CardNumber = cardNumber,
            ExpiryMonth = 12,
            ExpiryYear = 2028,
            Currency = "GBP",
            Amount = 1050,
            Cvv = "123"
        };
    }
}
