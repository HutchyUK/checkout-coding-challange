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
using PaymentGateway.Api.Models.Responses;
using PaymentGateway.Api.Observability;
using PaymentGateway.Api.Services;

namespace PaymentGateway.Api.Tests.Services;

public class PaymentsServiceTests : IDisposable
{
    private readonly Mock<IBankSimulatorClient> _bankClientMock = new();
    private readonly Mock<IPaymentsRepository> _repositoryMock = new();
    private readonly InMemoryIdempotencyStore _idempotencyStore = new();
    private readonly PaymentMapper _mapper = new();
    private readonly PaymentMetrics _metrics = new();
    private readonly PaymentsService _sut;

    public PaymentsServiceTests()
    {
        _sut = new PaymentsService(
            _bankClientMock.Object,
            _repositoryMock.Object,
            _idempotencyStore,
            _mapper,
            _metrics,
            TimeProvider.System,
            Options.Create(new PaymentGatewayOptions { DuplicateWindowMinutes = 5 }),
            NullLogger<PaymentsService>.Instance);
    }

    public void Dispose()
    {
        _metrics.Dispose();
    }

    [Fact]
    public async Task ProcessPaymentAsync_WhenBankAuthorizes_StoresAndReturnsAuthorizedPayment()
    {
        var request = CreateRequest("2222405343248877");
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
        Assert.False(result.IsDuplicateDeclined);
        Assert.NotEqual(Guid.Empty, response.Id);
        Assert.Equal(PaymentStatus.Authorized, response.Status);
        Assert.Equal(8877, response.CardNumberLastFour);
        Assert.Equal(request.ExpiryMonth, response.ExpiryMonth);
        Assert.Equal(request.ExpiryYear, response.ExpiryYear);
        Assert.Equal(request.Currency, response.Currency);
        Assert.Equal(request.Amount, response.Amount);

        _repositoryMock.Verify(
            r => r.Add(It.Is<Payment>(p =>
                p.Id == response.Id &&
                p.Status == PaymentStatus.Authorized &&
                p.CardNumberLastFour == "8877" &&
                p.AuthorizationCode == "auth-code-1" &&
                !string.IsNullOrEmpty(p.Fingerprint))),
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
        Assert.Equal(8878, result.Response.CardNumberLastFour);

        _repositoryMock.Verify(
            r => r.Add(It.Is<Payment>(p => p.Id == result.Response.Id && p.Status == PaymentStatus.Declined)),
            Times.Once);
    }

    [Fact]
    public async Task ProcessPaymentAsync_WhenDuplicateDetected_DeclinesWithoutCallingBank()
    {
        var request = CreateRequest("2222405343248877");
        _repositoryMock
            .Setup(r => r.HasRecentAuthorizedDuplicate(It.IsAny<string>(), It.IsAny<DateTimeOffset>()))
            .Returns(true);

        var result = await _sut.ProcessPaymentAsync(request);

        Assert.True(result.IsDuplicateDeclined);
        Assert.Equal(PaymentStatus.Declined, result.Response.Status);

        _bankClientMock.Verify(
            c => c.ProcessPaymentAsync(It.IsAny<BankSimulatorRequest>(), It.IsAny<CancellationToken>()),
            Times.Never);

        _repositoryMock.Verify(
            r => r.Add(It.Is<Payment>(p => p.Status == PaymentStatus.Declined)),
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

        _repositoryMock.Verify(r => r.Add(It.IsAny<Payment>()), Times.Never);
    }

    [Fact]
    public void GetPayment_WhenPaymentExists_ReturnsMappedResponse()
    {
        var id = Guid.NewGuid();
        _repositoryMock
            .Setup(r => r.Get(id))
            .Returns(new Payment
            {
                Id = id,
                Status = PaymentStatus.Authorized,
                CardNumberLastFour = "1234",
                ExpiryMonth = 5,
                ExpiryYear = 2028,
                Currency = "GBP",
                Amount = 200
            });

        var result = _sut.GetPayment(id);

        Assert.NotNull(result);
        Assert.Equal(id, result.Id);
        Assert.Equal(PaymentStatus.Authorized, result.Status);
        Assert.Equal(1234, result.CardNumberLastFour);
    }

    [Fact]
    public void GetPayment_WhenPaymentDoesNotExist_ReturnsNull()
    {
        var id = Guid.NewGuid();
        _repositoryMock.Setup(r => r.Get(id)).Returns((Payment?)null);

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
