using System.Globalization;

using Microsoft.AspNetCore.Diagnostics;

using PaymentGateway.Api.Clients;
using PaymentGateway.Api.Models.Responses;
using PaymentGateway.Api.Services;

namespace PaymentGateway.Api.Observability;

/// <summary>
/// Global exception handler that converts known and unexpected exceptions into consistent <see cref="ApiErrorResponse"/> payloads.
/// </summary>
public sealed class GlobalExceptionHandler : IExceptionHandler
{
    private readonly ILogger<GlobalExceptionHandler> _logger;
    private readonly PaymentMetrics _metrics;

    /// <summary>
    /// Initializes a new instance of the <see cref="GlobalExceptionHandler"/> class.
    /// </summary>
    /// <param name="logger">The logger instance.</param>
    /// <param name="metrics">The payment metrics recorder.</param>
    public GlobalExceptionHandler(ILogger<GlobalExceptionHandler> logger, PaymentMetrics metrics)
    {
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _metrics = metrics ?? throw new ArgumentNullException(nameof(metrics));
    }

    /// <inheritdoc />
    public async ValueTask<bool> TryHandleAsync(
        HttpContext httpContext,
        Exception exception,
        CancellationToken cancellationToken)
    {
        if (exception is IdempotencyConflictException conflictException)
        {
            _logger.LogWarning(conflictException, "Idempotency key conflict detected.");
            _metrics.RecordPaymentOutcome("idempotency_conflict");

            httpContext.Response.StatusCode = StatusCodes.Status409Conflict;
            await httpContext.Response.WriteAsJsonAsync(
                new ApiErrorResponse
                {
                    Message = "This Idempotency-Key has already been used with a different payment request.",
                    CorrelationId = httpContext.TraceIdentifier
                },
                cancellationToken);

            return true;
        }

        if (exception is BankSimulatorUnavailableException unavailableException)
        {
            _logger.LogError(unavailableException, "Payment processing failed because the acquiring bank simulator is unavailable.");
            _metrics.RecordPaymentOutcome("unavailable");

            if (unavailableException.RetryAfterSeconds is { } retryAfterSeconds)
            {
                httpContext.Response.Headers.RetryAfter = retryAfterSeconds.ToString(CultureInfo.InvariantCulture);
            }

            httpContext.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
            await httpContext.Response.WriteAsJsonAsync(
                new ApiErrorResponse
                {
                    Message = "We are currently unable to process your payment. Please try again later.",
                    CorrelationId = httpContext.TraceIdentifier
                },
                cancellationToken);

            return true;
        }

        _logger.LogError(exception, "An unhandled exception occurred while processing the request.");

        httpContext.Response.StatusCode = StatusCodes.Status500InternalServerError;
        await httpContext.Response.WriteAsJsonAsync(
            new ApiErrorResponse
            {
                Message = "An unexpected error occurred while processing your request.",
                CorrelationId = httpContext.TraceIdentifier
            },
            cancellationToken);

        return true;
    }
}
