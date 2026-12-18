using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;

using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

using Moq;

using PaymentGateway.Api.Clients;
using PaymentGateway.Api.Controllers;
using PaymentGateway.Api.Models;
using PaymentGateway.Api.Models.BankSimulator;
using PaymentGateway.Api.Models.Requests;
using PaymentGateway.Api.Models.Responses;
using PaymentGateway.Api.Observability;
using PaymentGateway.Api.Services;

namespace PaymentGateway.Api.Tests;

[Collection("ApiIntegration")]
public class PaymentsControllerTests
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() }
    };

    [Fact]
    public async Task PostPayment_WhenAuthorized_Returns201AndCanBeRetrieved()
    {
        var bankClientMock = new Mock<IBankSimulatorClient>();
        bankClientMock
            .Setup(c => c.ProcessPaymentAsync(It.IsAny<BankSimulatorRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new BankSimulatorResponse
            {
                Authorized = true,
                AuthorizationCode = Guid.NewGuid().ToString()
            });

        using var host = CreateHost(bankClientMock.Object);

        var request = CreateValidRequest("2222405343240077");

        var postResponse = await host.Client.PostAsJsonAsync("/api/Payments", request);
        var created = await postResponse.Content.ReadFromJsonAsync<PostPaymentResponse>(JsonOptions);

        Assert.Equal(HttpStatusCode.Created, postResponse.StatusCode);
        Assert.NotNull(postResponse.Headers.Location);
        Assert.NotNull(created);
        Assert.Equal(PaymentStatus.Authorized, created.Status);
        Assert.Equal("0077", created.CardNumberLastFour);
        Assert.Equal(request.Currency, created.Currency);
        Assert.Equal(request.Amount, created.Amount);

        var getResponse = await host.Client.GetAsync($"/api/Payments/{created.Id}");
        var retrieved = await getResponse.Content.ReadFromJsonAsync<GetPaymentResponse>(JsonOptions);

        Assert.Equal(HttpStatusCode.OK, getResponse.StatusCode);
        Assert.NotNull(retrieved);
        Assert.Equal(created.Id, retrieved.Id);
        Assert.Equal(PaymentStatus.Authorized, retrieved.Status);
        Assert.Equal("0077", retrieved.CardNumberLastFour);
    }

    [Fact]
    public async Task PostPayment_WhenDeclined_Returns201AndCanBeRetrieved()
    {
        var bankClientMock = new Mock<IBankSimulatorClient>();
        bankClientMock
            .Setup(c => c.ProcessPaymentAsync(It.IsAny<BankSimulatorRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new BankSimulatorResponse
            {
                Authorized = false,
                AuthorizationCode = string.Empty
            });

        using var host = CreateHost(bankClientMock.Object);

        var postResponse = await host.Client.PostAsJsonAsync(
            "/api/Payments",
            CreateValidRequest("2222405343248878"));

        var created = await postResponse.Content.ReadFromJsonAsync<PostPaymentResponse>(JsonOptions);

        Assert.Equal(HttpStatusCode.Created, postResponse.StatusCode);
        Assert.NotNull(created);
        Assert.Equal(PaymentStatus.Declined, created.Status);
        Assert.Equal("8878", created.CardNumberLastFour);

        var getResponse = await host.Client.GetAsync($"/api/Payments/{created.Id}");
        var retrieved = await getResponse.Content.ReadFromJsonAsync<GetPaymentResponse>(JsonOptions);

        Assert.Equal(HttpStatusCode.OK, getResponse.StatusCode);
        Assert.NotNull(retrieved);
        Assert.Equal(PaymentStatus.Declined, retrieved.Status);
    }

    [Fact]
    public async Task PostPayment_WhenInvalidRequest_Returns400RejectedWithoutCallingBank()
    {
        var bankClientMock = new Mock<IBankSimulatorClient>();
        using var host = CreateHost(bankClientMock.Object);

        var invalidRequest = new PostPaymentRequest
        {
            CardNumber = "123",
            ExpiryMonth = 13,
            ExpiryYear = 2020,
            Currency = "ZZZ",
            Amount = 0,
            Cvv = "1"
        };

        var response = await host.Client.PostAsJsonAsync("/api/Payments", invalidRequest);
        var rejected = await response.Content.ReadFromJsonAsync<RejectedPaymentResponse>(JsonOptions);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.NotNull(rejected);
        Assert.Equal(PaymentStatus.Rejected, rejected.Status);
        Assert.NotEmpty(rejected.Message);
        Assert.NotEmpty(rejected.Errors);

        bankClientMock.Verify(
            c => c.ProcessPaymentAsync(It.IsAny<BankSimulatorRequest>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task PostPayment_WhenInvalidIdempotencyKeyHeader_Returns400WithoutCallingBank()
    {
        var bankClientMock = new Mock<IBankSimulatorClient>();
        using var host = CreateHost(bankClientMock.Object);

        using var msg = new HttpRequestMessage(HttpMethod.Post, "/api/Payments")
        {
            Content = JsonContent.Create(CreateValidRequest("2222405343248877"))
        };
        msg.Headers.Add(PaymentsController.IdempotencyKeyHeader, new string('k', 200));

        var response = await host.Client.SendAsync(msg);
        var error = await response.Content.ReadFromJsonAsync<ApiErrorResponse>(JsonOptions);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.NotNull(error);
        Assert.Contains("Idempotency-Key", error.Message);

        bankClientMock.Verify(
            c => c.ProcessPaymentAsync(It.IsAny<BankSimulatorRequest>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task PostPayment_WhenBankUnavailable_Returns503WithFriendlyMessage()
    {
        var bankClientMock = new Mock<IBankSimulatorClient>();
        bankClientMock
            .Setup(c => c.ProcessPaymentAsync(It.IsAny<BankSimulatorRequest>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new BankSimulatorUnavailableException("Bank returned 503", HttpStatusCode.ServiceUnavailable));

        using var host = CreateHost(bankClientMock.Object);

        var response = await host.Client.PostAsJsonAsync(
            "/api/Payments",
            CreateValidRequest("2222405343248870"));

        var error = await response.Content.ReadFromJsonAsync<ApiErrorResponse>(JsonOptions);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.NotNull(error);
        Assert.False(string.IsNullOrWhiteSpace(error.Message));
    }

    [Fact]
    public async Task PostPayment_WhenBankRejectsContractWith400_Returns502BadGateway()
    {
        var bankClientMock = new Mock<IBankSimulatorClient>();
        bankClientMock
            .Setup(c => c.ProcessPaymentAsync(It.IsAny<BankSimulatorRequest>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new BankSimulatorBadGatewayException("Bank returned 400", HttpStatusCode.BadRequest));

        using var host = CreateHost(bankClientMock.Object);

        var response = await host.Client.PostAsJsonAsync(
            "/api/Payments",
            CreateValidRequest("2222405343248877"));

        var error = await response.Content.ReadFromJsonAsync<ApiErrorResponse>(JsonOptions);

        Assert.Equal(HttpStatusCode.BadGateway, response.StatusCode);
        Assert.NotNull(error);
        Assert.False(string.IsNullOrWhiteSpace(error.CorrelationId));
    }

    [Fact]
    public async Task PostPayment_WhenBankTimesOut_Returns504GatewayTimeout()
    {
        var bankClientMock = new Mock<IBankSimulatorClient>();
        bankClientMock
            .Setup(c => c.ProcessPaymentAsync(It.IsAny<BankSimulatorRequest>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new BankSimulatorTimeoutException("Bank timed out"));

        using var host = CreateHost(bankClientMock.Object);

        var response = await host.Client.PostAsJsonAsync(
            "/api/Payments",
            CreateValidRequest("2222405343248877"));

        var error = await response.Content.ReadFromJsonAsync<ApiErrorResponse>(JsonOptions);

        Assert.Equal(HttpStatusCode.GatewayTimeout, response.StatusCode);
        Assert.NotNull(error);
        Assert.Contains("unknown", error.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task GetPayment_WhenNotFound_Returns404WithConsistentErrorResponse()
    {
        var bankClientMock = new Mock<IBankSimulatorClient>();
        using var host = CreateHost(bankClientMock.Object);

        var response = await host.Client.GetAsync($"/api/Payments/{Guid.NewGuid()}");
        var error = await response.Content.ReadFromJsonAsync<ApiErrorResponse>(JsonOptions);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.NotNull(error);
        Assert.Equal("Payment not found.", error.Message);
        Assert.False(string.IsNullOrWhiteSpace(error.CorrelationId));
    }

    [Fact]
    public async Task CorrelationId_EchoesValidHeaderSanitizesInvalidAndGeneratesWhenMissing()
    {
        var bankClientMock = new Mock<IBankSimulatorClient>();
        using var host = CreateHost(bankClientMock.Object);

        const string suppliedId = "merchant-trace_123.abc";
        using var requestWithHeader = new HttpRequestMessage(HttpMethod.Get, "/health/live");
        requestWithHeader.Headers.Add(CorrelationIdMiddleware.HeaderName, suppliedId);

        var echoedResponse = await host.Client.SendAsync(requestWithHeader);
        Assert.Equal(HttpStatusCode.OK, echoedResponse.StatusCode);
        Assert.Equal(suppliedId, echoedResponse.Headers.GetValues(CorrelationIdMiddleware.HeaderName).Single());

        // Oversized or disallowed characters must be replaced with a generated ID
        var oversizedId = new string('a', 100);
        using var oversizedRequest = new HttpRequestMessage(HttpMethod.Get, "/health/live");
        oversizedRequest.Headers.Add(CorrelationIdMiddleware.HeaderName, oversizedId);

        var sanitizedResponse = await host.Client.SendAsync(oversizedRequest);
        var returnedId = sanitizedResponse.Headers.GetValues(CorrelationIdMiddleware.HeaderName).Single();
        Assert.NotEqual(oversizedId, returnedId);
        Assert.True(returnedId.Length <= 64);

        var generatedResponse = await host.Client.GetAsync("/health/live");
        Assert.Equal(HttpStatusCode.OK, generatedResponse.StatusCode);
        Assert.False(string.IsNullOrWhiteSpace(
            generatedResponse.Headers.GetValues(CorrelationIdMiddleware.HeaderName).Single()));
    }

    [Fact]
    public async Task MetricsEndpoint_ExposesPrometheusMetricsAfterPayment()
    {
        var bankClientMock = new Mock<IBankSimulatorClient>();
        bankClientMock
            .Setup(c => c.ProcessPaymentAsync(It.IsAny<BankSimulatorRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new BankSimulatorResponse
            {
                Authorized = true,
                AuthorizationCode = Guid.NewGuid().ToString()
            });

        using var host = CreateHost(bankClientMock.Object);

        await host.Client.PostAsJsonAsync("/api/Payments", CreateValidRequest("2222405343248877"));

        var metricsResponse = await host.Client.GetAsync("/metrics");
        var metricsBody = await metricsResponse.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, metricsResponse.StatusCode);
        Assert.Contains("payments_processed", metricsBody);
    }

    [Fact]
    public async Task PostPayment_WhenUnexpectedExceptionOccurs_Returns500WithoutLeakingDetails()
    {
        var bankClientMock = new Mock<IBankSimulatorClient>();
        bankClientMock
            .Setup(c => c.ProcessPaymentAsync(It.IsAny<BankSimulatorRequest>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("Sensitive internal database detail"));

        using var host = CreateHost(bankClientMock.Object);

        var response = await host.Client.PostAsJsonAsync("/api/Payments", CreateValidRequest("2222405343248877"));
        var error = await response.Content.ReadFromJsonAsync<ApiErrorResponse>(JsonOptions);

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.NotNull(error);
        Assert.DoesNotContain("Sensitive internal database detail", error.Message);
        Assert.False(string.IsNullOrWhiteSpace(error.CorrelationId));
    }

    private static TestApiHost CreateHost(IBankSimulatorClient bankClient)
    {
        var repository = new PaymentsRepository();
        var rootFactory = new WebApplicationFactory<PaymentsController>();
        var configuredFactory = rootFactory.WithWebHostBuilder(builder =>
            builder.ConfigureServices(services =>
            {
                services.RemoveAll<IPaymentsRepository>();
                services.AddSingleton<IPaymentsRepository>(repository);

                services.RemoveAll<IBankSimulatorClient>();
                services.AddSingleton(bankClient);
            }));

        return new TestApiHost(rootFactory, configuredFactory, configuredFactory.CreateClient());
    }

    private static PostPaymentRequest CreateValidRequest(string cardNumber)
    {
        var future = DateTimeOffset.UtcNow.AddYears(1);

        return new PostPaymentRequest
        {
            CardNumber = cardNumber,
            ExpiryMonth = future.Month,
            ExpiryYear = future.Year,
            Currency = "GBP",
            Amount = 1050,
            Cvv = "123"
        };
    }

    private sealed class TestApiHost(
        WebApplicationFactory<PaymentsController> rootFactory,
        WebApplicationFactory<PaymentsController> configuredFactory,
        HttpClient client) : IDisposable
    {
        public HttpClient Client { get; } = client;

        public void Dispose()
        {
            Client.Dispose();
            configuredFactory.Dispose();
            rootFactory.Dispose();
        }
    }
}
