using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

using PaymentGateway.Api.Controllers;
using PaymentGateway.Api.Models;
using PaymentGateway.Api.Models.Requests;
using PaymentGateway.Api.Models.Responses;
using PaymentGateway.Api.Observability;
using PaymentGateway.Common.Models;

namespace PaymentGateway.Api.Tests.Integration;

[Collection("ApiIntegration")]
public class PaymentScenarioTests
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() }
    };

    [Fact]
    public async Task Scenario1_AuthorizedPayment_FullLifecycle_PostGetViaLocationAndMetrics()
    {
        using var factory = new ScenarioTestFactory();
        using var client = factory.CreateClient();

        const string correlationId = "scenario-auth-001";
        var request = CreateValidRequest("2222405343248877", "GBP", 1050, "456");

        using var postMessage = new HttpRequestMessage(HttpMethod.Post, "/api/Payments")
        {
            Content = JsonContent.Create(request)
        };
        postMessage.Headers.Add(CorrelationIdMiddleware.HeaderName, correlationId);

        var postResponse = await client.SendAsync(postMessage);
        var postRawBody = await postResponse.Content.ReadAsStringAsync();
        var created = JsonSerializer.Deserialize<PostPaymentResponse>(postRawBody, JsonOptions);

        Assert.Equal(HttpStatusCode.Created, postResponse.StatusCode);
        Assert.NotNull(postResponse.Headers.Location);
        Assert.Equal(correlationId, postResponse.Headers.GetValues(CorrelationIdMiddleware.HeaderName).Single());
        Assert.NotNull(created);
        Assert.NotEqual(Guid.Empty, created.Id);
        Assert.Equal(PaymentStatus.Authorized, created.Status);
        Assert.Equal("8877", created.CardNumberLastFour);
        Assert.Equal(request.ExpiryMonth, created.ExpiryMonth);
        Assert.Equal(request.ExpiryYear, created.ExpiryYear);
        Assert.Equal("GBP", created.Currency);
        Assert.Equal(1050, created.Amount);

        // PCI-DSS safety: full card number and CVV must never appear in API responses
        Assert.DoesNotContain(request.CardNumber, postRawBody);
        Assert.DoesNotContain(request.Cvv, postRawBody);

        // Follow the exact Location header returned by 201 Created
        var getResponse = await client.GetAsync(postResponse.Headers.Location);
        var getRawBody = await getResponse.Content.ReadAsStringAsync();
        var retrieved = JsonSerializer.Deserialize<GetPaymentResponse>(getRawBody, JsonOptions);

        Assert.Equal(HttpStatusCode.OK, getResponse.StatusCode);
        Assert.NotNull(retrieved);
        Assert.Equal(created.Id, retrieved.Id);
        Assert.Equal(created.Status, retrieved.Status);
        Assert.Equal(created.CardNumberLastFour, retrieved.CardNumberLastFour);
        Assert.Equal(created.ExpiryMonth, retrieved.ExpiryMonth);
        Assert.Equal(created.ExpiryYear, retrieved.ExpiryYear);
        Assert.Equal(created.Currency, retrieved.Currency);
        Assert.Equal(created.Amount, retrieved.Amount);
        Assert.DoesNotContain(request.CardNumber, getRawBody);

        // Verify metrics were recorded
        var metricsResponse = await client.GetAsync("/metrics");
        var metricsBody = await metricsResponse.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, metricsResponse.StatusCode);
        Assert.Contains("currency=\"GBP\",status=\"authorized\"", metricsBody);
        Assert.Contains("payments_bank_simulator_duration_milliseconds", metricsBody);
        Assert.Contains("outcome=\"success\"", metricsBody);
    }

    [Fact]
    public async Task Scenario2_DeclinedPayment_FullLifecycle_PostGetAndMetrics()
    {
        using var factory = new ScenarioTestFactory();
        using var client = factory.CreateClient();

        var request = CreateValidRequest("2222405343248878", "USD", 2500);

        var postResponse = await client.PostAsJsonAsync("/api/Payments", request);
        var created = await postResponse.Content.ReadFromJsonAsync<PostPaymentResponse>(JsonOptions);

        Assert.Equal(HttpStatusCode.Created, postResponse.StatusCode);
        Assert.NotNull(created);
        Assert.Equal(PaymentStatus.Declined, created.Status);
        Assert.Equal("8878", created.CardNumberLastFour);

        var getResponse = await client.GetAsync($"/api/Payments/{created.Id}");
        var retrieved = await getResponse.Content.ReadFromJsonAsync<GetPaymentResponse>(JsonOptions);

        Assert.Equal(HttpStatusCode.OK, getResponse.StatusCode);
        Assert.NotNull(retrieved);
        Assert.Equal(created.Id, retrieved.Id);
        Assert.Equal(PaymentStatus.Declined, retrieved.Status);
        Assert.Equal("8878", retrieved.CardNumberLastFour);
        Assert.Equal("USD", retrieved.Currency);
        Assert.Equal(2500, retrieved.Amount);

        var metricsBody = await client.GetStringAsync("/metrics");
        Assert.Contains("currency=\"USD\",status=\"declined\"", metricsBody);
    }

    [Fact]
    public async Task Scenario3_MultiPaymentIsolation_MixedOutcomes_VerifyStorageAndMetrics()
    {
        using var factory = new ScenarioTestFactory();
        using var client = factory.CreateClient();

        // 1. Authorized (GBP)
        var authPost = await client.PostAsJsonAsync("/api/Payments", CreateValidRequest("2222405343241111", "GBP", 100));
        var authPayment = await authPost.Content.ReadFromJsonAsync<PostPaymentResponse>(JsonOptions);

        // 2. Declined (EUR)
        var declinedPost = await client.PostAsJsonAsync("/api/Payments", CreateValidRequest("2222405343242222", "EUR", 200));
        var declinedPayment = await declinedPost.Content.ReadFromJsonAsync<PostPaymentResponse>(JsonOptions);

        // 3. Rejected (invalid currency & short card)
        var rejectedPost = await client.PostAsJsonAsync("/api/Payments", CreateValidRequest("123", "JPY", 300));
        var rejectedBody = await rejectedPost.Content.ReadFromJsonAsync<RejectedPaymentResponse>(JsonOptions);

        // 4. Bank 503 (card ending in 0)
        var unavailablePost = await client.PostAsJsonAsync("/api/Payments", CreateValidRequest("2222405343243330", "USD", 400));

        Assert.Equal(HttpStatusCode.Created, authPost.StatusCode);
        Assert.Equal(HttpStatusCode.Created, declinedPost.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, rejectedPost.StatusCode);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, unavailablePost.StatusCode);
        Assert.NotNull(authPayment);
        Assert.NotNull(declinedPayment);
        Assert.NotNull(rejectedBody);
        Assert.Equal(PaymentStatus.Rejected, rejectedBody.Status);

        // Bank should have been called exactly 3 times (authorized, declined, 503 — NOT rejected)
        Assert.Equal(3, factory.BankHandler.PaymentRequests.Count);

        // Verify isolated retrieval of each persisted payment
        var retrievedAuth = await client.GetFromJsonAsync<GetPaymentResponse>($"/api/Payments/{authPayment.Id}", JsonOptions);
        var retrievedDeclined = await client.GetFromJsonAsync<GetPaymentResponse>($"/api/Payments/{declinedPayment.Id}", JsonOptions);

        Assert.NotNull(retrievedAuth);
        Assert.Equal(PaymentStatus.Authorized, retrievedAuth.Status);
        Assert.Equal("1111", retrievedAuth.CardNumberLastFour);
        Assert.Equal("GBP", retrievedAuth.Currency);
        Assert.Equal(100, retrievedAuth.Amount);

        Assert.NotNull(retrievedDeclined);
        Assert.Equal(PaymentStatus.Declined, retrievedDeclined.Status);
        Assert.Equal("2222", retrievedDeclined.CardNumberLastFour);
        Assert.Equal("EUR", retrievedDeclined.Currency);
        Assert.Equal(200, retrievedDeclined.Amount);

        // Unknown payment ID returns 404 with CorrelationId
        var notFoundResponse = await client.GetAsync($"/api/Payments/{Guid.NewGuid()}");
        var notFoundError = await notFoundResponse.Content.ReadFromJsonAsync<ApiErrorResponse>(JsonOptions);
        Assert.Equal(HttpStatusCode.NotFound, notFoundResponse.StatusCode);
        Assert.NotNull(notFoundError);
        Assert.False(string.IsNullOrWhiteSpace(notFoundError.CorrelationId));

        // Metrics reflect all four outcomes
        var metricsBody = await client.GetStringAsync("/metrics");
        Assert.Contains("status=\"authorized\"", metricsBody);
        Assert.Contains("status=\"declined\"", metricsBody);
        Assert.Contains("status=\"rejected\"", metricsBody);
        Assert.Contains("status=\"unavailable\"", metricsBody);
    }

    [Fact]
    public async Task Scenario4_ValidationRejection_ThenCorrectedRetry_SucceedsAndPersists()
    {
        using var factory = new ScenarioTestFactory();
        using var client = factory.CreateClient();

        // Submit invalid request (past expiry and non-numeric CVV)
        var invalidRequest = CreateValidRequest("2222405343248877", "GBP", 500, "12a");
        invalidRequest.ExpiryYear = 2020;

        var rejectedResponse = await client.PostAsJsonAsync("/api/Payments", invalidRequest);
        var rejected = await rejectedResponse.Content.ReadFromJsonAsync<RejectedPaymentResponse>(JsonOptions);

        Assert.Equal(HttpStatusCode.BadRequest, rejectedResponse.StatusCode);
        Assert.NotNull(rejected);
        Assert.Equal(PaymentStatus.Rejected, rejected.Status);
        Assert.NotEmpty(rejected.Errors);
        Assert.False(string.IsNullOrWhiteSpace(rejected.CorrelationId));
        Assert.Empty(factory.BankHandler.PaymentRequests);

        // Correct the payload and resubmit
        var correctedRequest = CreateValidRequest("2222405343248877", "GBP", 500, "123");
        var createdResponse = await client.PostAsJsonAsync("/api/Payments", correctedRequest);
        var created = await createdResponse.Content.ReadFromJsonAsync<PostPaymentResponse>(JsonOptions);

        Assert.Equal(HttpStatusCode.Created, createdResponse.StatusCode);
        Assert.NotNull(created);
        Assert.Equal(PaymentStatus.Authorized, created.Status);
        Assert.Single(factory.BankHandler.PaymentRequests);

        var retrieved = await client.GetFromJsonAsync<GetPaymentResponse>($"/api/Payments/{created.Id}", JsonOptions);
        Assert.NotNull(retrieved);
        Assert.Equal(created.Id, retrieved.Id);
        Assert.Equal(500, retrieved.Amount);
    }

    [Fact]
    public async Task Scenario5_BankOutageAndRecovery_HealthProbesAndPaymentFlow()
    {
        using var factory = new ScenarioTestFactory();
        using var client = factory.CreateClient();

        // Simulate complete acquiring bank outage
        factory.BankHandler.IsAvailable = false;

        var failedPost = await client.PostAsJsonAsync("/api/Payments", CreateValidRequest("2222405343248877", "GBP", 750));
        var error = await failedPost.Content.ReadFromJsonAsync<ApiErrorResponse>(JsonOptions);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, failedPost.StatusCode);
        Assert.NotNull(error);
        Assert.False(string.IsNullOrWhiteSpace(error.Message));
        Assert.False(string.IsNullOrWhiteSpace(error.CorrelationId));

        // Liveness remains Healthy, Readiness reports Unhealthy
        var liveDuringOutage = await client.GetAsync("/health/live");
        var readyDuringOutage = await client.GetAsync("/health/ready");

        Assert.Equal(HttpStatusCode.OK, liveDuringOutage.StatusCode);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, readyDuringOutage.StatusCode);

        // Bank recovers
        factory.BankHandler.IsAvailable = true;

        var readyAfterRecovery = await client.GetAsync("/health/ready");
        Assert.Equal(HttpStatusCode.OK, readyAfterRecovery.StatusCode);

        // Payment now succeeds and can be retrieved
        var postAfterRecovery = await client.PostAsJsonAsync("/api/Payments", CreateValidRequest("2222405343248877", "GBP", 750));
        var created = await postAfterRecovery.Content.ReadFromJsonAsync<PostPaymentResponse>(JsonOptions);

        Assert.Equal(HttpStatusCode.Created, postAfterRecovery.StatusCode);
        Assert.NotNull(created);

        var retrieved = await client.GetFromJsonAsync<GetPaymentResponse>($"/api/Payments/{created.Id}", JsonOptions);
        Assert.NotNull(retrieved);
        Assert.Equal(created.Id, retrieved.Id);
        Assert.Equal(PaymentStatus.Authorized, retrieved.Status);
    }

    [Fact]
    public async Task Scenario6_ConcurrentPaymentsAndRetrievals_AreThreadSafeAndIsolated()
    {
        using var factory = new ScenarioTestFactory();
        using var client = factory.CreateClient();

        var currencies = new[] { "GBP", "USD", "EUR" };

        // Fire 10 concurrent POST requests (alternating odd/even, never ending in 0)
        var lastFourValues = new[] { "1001", "1002", "1003", "1004", "1005", "1006", "1007", "1008", "1009", "1012" };
        var postTasks = lastFourValues.Select(async (lastFour, index) =>
        {
            var request = CreateValidRequest($"222240534324{lastFour}", currencies[index % 3], (index + 1) * 100);
            var response = await client.PostAsJsonAsync("/api/Payments", request);
            Assert.Equal(HttpStatusCode.Created, response.StatusCode);

            var created = await response.Content.ReadFromJsonAsync<PostPaymentResponse>(JsonOptions);
            Assert.NotNull(created);
            var expectedStatus = (lastFour[^1] - '0') % 2 == 1 ? PaymentStatus.Authorized : PaymentStatus.Declined;
            return new
            {
                ExpectedLastFour = lastFour,
                ExpectedStatus = expectedStatus,
                Created = created
            };
        });

        var results = await Task.WhenAll(postTasks);

        // All 10 payments must have unique IDs
        Assert.Equal(10, results.Select(r => r.Created.Id).Distinct().Count());

        // Fire 10 concurrent GET requests and verify exact data integrity
        var getTasks = results.Select(async item =>
        {
            var retrieved = await client.GetFromJsonAsync<GetPaymentResponse>($"/api/Payments/{item.Created.Id}", JsonOptions);
            Assert.NotNull(retrieved);
            Assert.Equal(item.Created.Id, retrieved.Id);
            Assert.Equal(item.ExpectedStatus, retrieved.Status);
            Assert.Equal(item.ExpectedLastFour, retrieved.CardNumberLastFour);
            Assert.Equal(item.Created.Currency, retrieved.Currency);
            Assert.Equal(item.Created.Amount, retrieved.Amount);
        });

        await Task.WhenAll(getTasks);
    }

    [Fact]
    public async Task Scenario7_LeadingZeroCardAndCvv_PreservesLeadingZerosInWireAndApiResponses()
    {
        using var factory = new ScenarioTestFactory();
        using var client = factory.CreateClient();

        var futureYear = DateTimeOffset.UtcNow.Year + 2;
        var request = new PostPaymentRequest
        {
            CardNumber = "2222405343240041",
            ExpiryMonth = 4,
            ExpiryYear = futureYear,
            Currency = "GBP",
            Amount = 1999,
            Cvv = "007"
        };

        var postResponse = await client.PostAsJsonAsync("/api/Payments", request);
        var postRawBody = await postResponse.Content.ReadAsStringAsync();
        var created = JsonSerializer.Deserialize<PostPaymentResponse>(postRawBody, JsonOptions);

        Assert.Equal(HttpStatusCode.Created, postResponse.StatusCode);
        Assert.NotNull(created);
        Assert.Equal(PaymentStatus.Authorized, created.Status);
        Assert.Equal("0041", created.CardNumberLastFour);
        Assert.Contains("\"cardNumberLastFour\":\"0041\"", postRawBody);
        Assert.DoesNotContain("2222405343240041", postRawBody);
        Assert.DoesNotContain("007", postRawBody);

        // Verify exact snake_case wire payload sent to the acquiring bank
        var bankRequest = Assert.Single(factory.BankHandler.PaymentRequests);
        Assert.NotNull(bankRequest.Body);
        Assert.Contains("\"card_number\":\"2222405343240041\"", bankRequest.Body);
        Assert.Contains($"\"expiry_date\":\"04/{futureYear}\"", bankRequest.Body);
        Assert.Contains("\"currency\":\"GBP\"", bankRequest.Body);
        Assert.Contains("\"amount\":1999", bankRequest.Body);
        Assert.Contains("\"cvv\":\"007\"", bankRequest.Body);

        // Verify both domain model and GET API response preserve "0041"
        var storedDomainPayment = factory.Repository.Get(created.Id);
        Assert.NotNull(storedDomainPayment);
        Assert.Equal("0041", storedDomainPayment.CardNumberLastFour);

        var retrieved = await client.GetFromJsonAsync<GetPaymentResponse>($"/api/Payments/{created.Id}", JsonOptions);
        Assert.NotNull(retrieved);
        Assert.Equal("0041", retrieved.CardNumberLastFour);
    }

    [Fact]
    public async Task Scenario8_IdempotencyKey_ReplaysCachedResponseAndRejectsConflictingPayload()
    {
        using var factory = new ScenarioTestFactory();
        using var client = factory.CreateClient();

        const string idempotencyKey = "merchant-order-42";
        var request = CreateValidRequest("2222405343248877", "GBP", 1050);

        // First call creates payment
        using var firstMsg = new HttpRequestMessage(HttpMethod.Post, "/api/Payments")
        {
            Content = JsonContent.Create(request)
        };
        firstMsg.Headers.Add(PaymentsController.IdempotencyKeyHeader, idempotencyKey);

        var firstResponse = await client.SendAsync(firstMsg);
        var firstPayment = await firstResponse.Content.ReadFromJsonAsync<PostPaymentResponse>(JsonOptions);

        Assert.Equal(HttpStatusCode.Created, firstResponse.StatusCode);
        Assert.Equal("no-store", firstResponse.Headers.CacheControl?.ToString());
        Assert.NotNull(firstPayment);

        // Second call with same key + same payload replays cached response without hitting bank again
        using var replayMsg = new HttpRequestMessage(HttpMethod.Post, "/api/Payments")
        {
            Content = JsonContent.Create(request)
        };
        replayMsg.Headers.Add(PaymentsController.IdempotencyKeyHeader, idempotencyKey);

        var replayResponse = await client.SendAsync(replayMsg);
        var replayedPayment = await replayResponse.Content.ReadFromJsonAsync<PostPaymentResponse>(JsonOptions);

        Assert.Equal(HttpStatusCode.OK, replayResponse.StatusCode);
        Assert.Equal("true", replayResponse.Headers.GetValues(PaymentsController.IdempotentReplayedHeader).Single());
        Assert.NotNull(replayedPayment);
        Assert.Equal(firstPayment.Id, replayedPayment.Id);
        Assert.Single(factory.BankHandler.PaymentRequests);

        // Third call with same key + different payload returns 409 Conflict
        var differentRequest = CreateValidRequest("2222405343248877", "GBP", 9999);
        using var conflictMsg = new HttpRequestMessage(HttpMethod.Post, "/api/Payments")
        {
            Content = JsonContent.Create(differentRequest)
        };
        conflictMsg.Headers.Add(PaymentsController.IdempotencyKeyHeader, idempotencyKey);

        var conflictResponse = await client.SendAsync(conflictMsg);
        var conflictError = await conflictResponse.Content.ReadFromJsonAsync<ApiErrorResponse>(JsonOptions);

        Assert.Equal(HttpStatusCode.Conflict, conflictResponse.StatusCode);
        Assert.NotNull(conflictError);
        Assert.False(string.IsNullOrWhiteSpace(conflictError.CorrelationId));
        Assert.Single(factory.BankHandler.PaymentRequests);
    }

    [Fact]
    public async Task Scenario9_DuplicateProtection_BlocksUnkeyedWith409AndAllowsRepeatWithNewIdempotencyKey()
    {
        using var factory = new ScenarioTestFactory();
        using var client = factory.CreateClient();

        var request = CreateValidRequest("2222405343248877", "GBP", 1200);

        var firstResponse = await client.PostAsJsonAsync("/api/Payments", request);
        var firstPayment = await firstResponse.Content.ReadFromJsonAsync<PostPaymentResponse>(JsonOptions);

        Assert.Equal(HttpStatusCode.Created, firstResponse.StatusCode);
        Assert.NotNull(firstPayment);
        Assert.Equal(PaymentStatus.Authorized, firstPayment.Status);

        // Identical unkeyed payment within duplicate window -> 409 Conflict without calling bank or fabricating Declined
        var duplicateResponse = await client.PostAsJsonAsync("/api/Payments", request);
        var duplicateError = await duplicateResponse.Content.ReadFromJsonAsync<ApiErrorResponse>(JsonOptions);

        Assert.Equal(HttpStatusCode.Conflict, duplicateResponse.StatusCode);
        Assert.NotNull(duplicateError);
        Assert.False(string.IsNullOrWhiteSpace(duplicateError.CorrelationId));
        Assert.Single(factory.BankHandler.PaymentRequests);

        // Only the single real authorized payment exists (no fabricated Declined payment)
        var storedList = await client.GetFromJsonAsync<PagedResponse<GetPaymentResponse>>("/api/Payments", JsonOptions);
        Assert.NotNull(storedList);
        Assert.Equal(1, storedList.TotalCount);

        // Supplying a new Idempotency-Key allows an intentional repeat purchase (e.g., two identical coffees)
        using var repeatMsg = new HttpRequestMessage(HttpMethod.Post, "/api/Payments")
        {
            Content = JsonContent.Create(request)
        };
        repeatMsg.Headers.Add(PaymentsController.IdempotencyKeyHeader, "second-coffee-key");

        var repeatResponse = await client.SendAsync(repeatMsg);
        var repeatPayment = await repeatResponse.Content.ReadFromJsonAsync<PostPaymentResponse>(JsonOptions);

        Assert.Equal(HttpStatusCode.Created, repeatResponse.StatusCode);
        Assert.NotNull(repeatPayment);
        Assert.NotEqual(firstPayment.Id, repeatPayment.Id);
        Assert.Equal(PaymentStatus.Authorized, repeatPayment.Status);
        Assert.Equal(2, factory.BankHandler.PaymentRequests.Count);
    }

    [Fact]
    public async Task Scenario10_JsonBatchImport_PartialSuccessAndUpfrontValidationAbort()
    {
        using var factory = new ScenarioTestFactory();
        using var client = factory.CreateClient();

        var mixedBatch = new List<PostPaymentRequest>
        {
            CreateValidRequest("2222405343245551", "GBP", 100),
            CreateValidRequest("123", "JPY", 0), // invalid
            CreateValidRequest("2222405343245552", "EUR", 250)
        };

        // 1. failOnError=true with invalid item -> aborts BEFORE any bank calls (400 Bad Request)
        var atomicResponse = await client.PostAsJsonAsync("/api/Payments/import?failOnError=true", mixedBatch);
        var atomicResult = await atomicResponse.Content.ReadFromJsonAsync<ImportPaymentsResponse>(JsonOptions);

        Assert.Equal(HttpStatusCode.BadRequest, atomicResponse.StatusCode);
        Assert.NotNull(atomicResult);
        Assert.True(atomicResult.Aborted);
        Assert.False(atomicResult.PartialCommit);
        Assert.Equal(0, atomicResult.SucceededCount);
        Assert.Empty(factory.BankHandler.PaymentRequests);

        var emptyList = await client.GetFromJsonAsync<PagedResponse<GetPaymentResponse>>("/api/Payments", JsonOptions);
        Assert.NotNull(emptyList);
        Assert.Equal(0, emptyList.TotalCount);

        // 2. failOnError=false -> processes valid items and marks invalid item as Rejected
        var partialResponse = await client.PostAsJsonAsync("/api/Payments/import?failOnError=false", mixedBatch);
        var partialResult = await partialResponse.Content.ReadFromJsonAsync<ImportPaymentsResponse>(JsonOptions);

        Assert.Equal(HttpStatusCode.OK, partialResponse.StatusCode);
        Assert.NotNull(partialResult);
        Assert.False(partialResult.Aborted);
        Assert.False(partialResult.PartialCommit);
        Assert.Equal(3, partialResult.TotalCount);
        Assert.Equal(2, partialResult.SucceededCount);
        Assert.Equal(1, partialResult.FailedCount);
        Assert.Equal(PaymentStatus.Authorized, partialResult.Results[0].Status);
        Assert.Equal(PaymentStatus.Rejected, partialResult.Results[1].Status);
        Assert.Equal(PaymentStatus.Declined, partialResult.Results[2].Status);

        var allPayments = await client.GetFromJsonAsync<PagedResponse<GetPaymentResponse>>("/api/Payments", JsonOptions);
        Assert.NotNull(allPayments);
        Assert.Equal(2, allPayments.TotalCount);
    }

    [Fact]
    public async Task Scenario11_CsvBatchImport_ThenFilteredGetByAllAndByCardLastFour()
    {
        using var factory = new ScenarioTestFactory();
        using var client = factory.CreateClient();

        var futureYear = DateTimeOffset.UtcNow.Year + 2;
        var csv = $"""
            CardNumber,ExpiryMonth,ExpiryYear,Currency,Amount,Cvv
            2222405343247771,6,{futureYear},GBP,500,123
            2222405343247771,6,{futureYear},GBP,2500,123
            2222405343247772,6,{futureYear},USD,1500,456
            """;

        using var csvContent = new StringContent(csv, Encoding.UTF8, "text/csv");
        var importResponse = await client.PostAsync("/api/Payments/import/csv?failOnError=true", csvContent);
        var importResult = await importResponse.Content.ReadFromJsonAsync<ImportPaymentsResponse>(JsonOptions);

        Assert.Equal(HttpStatusCode.OK, importResponse.StatusCode);
        Assert.NotNull(importResult);
        Assert.Equal(3, importResult.SucceededCount);
        Assert.False(importResult.Aborted);

        // Filter GET /api/Payments by minAmount and status
        var filteredAll = await client.GetFromJsonAsync<PagedResponse<GetPaymentResponse>>(
            "/api/Payments?status=Authorized&minAmount=1000", JsonOptions);

        Assert.NotNull(filteredAll);
        Assert.Equal(1, filteredAll.TotalCount);
        Assert.Equal(2500, filteredAll.Items[0].Amount);

        // Filter GET /api/Payments/card/{lastFour} with maxAmount
        var byCard = await client.GetFromJsonAsync<PagedResponse<GetPaymentResponse>>(
            "/api/Payments/card/7771?maxAmount=1000", JsonOptions);

        Assert.NotNull(byCard);
        Assert.Equal(1, byCard.TotalCount);
        Assert.Equal("7771", byCard.Items[0].CardNumberLastFour);
        Assert.Equal(500, byCard.Items[0].Amount);
    }

    [Fact]
    public async Task Scenario12_CircuitBreaker_OpensAfterConsecutive503FailuresAndReturnsRetryAfter()
    {
        var overrides = new Dictionary<string, string?>
        {
            ["BankSimulator:CircuitBreakerMinimumThroughput"] = "2",
            ["BankSimulator:CircuitBreakerFailureRatio"] = "0.5",
            ["BankSimulator:CircuitBreakerBreakDurationSeconds"] = "30"
        };

        using var factory = new ScenarioTestFactory(overrides);
        using var client = factory.CreateClient();

        // Trigger 2 consecutive 503 responses (card ending in 0) to trip the circuit breaker
        var failCard = CreateValidRequest("2222405343248870", "GBP", 100);
        var firstFail = await client.PostAsJsonAsync("/api/Payments", failCard);
        var secondFail = await client.PostAsJsonAsync("/api/Payments", failCard);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, firstFail.StatusCode);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, secondFail.StatusCode);
        Assert.Equal(2, factory.BankHandler.PaymentRequests.Count);

        // Third call with a valid card should fail fast (circuit open) without hitting the bank handler
        var thirdCall = await client.PostAsJsonAsync("/api/Payments", CreateValidRequest("2222405343248877", "GBP", 100));

        Assert.Equal(HttpStatusCode.ServiceUnavailable, thirdCall.StatusCode);
        Assert.True(thirdCall.Headers.Contains("Retry-After"));
        Assert.Equal(2, factory.BankHandler.PaymentRequests.Count);
    }

    [Fact]
    public async Task Scenario13_MidBatchBank503_WithFailOnErrorTrue_PreservesAuthorizedPaymentAndHaltsRemaining()
    {
        using var factory = new ScenarioTestFactory();
        using var client = factory.CreateClient();

        var batch = new List<PostPaymentRequest>
        {
            CreateValidRequest("2222405343246661", "GBP", 100), // valid & authorized
            CreateValidRequest("2222405343246660", "GBP", 200), // triggers bank 503
            CreateValidRequest("2222405343246663", "GBP", 300)  // must NOT be sent
        };

        var importResponse = await client.PostAsJsonAsync("/api/Payments/import?failOnError=true", batch);
        var importResult = await importResponse.Content.ReadFromJsonAsync<ImportPaymentsResponse>(JsonOptions);

        Assert.Equal(HttpStatusCode.MultiStatus, importResponse.StatusCode);
        Assert.NotNull(importResult);
        Assert.True(importResult.Aborted);
        Assert.True(importResult.PartialCommit);
        Assert.Equal(1, importResult.SucceededCount);
        Assert.Equal(2, importResult.FailedCount);

        // Item 0 was authorized by the bank and MUST remain preserved (never deleted locally)
        Assert.Equal(PaymentStatus.Authorized, importResult.Results[0].Status);
        Assert.NotNull(importResult.Results[0].Payment);
        Assert.Equal(PaymentStatus.Rejected, importResult.Results[1].Status);
        Assert.Equal(PaymentStatus.Rejected, importResult.Results[2].Status);

        // Bank was called for item 0 and item 1 only (item 2 halted)
        Assert.Equal(2, factory.BankHandler.PaymentRequests.Count);

        // Item 0 remains retrievable via GET /api/Payments/{id}
        var persistedId = importResult.Results[0].Payment!.Id;
        var retrieved = await client.GetFromJsonAsync<GetPaymentResponse>($"/api/Payments/{persistedId}", JsonOptions);
        Assert.NotNull(retrieved);
        Assert.Equal(PaymentStatus.Authorized, retrieved.Status);
        Assert.Equal("6661", retrieved.CardNumberLastFour);
    }

    [Fact]
    public async Task Scenario14_MultipartCsvUpload_PartialMalformedAndHeaderOnlyRejection()
    {
        using var factory = new ScenarioTestFactory();
        using var client = factory.CreateClient();

        var futureYear = DateTimeOffset.UtcNow.Year + 2;
        var csv = $"""
            CardNumber,ExpiryMonth,ExpiryYear,Currency,Amount,Cvv
            2222405343249991,5,{futureYear},GBP,800,123
            bad-row-missing-columns,5
            2222405343249992,5,{futureYear},EUR,not-a-number,456
            2222405343249994,5,{futureYear},USD,1200,789
            """;

        using var form = new MultipartFormDataContent();
        form.Add(new ByteArrayContent(Encoding.UTF8.GetBytes(csv)), "file", "payments.csv");

        var uploadResponse = await client.PostAsync("/api/Payments/import/csv?failOnError=false", form);
        var result = await uploadResponse.Content.ReadFromJsonAsync<ImportPaymentsResponse>(JsonOptions);

        Assert.Equal(HttpStatusCode.OK, uploadResponse.StatusCode);
        Assert.NotNull(result);
        Assert.False(result.Aborted);
        Assert.Equal(4, result.TotalCount);
        Assert.Equal(2, result.SucceededCount);
        Assert.Equal(2, result.FailedCount);
        Assert.Equal(PaymentStatus.Authorized, result.Results[0].Status);
        Assert.Equal(PaymentStatus.Rejected, result.Results[1].Status);
        Assert.Equal(PaymentStatus.Rejected, result.Results[2].Status);
        Assert.Equal(PaymentStatus.Declined, result.Results[3].Status);

        // Only the 2 valid rows were persisted
        var stored = await client.GetFromJsonAsync<PagedResponse<GetPaymentResponse>>("/api/Payments", JsonOptions);
        Assert.NotNull(stored);
        Assert.Equal(2, stored.TotalCount);

        // Header-only CSV returns 400 Bad Request
        using var headerOnlyContent = new StringContent("CardNumber,ExpiryMonth,ExpiryYear,Currency,Amount,Cvv\n", Encoding.UTF8, "text/csv");
        var headerOnlyResponse = await client.PostAsync("/api/Payments/import/csv", headerOnlyContent);
        Assert.Equal(HttpStatusCode.BadRequest, headerOnlyResponse.StatusCode);
    }

    [Fact]
    public async Task Scenario15_PaginationMultiFilterGet_AndInvalidQueryDoesNotInflatePaymentMetrics()
    {
        using var factory = new ScenarioTestFactory();
        using var client = factory.CreateClient();

        var seeds = new[]
        {
            CreateValidRequest("2222405343241001", "GBP", 100),
            CreateValidRequest("2222405343241002", "GBP", 200),
            CreateValidRequest("2222405343241003", "USD", 300),
            CreateValidRequest("2222405343241004", "EUR", 400),
            CreateValidRequest("2222405343241005", "GBP", 500)
        };

        foreach (var seed in seeds)
        {
            var resp = await client.PostAsJsonAsync("/api/Payments", seed);
            Assert.Equal(HttpStatusCode.Created, resp.StatusCode);
        }

        // Pagination: page 1 and page 2 (pageSize=2 -> 3 total pages)
        var page1 = await client.GetFromJsonAsync<PagedResponse<GetPaymentResponse>>("/api/Payments?page=1&pageSize=2", JsonOptions);
        var page2 = await client.GetFromJsonAsync<PagedResponse<GetPaymentResponse>>("/api/Payments?page=2&pageSize=2", JsonOptions);
        var outOfRange = await client.GetFromJsonAsync<PagedResponse<GetPaymentResponse>>("/api/Payments?page=99&pageSize=2", JsonOptions);

        Assert.NotNull(page1);
        Assert.NotNull(page2);
        Assert.NotNull(outOfRange);
        Assert.Equal(5, page1.TotalCount);
        Assert.Equal(3, page1.TotalPages);
        Assert.Equal(2, page1.Items.Count);
        Assert.Equal(2, page2.Items.Count);
        Assert.Empty(outOfRange.Items);

        // Multi-filter: currency=GBP + status=Authorized + minAmount=200 + maxAmount=600 -> only 500
        var filtered = await client.GetFromJsonAsync<PagedResponse<GetPaymentResponse>>(
            "/api/Payments?currency=GBP&status=Authorized&minAmount=200&maxAmount=600", JsonOptions);

        Assert.NotNull(filtered);
        Assert.Equal(1, filtered.TotalCount);
        Assert.Equal(500, filtered.Items[0].Amount);

        // Invalid range (minAmount > maxAmount) returns 400
        var badRange = await client.GetAsync("/api/Payments?minAmount=500&maxAmount=100");
        Assert.Equal(HttpStatusCode.BadRequest, badRange.StatusCode);

        // Invalid card suffix on GET returns 400 and does NOT increment payments_processed_total{status="rejected"}
        var badCard = await client.GetAsync("/api/Payments/card/12");
        Assert.Equal(HttpStatusCode.BadRequest, badCard.StatusCode);

        var metricsBody = await client.GetStringAsync("/metrics");
        Assert.DoesNotContain("status=\"rejected\"", metricsBody);
    }

    [Fact]
    public async Task Scenario16_RateLimiting_Returns429WithRetryAfterWhenLimitExceeded()
    {
        var overrides = new Dictionary<string, string?>
        {
            ["PaymentGateway:RateLimitingEnabled"] = "true",
            ["PaymentGateway:RateLimitPermitLimit"] = "2",
            ["PaymentGateway:RateLimitWindowSeconds"] = "60"
        };

        using var factory = new ScenarioTestFactory(overrides);
        using var client = factory.CreateClient();

        var first = await client.PostAsJsonAsync("/api/Payments", CreateValidRequest("2222405343243001", "GBP", 100));
        var second = await client.PostAsJsonAsync("/api/Payments", CreateValidRequest("2222405343243003", "GBP", 200));
        var third = await client.PostAsJsonAsync("/api/Payments", CreateValidRequest("2222405343243005", "GBP", 300));
        var error = await third.Content.ReadFromJsonAsync<ApiErrorResponse>(JsonOptions);

        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        Assert.Equal(HttpStatusCode.Created, second.StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, third.StatusCode);
        Assert.True(third.Headers.Contains("Retry-After"));
        Assert.NotNull(error);
        Assert.False(string.IsNullOrWhiteSpace(error.CorrelationId));
    }

    [Fact]
    public async Task Scenario17_ConcurrentIdenticalIdempotencyKey_CallsBankOnceAndReturnsSamePaymentId()
    {
        using var factory = new ScenarioTestFactory();
        using var client = factory.CreateClient();

        const string idempotencyKey = "concurrent-idem-001";
        var request = CreateValidRequest("2222405343244001", "GBP", 999);

        var tasks = Enumerable.Range(0, 5).Select(async _ =>
        {
            using var msg = new HttpRequestMessage(HttpMethod.Post, "/api/Payments")
            {
                Content = JsonContent.Create(request)
            };
            msg.Headers.Add(PaymentsController.IdempotencyKeyHeader, idempotencyKey);

            var response = await client.SendAsync(msg);
            var payment = await response.Content.ReadFromJsonAsync<PostPaymentResponse>(JsonOptions);
            var isReplayed = response.Headers.Contains(PaymentsController.IdempotentReplayedHeader);
            return new
            {
                response.StatusCode,
                Payment = payment!,
                IsReplayed = isReplayed
            };
        });

        var results = await Task.WhenAll(tasks);

        // Bank must have been called exactly once despite 5 concurrent requests
        Assert.Single(factory.BankHandler.PaymentRequests);

        // All 5 responses must return the exact same Payment Id
        Assert.Single(results.Select(r => r.Payment.Id).Distinct());

        // Exactly 1 created (201) and 4 replayed (200 with X-Idempotent-Replayed: true)
        Assert.Equal(1, results.Count(r => r.StatusCode == HttpStatusCode.Created && !r.IsReplayed));
        Assert.Equal(4, results.Count(r => r.StatusCode == HttpStatusCode.OK && r.IsReplayed));
    }

    [Fact]
    public async Task Scenario18_ConcurrentIdenticalUnkeyedRequests_SerializeViaLockAndChargeBankOnce()
    {
        using var factory = new ScenarioTestFactory();
        factory.BankHandler.SimulatedDelay = TimeSpan.FromMilliseconds(50);
        using var client = factory.CreateClient();

        var request = CreateValidRequest("2222405343244111", "GBP", 777);

        var tasks = Enumerable.Range(0, 5)
            .Select(_ => client.PostAsJsonAsync("/api/Payments", request));

        var responses = await Task.WhenAll(tasks);

        // Only 1 request hits the bank; the other 4 are blocked as 409 Conflict
        Assert.Single(factory.BankHandler.PaymentRequests);
        Assert.Equal(1, responses.Count(r => r.StatusCode == HttpStatusCode.Created));
        Assert.Equal(4, responses.Count(r => r.StatusCode == HttpStatusCode.Conflict));
    }

    [Fact]
    public async Task Scenario19_Bank400ContractError_Returns502AndDoesNotTripCircuitBreaker()
    {
        var overrides = new Dictionary<string, string?>
        {
            ["BankSimulator:CircuitBreakerMinimumThroughput"] = "2",
            ["BankSimulator:CircuitBreakerFailureRatio"] = "0.5",
            ["BankSimulator:CircuitBreakerBreakDurationSeconds"] = "30"
        };

        using var factory = new ScenarioTestFactory(overrides);
        using var client = factory.CreateClient();

        factory.BankHandler.ForcedPaymentStatusCode = HttpStatusCode.BadRequest;

        var first400 = await client.PostAsJsonAsync("/api/Payments", CreateValidRequest("2222405343248877", "GBP", 100));
        var second400 = await client.PostAsJsonAsync("/api/Payments", CreateValidRequest("2222405343248879", "GBP", 200));

        Assert.Equal(HttpStatusCode.BadGateway, first400.StatusCode);
        Assert.Equal(HttpStatusCode.BadGateway, second400.StatusCode);

        // Circuit breaker must still be CLOSED — next valid request reaches the bank and succeeds
        factory.BankHandler.ForcedPaymentStatusCode = null;
        var nextValid = await client.PostAsJsonAsync("/api/Payments", CreateValidRequest("2222405343248871", "GBP", 300));

        Assert.Equal(HttpStatusCode.Created, nextValid.StatusCode);
        Assert.Equal(3, factory.BankHandler.PaymentRequests.Count);
    }

    [Fact]
    public async Task Scenario20_BankTimeout_Returns504AndPreventsIdempotentDoubleChargeOnRetry()
    {
        var overrides = new Dictionary<string, string?>
        {
            ["BankSimulator:TimeoutSeconds"] = "1",
            ["BankSimulator:CircuitBreakerEnabled"] = "false"
        };

        using var factory = new ScenarioTestFactory(overrides);
        factory.BankHandler.SimulatedDelay = TimeSpan.FromSeconds(3);
        using var client = factory.CreateClient();

        const string key = "timeout-idem-001";
        var request = CreateValidRequest("2222405343248877", "GBP", 500);

        using var firstMsg = new HttpRequestMessage(HttpMethod.Post, "/api/Payments")
        {
            Content = JsonContent.Create(request)
        };
        firstMsg.Headers.Add(PaymentsController.IdempotencyKeyHeader, key);

        var firstResp = await client.SendAsync(firstMsg);
        Assert.Equal(HttpStatusCode.GatewayTimeout, firstResp.StatusCode);
        Assert.Single(factory.BankHandler.PaymentRequests);

        // Even if the bank is now fast, retrying the timed-out Idempotency-Key returns 504 without double-charging
        factory.BankHandler.SimulatedDelay = TimeSpan.Zero;
        using var retryMsg = new HttpRequestMessage(HttpMethod.Post, "/api/Payments")
        {
            Content = JsonContent.Create(request)
        };
        retryMsg.Headers.Add(PaymentsController.IdempotencyKeyHeader, key);

        var retryResp = await client.SendAsync(retryMsg);
        Assert.Equal(HttpStatusCode.GatewayTimeout, retryResp.StatusCode);
        Assert.Single(factory.BankHandler.PaymentRequests);
    }

    [Fact]
    public async Task Scenario21_BatchImport_EnforcesMaxBatchSizeAndItemWeightedRateLimits()
    {
        var overrides = new Dictionary<string, string?>
        {
            ["PaymentGateway:MaxBatchSize"] = "3",
            ["PaymentGateway:RateLimitingEnabled"] = "true",
            ["PaymentGateway:RateLimitPermitLimit"] = "2",
            ["PaymentGateway:RateLimitWindowSeconds"] = "60"
        };

        using var factory = new ScenarioTestFactory(overrides);
        using var client = factory.CreateClient();

        // 4 items exceeds MaxBatchSize (3) -> 400 Bad Request
        var oversizedBatch = Enumerable.Range(1, 4)
            .Select(i => CreateValidRequest($"222240534324887{i}", "GBP", i * 100))
            .ToList();
        var tooBigResp = await client.PostAsJsonAsync("/api/Payments/import", oversizedBatch);
        Assert.Equal(HttpStatusCode.BadRequest, tooBigResp.StatusCode);

        // 3 items is within MaxBatchSize (3) but exceeds RateLimitPermitLimit (2) -> 429 Too Many Requests
        var rateLimitedBatch = oversizedBatch.Take(3).ToList();
        var rateLimitedResp = await client.PostAsJsonAsync("/api/Payments/import", rateLimitedBatch);
        Assert.Equal(HttpStatusCode.TooManyRequests, rateLimitedResp.StatusCode);
        Assert.True(rateLimitedResp.Headers.Contains("Retry-After"));
        Assert.Empty(factory.BankHandler.PaymentRequests);
    }

    [Fact]
    public async Task Scenario22_MerchantTenantIsolation_ScopesAllReadAndWriteEndpoints()
    {
        using var factory = new ScenarioTestFactory();
        using var client = factory.CreateClient();

        // Merchant A creates a payment
        using var postA = new HttpRequestMessage(HttpMethod.Post, "/api/Payments")
        {
            Content = JsonContent.Create(CreateValidRequest("2222405343245577", "GBP", 1000))
        };
        postA.Headers.Add(PaymentsController.MerchantIdHeader, "merchant-a");
        var respA = await client.SendAsync(postA);
        var paymentA = await respA.Content.ReadFromJsonAsync<PostPaymentResponse>(JsonOptions);
        Assert.Equal(HttpStatusCode.Created, respA.StatusCode);
        Assert.NotNull(paymentA);

        // Merchant B cannot fetch Merchant A's payment by ID, list, or card suffix
        using var getByIdB = new HttpRequestMessage(HttpMethod.Get, $"/api/Payments/{paymentA.Id}");
        getByIdB.Headers.Add(PaymentsController.MerchantIdHeader, "merchant-b");
        Assert.Equal(HttpStatusCode.NotFound, (await client.SendAsync(getByIdB)).StatusCode);

        using var listB = new HttpRequestMessage(HttpMethod.Get, "/api/Payments");
        listB.Headers.Add(PaymentsController.MerchantIdHeader, "merchant-b");
        var pagedB = await (await client.SendAsync(listB)).Content.ReadFromJsonAsync<PagedResponse<GetPaymentResponse>>(JsonOptions);
        Assert.NotNull(pagedB);
        Assert.Equal(0, pagedB.TotalCount);

        using var byCardB = new HttpRequestMessage(HttpMethod.Get, "/api/Payments/card/5577");
        byCardB.Headers.Add(PaymentsController.MerchantIdHeader, "merchant-b");
        var cardPagedB = await (await client.SendAsync(byCardB)).Content.ReadFromJsonAsync<PagedResponse<GetPaymentResponse>>(JsonOptions);
        Assert.NotNull(cardPagedB);
        Assert.Equal(0, cardPagedB.TotalCount);

        // Merchant A can retrieve its own payment
        using var getByIdA = new HttpRequestMessage(HttpMethod.Get, $"/api/Payments/{paymentA.Id}");
        getByIdA.Headers.Add(PaymentsController.MerchantIdHeader, "merchant-a");
        Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(getByIdA)).StatusCode);

        // Invalid X-Merchant-Id returns 400 Bad Request
        using var invalidMerchant = new HttpRequestMessage(HttpMethod.Get, "/api/Payments");
        invalidMerchant.Headers.Add(PaymentsController.MerchantIdHeader, "bad merchant!@#");
        Assert.Equal(HttpStatusCode.BadRequest, (await client.SendAsync(invalidMerchant)).StatusCode);
    }

    [Fact]
    public async Task Scenario23_MissingAmountInJson_ReturnsRequiredValidationError()
    {
        using var factory = new ScenarioTestFactory();
        using var client = factory.CreateClient();

        var futureYear = DateTimeOffset.UtcNow.Year + 1;
        var rawJson = $$"""
            {
              "cardNumber": "2222405343248877",
              "expiryMonth": 12,
              "expiryYear": {{futureYear}},
              "currency": "GBP",
              "cvv": "123"
            }
            """;

        using var content = new StringContent(rawJson, Encoding.UTF8, "application/json");
        var response = await client.PostAsync("/api/Payments", content);
        var rejected = await response.Content.ReadFromJsonAsync<RejectedPaymentResponse>(JsonOptions);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.NotNull(rejected);
        Assert.Equal(PaymentStatus.Rejected, rejected.Status);
        Assert.True(rejected.Errors.TryGetValue("Amount", out var amountErrors));
        Assert.Contains(amountErrors, msg => msg.Contains("required", StringComparison.OrdinalIgnoreCase));
        Assert.Empty(factory.BankHandler.PaymentRequests);
    }

    private static PostPaymentRequest CreateValidRequest(
        string cardNumber,
        string currency,
        int amount,
        string cvv = "123")
    {
        var future = DateTimeOffset.UtcNow.AddYears(1);

        return new PostPaymentRequest
        {
            CardNumber = cardNumber,
            ExpiryMonth = future.Month,
            ExpiryYear = future.Year,
            Currency = currency,
            Amount = amount,
            Cvv = cvv
        };
    }
}
