using System.Net;
using System.Text;

using Microsoft.Extensions.Logging.Abstractions;

using Moq;
using Moq.Protected;

using PaymentGateway.Api.Clients;
using PaymentGateway.Api.Models.BankSimulator;
using PaymentGateway.Api.Observability;

using Polly.Timeout;

namespace PaymentGateway.Api.Tests.Services;

public class BankSimulatorClientTests : IDisposable
{
    private readonly PaymentMetrics _metrics = new();

    public void Dispose()
    {
        _metrics.Dispose();
    }

    [Fact]
    public async Task ProcessPaymentAsync_WhenAuthorized_SendsSnakeCasePayloadAndReturnsResponse()
    {
        string? capturedBody = null;
        Uri? capturedUri = null;

        var handlerMock = CreateHandlerMock(async (request, _) =>
        {
            capturedUri = request.RequestUri;
            capturedBody = await request.Content!.ReadAsStringAsync();
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(
                    """{"authorized":true,"authorization_code":"0bb07405-6d44-4b50-a14f-7ae0beff13ad"}""",
                    Encoding.UTF8,
                    "application/json")
            };
        });

        var client = CreateClient(handlerMock.Object);

        var result = await client.ProcessPaymentAsync(new BankSimulatorRequest
        {
            CardNumber = "2222405343248877",
            ExpiryDate = "04/2028",
            Currency = "GBP",
            Amount = 100,
            Cvv = "123"
        });

        Assert.True(result.Authorized);
        Assert.Equal("0bb07405-6d44-4b50-a14f-7ae0beff13ad", result.AuthorizationCode);
        Assert.Equal(new Uri("http://localhost:8080/payments"), capturedUri);
        Assert.NotNull(capturedBody);
        Assert.Contains("\"card_number\":\"2222405343248877\"", capturedBody);
        Assert.Contains("\"expiry_date\":\"04/2028\"", capturedBody);
        Assert.Contains("\"currency\":\"GBP\"", capturedBody);
        Assert.Contains("\"amount\":100", capturedBody);
        Assert.Contains("\"cvv\":\"123\"", capturedBody);
    }

    [Fact]
    public async Task ProcessPaymentAsync_WhenDeclined_ReturnsUnauthorizedResponse()
    {
        var handlerMock = CreateHandlerMock((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(
                    """{"authorized":false,"authorization_code":""}""",
                    Encoding.UTF8,
                    "application/json")
            }));

        var client = CreateClient(handlerMock.Object);

        var result = await client.ProcessPaymentAsync(CreateRequest());

        Assert.False(result.Authorized);
    }

    [Fact]
    public async Task ProcessPaymentAsync_WhenBankReturns503_ThrowsBankSimulatorUnavailableException()
    {
        var handlerMock = CreateHandlerMock((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)));

        var client = CreateClient(handlerMock.Object);

        var ex = await Assert.ThrowsAsync<BankSimulatorUnavailableException>(
            () => client.ProcessPaymentAsync(CreateRequest()));

        Assert.Equal(HttpStatusCode.ServiceUnavailable, ex.StatusCode);
    }

    [Fact]
    public async Task ProcessPaymentAsync_WhenBankReturns400_ThrowsBankSimulatorBadGatewayException()
    {
        var handlerMock = CreateHandlerMock((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadRequest)));

        var client = CreateClient(handlerMock.Object);

        var ex = await Assert.ThrowsAsync<BankSimulatorBadGatewayException>(
            () => client.ProcessPaymentAsync(CreateRequest()));

        Assert.Equal(HttpStatusCode.BadRequest, ex.StatusCode);
    }

    [Fact]
    public async Task ProcessPaymentAsync_WhenBankTimesOut_ThrowsBankSimulatorTimeoutException()
    {
        var handlerMock = new Mock<HttpMessageHandler>();
        handlerMock
            .Protected()
            .Setup<Task<HttpResponseMessage>>(
                "SendAsync",
                ItExpr.IsAny<HttpRequestMessage>(),
                ItExpr.IsAny<CancellationToken>())
            .ThrowsAsync(new TimeoutRejectedException("Timed out"));

        var client = CreateClient(handlerMock.Object);

        await Assert.ThrowsAsync<BankSimulatorTimeoutException>(
            () => client.ProcessPaymentAsync(CreateRequest()));
    }

    [Fact]
    public async Task ProcessPaymentAsync_WhenCallerCancels_RethrowsOperationCanceledExceptionWithoutBankFailure()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        var handlerMock = CreateHandlerMock((_, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
        });

        var client = CreateClient(handlerMock.Object);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => client.ProcessPaymentAsync(CreateRequest(), cts.Token));
    }

    [Fact]
    public async Task ProcessPaymentAsync_WhenNetworkFails_ThrowsBankSimulatorUnavailableException()
    {
        var handlerMock = new Mock<HttpMessageHandler>();
        handlerMock
            .Protected()
            .Setup<Task<HttpResponseMessage>>(
                "SendAsync",
                ItExpr.IsAny<HttpRequestMessage>(),
                ItExpr.IsAny<CancellationToken>())
            .ThrowsAsync(new HttpRequestException("Connection refused"));

        var client = CreateClient(handlerMock.Object);

        await Assert.ThrowsAsync<BankSimulatorUnavailableException>(
            () => client.ProcessPaymentAsync(CreateRequest()));
    }

    private BankSimulatorClient CreateClient(HttpMessageHandler handler)
    {
        var httpClient = new HttpClient(handler)
        {
            BaseAddress = new Uri("http://localhost:8080")
        };

        return new BankSimulatorClient(httpClient, _metrics, NullLogger<BankSimulatorClient>.Instance);
    }

    private static Mock<HttpMessageHandler> CreateHandlerMock(
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> responder)
    {
        var handlerMock = new Mock<HttpMessageHandler>();
        handlerMock
            .Protected()
            .Setup<Task<HttpResponseMessage>>(
                "SendAsync",
                ItExpr.IsAny<HttpRequestMessage>(),
                ItExpr.IsAny<CancellationToken>())
            .Returns((HttpRequestMessage request, CancellationToken ct) => responder(request, ct));

        return handlerMock;
    }

    private static BankSimulatorRequest CreateRequest()
    {
        return new BankSimulatorRequest
        {
            CardNumber = "2222405343248870",
            ExpiryDate = "12/2028",
            Currency = "GBP",
            Amount = 100,
            Cvv = "123"
        };
    }
}
