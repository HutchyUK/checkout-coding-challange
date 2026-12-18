using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

using Microsoft.Extensions.Options;

using PaymentGateway.Api.Configuration;
using PaymentGateway.Api.Models.BankSimulator;
using PaymentGateway.Api.Observability;

using Polly.CircuitBreaker;
using Polly.Timeout;

namespace PaymentGateway.Api.Clients;

/// <summary>
/// Typed HTTP client for submitting payment requests to the acquiring bank simulator.
/// </summary>
public class BankSimulatorClient : IBankSimulatorClient
{
    private const string PaymentsEndpoint = "payments";

    private readonly HttpClient _httpClient;
    private readonly PaymentMetrics _metrics;
    private readonly ILogger<BankSimulatorClient> _logger;
    private readonly BankSimulatorOptions _options;

    /// <summary>
    /// Initializes a new instance of the <see cref="BankSimulatorClient"/> class.
    /// </summary>
    /// <param name="httpClient">The configured HTTP client targeting the bank simulator.</param>
    /// <param name="metrics">The payment metrics recorder.</param>
    /// <param name="logger">The logger instance.</param>
    /// <param name="options">Optional bank simulator configuration options.</param>
    public BankSimulatorClient(
        HttpClient httpClient,
        PaymentMetrics metrics,
        ILogger<BankSimulatorClient> logger,
        IOptions<BankSimulatorOptions>? options = null)
    {
        _httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
        _metrics = metrics ?? throw new ArgumentNullException(nameof(metrics));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _options = options?.Value ?? new BankSimulatorOptions();
    }

    /// <inheritdoc />
    public async Task<BankSimulatorResponse> ProcessPaymentAsync(
        BankSimulatorRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var startTimestamp = Stopwatch.GetTimestamp();

        try
        {
            using var response = await _httpClient
                .PostAsJsonAsync(PaymentsEndpoint, request, cancellationToken)
                .ConfigureAwait(false);

            var elapsedMs = Stopwatch.GetElapsedTime(startTimestamp).TotalMilliseconds;

            if (!response.IsSuccessStatusCode)
            {
                if (response.StatusCode == HttpStatusCode.RequestTimeout)
                {
                    _metrics.RecordBankSimulatorDuration(elapsedMs, "timeout");
                    _logger.LogWarning(
                        "Acquiring bank simulator returned HTTP 408 Request Timeout after {ElapsedMs:F1}ms; payment outcome is unknown.",
                        elapsedMs);

                    throw new BankSimulatorTimeoutException(
                        "Acquiring bank simulator timed out; payment outcome is unknown.",
                        response.StatusCode);
                }

                if ((int)response.StatusCode is >= 400 and < 500)
                {
                    _metrics.RecordBankSimulatorDuration(elapsedMs, "bad_gateway");
                    _logger.LogError(
                        "Acquiring bank simulator rejected gateway request with HTTP {StatusCode} after {ElapsedMs:F1}ms.",
                        (int)response.StatusCode,
                        elapsedMs);

                    throw new BankSimulatorBadGatewayException(
                        $"Acquiring bank simulator rejected the gateway request with HTTP {(int)response.StatusCode}.",
                        response.StatusCode);
                }

                _metrics.RecordBankSimulatorDuration(elapsedMs, "error");
                _logger.LogWarning(
                    "Acquiring bank simulator returned transient error status code {StatusCode} after {ElapsedMs:F1}ms.",
                    (int)response.StatusCode,
                    elapsedMs);

                throw new BankSimulatorUnavailableException(
                    $"Acquiring bank simulator returned HTTP {(int)response.StatusCode}.",
                    response.StatusCode);
            }

            BankSimulatorResponse? result;
            try
            {
                result = await response.Content
                    .ReadFromJsonAsync<BankSimulatorResponse>(cancellationToken: cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (JsonException ex)
            {
                _metrics.RecordBankSimulatorDuration(elapsedMs, "bad_gateway");
                _logger.LogError(ex, "Acquiring bank simulator returned malformed JSON after {ElapsedMs:F1}ms.", elapsedMs);
                throw new BankSimulatorBadGatewayException(
                    "Acquiring bank simulator returned a malformed JSON response.",
                    response.StatusCode,
                    ex);
            }

            if (result is null)
            {
                _metrics.RecordBankSimulatorDuration(elapsedMs, "bad_gateway");
                _logger.LogError("Acquiring bank simulator returned an empty response body.");
                throw new BankSimulatorBadGatewayException(
                    "Acquiring bank simulator returned an empty response.",
                    response.StatusCode);
            }

            _metrics.RecordBankSimulatorDuration(elapsedMs, "success");
            return result;
        }
        catch (BankSimulatorUnavailableException)
        {
            throw;
        }
        catch (BankSimulatorBadGatewayException)
        {
            throw;
        }
        catch (BankSimulatorTimeoutException)
        {
            throw;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Caller disconnected or cancelled the request — do not misreport as an acquiring bank outage.
            throw;
        }
        catch (BrokenCircuitException ex)
        {
            var elapsedMs = Stopwatch.GetElapsedTime(startTimestamp).TotalMilliseconds;
            var retryAfterSeconds = Math.Max(1, _options.CircuitBreakerBreakDurationSeconds);

            _metrics.RecordBankSimulatorDuration(elapsedMs, "circuit_open");
            _logger.LogWarning(ex, "Acquiring bank circuit breaker is open; failing fast.");

            throw new BankSimulatorUnavailableException(
                "Acquiring bank circuit breaker is open.",
                retryAfterSeconds: retryAfterSeconds,
                innerException: ex);
        }
        catch (Exception ex) when (ex is TimeoutRejectedException or TaskCanceledException)
        {
            var elapsedMs = Stopwatch.GetElapsedTime(startTimestamp).TotalMilliseconds;
            _metrics.RecordBankSimulatorDuration(elapsedMs, "timeout");
            _logger.LogError(
                ex,
                "Request to the acquiring bank simulator timed out after {ElapsedMs:F1}ms; payment outcome is unknown.",
                elapsedMs);

            throw new BankSimulatorTimeoutException(
                "The acquiring bank request timed out; payment outcome is unknown.",
                innerException: ex);
        }
        catch (HttpRequestException ex)
        {
            var elapsedMs = Stopwatch.GetElapsedTime(startTimestamp).TotalMilliseconds;
            _metrics.RecordBankSimulatorDuration(elapsedMs, "error");
            _logger.LogError(ex, "Failed to communicate with the acquiring bank simulator after {ElapsedMs:F1}ms.", elapsedMs);
            throw new BankSimulatorUnavailableException(
                "Unable to reach the acquiring bank simulator.",
                innerException: ex);
        }
    }
}
