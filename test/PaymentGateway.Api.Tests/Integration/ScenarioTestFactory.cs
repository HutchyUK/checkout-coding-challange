using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

using PaymentGateway.Api.Clients;
using PaymentGateway.Api.Controllers;
using PaymentGateway.Api.Observability;
using PaymentGateway.Api.Services;

namespace PaymentGateway.Api.Tests.Integration;

/// <summary>
/// Test host factory that wires <see cref="SimulatedBankHttpMessageHandler"/> at the HTTP transport boundary
/// so the full Payment Gateway stack runs end-to-end without external network calls.
/// </summary>
public sealed class ScenarioTestFactory : WebApplicationFactory<PaymentsController>
{
    private readonly IDictionary<string, string?>? _configOverrides;

    /// <summary>
    /// Initializes a new instance of the <see cref="ScenarioTestFactory"/> class.
    /// </summary>
    /// <param name="configOverrides">Optional in-memory configuration overrides for testing resilience/rate-limit thresholds.</param>
    public ScenarioTestFactory(IDictionary<string, string?>? configOverrides = null)
    {
        _configOverrides = configOverrides;
    }

    /// <summary>
    /// Gets the simulated bank HTTP handler used by both <see cref="BankSimulatorClient"/> and readiness health checks.
    /// </summary>
    public SimulatedBankHttpMessageHandler BankHandler { get; } = new();

    /// <summary>
    /// Gets the isolated in-memory repository for this test instance.
    /// </summary>
    public PaymentsRepository Repository { get; } = new();

    /// <inheritdoc />
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        if (_configOverrides is not null)
        {
            builder.ConfigureAppConfiguration((_, config) =>
            {
                config.AddInMemoryCollection(_configOverrides);
            });
        }

        builder.ConfigureServices(services =>
        {
            services.RemoveAll<IPaymentsRepository>();
            services.AddSingleton<IPaymentsRepository>(Repository);

            services.RemoveAll<IIdempotencyStore>();
            services.AddSingleton<IIdempotencyStore, InMemoryIdempotencyStore>();

            services.RemoveAll<IDuplicatePaymentGuard>();
            services.AddSingleton<IDuplicatePaymentGuard, DuplicatePaymentGuard>();

            services.RemoveAll<IPaymentWriteRateLimiter>();
            services.AddSingleton<IPaymentWriteRateLimiter, PaymentWriteRateLimiter>();

            services.AddHttpClient<IBankSimulatorClient, BankSimulatorClient>()
                .ConfigurePrimaryHttpMessageHandler(() => BankHandler);

            services.AddHttpClient(BankSimulatorHealthCheck.HttpClientName)
                .ConfigurePrimaryHttpMessageHandler(() => BankHandler);
        });
    }
}
