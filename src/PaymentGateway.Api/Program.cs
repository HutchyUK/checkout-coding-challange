using System.Globalization;
using System.Reflection;
using System.Text.Json.Serialization;
using System.Threading.RateLimiting;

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
using PaymentGateway.Api.Models;
using PaymentGateway.Api.Models.Responses;
using PaymentGateway.Api.Observability;
using PaymentGateway.Api.Services;
using PaymentGateway.Common.Utilities;

using Polly;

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
        Description = "API for processing, importing, querying, and retrieving card payments with idempotency, duplicate protection, and circuit breaker resilience."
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
builder.Services.AddSingleton<IPaymentsRepository, PaymentsRepository>();
builder.Services.AddSingleton<IIdempotencyStore, InMemoryIdempotencyStore>();
builder.Services.AddScoped<IPaymentsService, PaymentsService>();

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
        pipelineBuilder
            .AddCircuitBreaker(new HttpCircuitBreakerStrategyOptions
            {
                FailureRatio = options.CircuitBreakerFailureRatio,
                MinimumThroughput = options.CircuitBreakerMinimumThroughput,
                SamplingDuration = TimeSpan.FromSeconds(options.CircuitBreakerSamplingDurationSeconds),
                BreakDuration = TimeSpan.FromSeconds(options.CircuitBreakerBreakDurationSeconds)
            })
            .AddTimeout(TimeSpan.FromSeconds(options.TimeoutSeconds));
    });

builder.Services.AddHttpClient(BankSimulatorHealthCheck.HttpClientName, client =>
{
    client.Timeout = TimeSpan.FromSeconds(3);
});

builder.Services.AddRateLimiter(rateLimiterOptions =>
{
    rateLimiterOptions.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    rateLimiterOptions.OnRejected = async (context, cancellationToken) =>
    {
        if (context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter))
        {
            context.HttpContext.Response.Headers.RetryAfter =
                Math.Max(1, (int)Math.Ceiling(retryAfter.TotalSeconds)).ToString(CultureInfo.InvariantCulture);
        }

        await context.HttpContext.Response.WriteAsJsonAsync(
            new ApiErrorResponse
            {
                Message = "Too many payment requests. Please wait a moment and try again.",
                CorrelationId = context.HttpContext.TraceIdentifier
            },
            cancellationToken);
    };

    rateLimiterOptions.AddPolicy("payments-write", httpContext =>
    {
        var options = httpContext.RequestServices.GetRequiredService<IOptions<PaymentGatewayOptions>>().Value;
        if (!options.RateLimitingEnabled)
        {
            return RateLimitPartition.GetNoLimiter("disabled");
        }

        var partitionKey = httpContext.Connection.RemoteIpAddress?.ToString() ?? "local";
        return RateLimitPartition.GetFixedWindowLimiter(partitionKey, _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = options.RateLimitPermitLimit,
            Window = TimeSpan.FromSeconds(options.RateLimitWindowSeconds),
            QueueLimit = 0,
            AutoReplenishment = true
        });
    });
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

if (!app.Environment.IsProduction())
{
    app.UseHttpsRedirection();
}

app.UseRateLimiter();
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
