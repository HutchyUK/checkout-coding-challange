using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;

using PaymentGateway.Api.Configuration;

namespace PaymentGateway.Api.Observability;

/// <summary>
/// Readiness health check verifying network reachability of the acquiring bank simulator.
/// </summary>
public sealed class BankSimulatorHealthCheck : IHealthCheck
{
    /// <summary>
    /// Named <see cref="HttpClient"/> used for readiness probes.
    /// </summary>
    public const string HttpClientName = "BankSimulatorHealth";

    private readonly IHttpClientFactory _httpClientFactory;
    private readonly BankSimulatorOptions _options;

    /// <summary>
    /// Initializes a new instance of the <see cref="BankSimulatorHealthCheck"/> class.
    /// </summary>
    /// <param name="httpClientFactory">The HTTP client factory.</param>
    /// <param name="options">The bank simulator configuration options.</param>
    public BankSimulatorHealthCheck(
        IHttpClientFactory httpClientFactory,
        IOptions<BankSimulatorOptions> options)
    {
        _httpClientFactory = httpClientFactory ?? throw new ArgumentNullException(nameof(httpClientFactory));
        _options = options?.Value ?? throw new ArgumentNullException(nameof(options));
    }

    /// <inheritdoc />
    public async Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var client = _httpClientFactory.CreateClient(HttpClientName);
            using var request = new HttpRequestMessage(HttpMethod.Get, _options.BaseUrl);
            using var response = await client.SendAsync(request, cancellationToken).ConfigureAwait(false);

            // Any HTTP response from Mountebank confirms the simulator process is reachable.
            return HealthCheckResult.Healthy($"Acquiring bank simulator responded with HTTP {(int)response.StatusCode}.");
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            return HealthCheckResult.Unhealthy("Acquiring bank simulator is unreachable.", ex);
        }
    }
}
