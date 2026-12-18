using System.Net;
using System.Reflection;
using System.Text.Json.Serialization;

using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Http.Resilience;
using Microsoft.Extensions.Options;
using Microsoft.OpenApi.Models;

using OpenTelemetry.Metrics;

using PaymentGateway.Api.Clients;
using PaymentGateway.Api.Configuration;
using PaymentGateway.Api.Filters;
using PaymentGateway.Api.Mappers;
using PaymentGateway.Api.Observability;
using PaymentGateway.Api.Services;
using PaymentGateway.Common.Utilities;

using Polly;
using Polly.Timeout;

var builder = WebApplication.CreateBuilder(args);

builder.Services
    .AddControllers(options =>
    {
        options.Filters.Add<ValidateModelStateFilter>();
    })
    .AddJsonOptions(options =>
    {
        options.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter());
    });

builder.Services.Configure<ApiBehaviorOptions>(options =>
{
    options.SuppressModelStateInvalidFilter = true;
});

builder.Services.AddExceptionHandler<GlobalExceptionHandler>();
builder.Services.AddProblemDetails();

builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(options =>
{
    options.SwaggerDoc("v1", new OpenApiInfo
    {
        Title = "Payment Gateway API",
        Version = "v1",
        Description = "API for processing, importing, querying, and retrieving merchant-scoped card payments with idempotency, concurrency-safe duplicate protection, and circuit breaker resilience."
    });

    var assemblies = new[] { Assembly.GetExecutingAssembly(), typeof(StringMasking).Assembly };
    foreach (var assembly in assemblies)
    {
        var xmlFilePath = Path.Combine(AppContext.BaseDirectory, $"{assembly.GetName().Name}.xml");
        if (File.Exists(xmlFilePath))
        {
            options.IncludeXmlComments(xmlFilePath);
        }
    }
});

builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<PaymentMapper>();
builder.Services.AddSingleton<PaymentMetrics>();
builder.Services.AddSingleton<IDuplicatePaymentGuard, DuplicatePaymentGuard>();
builder.Services.AddSingleton<IPaymentFingerprintService, HmacPaymentFingerprintService>();
builder.Services.AddSingleton<IPaymentsRepository, PaymentsRepository>();
builder.Services.AddSingleton<IIdempotencyStore, InMemoryIdempotencyStore>();
builder.Services.AddSingleton<IPaymentWriteRateLimiter, PaymentWriteRateLimiter>();
builder.Services.AddScoped<IPaymentsService, PaymentsService>();
builder.Services.AddScoped<IPaymentBatchService, PaymentBatchService>();

builder.Services
    .AddOptions<BankSimulatorOptions>()
    .Bind(builder.Configuration.GetSection(BankSimulatorOptions.SectionName))
    .ValidateDataAnnotations()
    .ValidateOnStart();

builder.Services
    .AddOptions<PaymentGatewayOptions>()
    .Bind(builder.Configuration.GetSection(PaymentGatewayOptions.SectionName))
    .ValidateDataAnnotations()
    .ValidateOnStart();

builder.Services
    .AddHttpClient<IBankSimulatorClient, BankSimulatorClient>((serviceProvider, client) =>
    {
        var options = serviceProvider.GetRequiredService<IOptions<BankSimulatorOptions>>().Value;
        client.BaseAddress = new Uri(options.BaseUrl);
    })
    .AddResilienceHandler("bank-simulator", (pipelineBuilder, context) =>
    {
        var options = context.ServiceProvider.GetRequiredService<IOptions<BankSimulatorOptions>>().Value;

        // Intentionally no automatic retry on POST /payments to prevent double-charging.
        if (options.CircuitBreakerEnabled)
        {
            pipelineBuilder.AddCircuitBreaker(new HttpCircuitBreakerStrategyOptions
            {
                FailureRatio = options.CircuitBreakerFailureRatio,
                MinimumThroughput = options.CircuitBreakerMinimumThroughput,
                SamplingDuration = TimeSpan.FromSeconds(options.CircuitBreakerSamplingDurationSeconds),
                BreakDuration = TimeSpan.FromSeconds(options.CircuitBreakerBreakDurationSeconds),
                // Only treat genuine upstream outages/timeouts (5xx, 408, network errors, timeouts) as breaker failures;
                // never trip the circuit breaker on gateway-side 4xx contract errors (e.g., 400 Bad Request) or caller cancellations.
                ShouldHandle = args => ValueTask.FromResult(args.Outcome switch
                {
                    { Exception: HttpRequestException or TimeoutRejectedException } => true,
                    { Result.StatusCode: HttpStatusCode.RequestTimeout or >= HttpStatusCode.InternalServerError } => true,
                    _ => false
                })
            });
        }

        pipelineBuilder.AddTimeout(TimeSpan.FromSeconds(options.TimeoutSeconds));
    });

builder.Services.AddHttpClient(BankSimulatorHealthCheck.HttpClientName, client =>
{
    client.Timeout = TimeSpan.FromSeconds(3);
});

builder.Services
    .AddHealthChecks()
    .AddCheck<BankSimulatorHealthCheck>("bank_simulator", tags: ["ready"]);

builder.Services
    .AddOpenTelemetry()
    .WithMetrics(metrics => metrics
        .AddMeter(PaymentMetrics.MeterName)
        .AddPrometheusExporter());

var app = builder.Build();

app.UseMiddleware<CorrelationIdMiddleware>();
app.UseExceptionHandler();

app.Use(async (context, next) =>
{
    if (context.Request.Path.StartsWithSegments("/api/Payments", StringComparison.OrdinalIgnoreCase))
    {
        context.Response.OnStarting(() =>
        {
            context.Response.Headers.CacheControl = "no-store";
            return Task.CompletedTask;
        });
    }

    await next();
});

if (app.Environment.IsDevelopment() || app.Configuration.GetValue<bool>("Swagger:Enabled"))
{
    app.UseSwagger();
    app.UseSwaggerUI(options =>
    {
        options.SwaggerEndpoint("/swagger/v1/swagger.json", "Payment Gateway API v1");
    });
}

// In Production container deployments (see docker-compose.yml), TLS is terminated at the reverse proxy/ingress
// and internal container traffic uses HTTP on port 8080; enable HTTPS redirection only for non-container/local environments.
if (!app.Environment.IsProduction())
{
    app.UseHttpsRedirection();
}

app.UseAuthorization();

app.MapPrometheusScrapingEndpoint();

app.MapHealthChecks("/health/live", new HealthCheckOptions
{
    Predicate = _ => false
});

app.MapHealthChecks("/health/ready", new HealthCheckOptions
{
    Predicate = check => check.Tags.Contains("ready")
});

app.MapControllers();

app.Run();
