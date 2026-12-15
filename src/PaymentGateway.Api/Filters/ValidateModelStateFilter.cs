using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;

using PaymentGateway.Api.Models;
using PaymentGateway.Api.Models.Responses;
using PaymentGateway.Api.Observability;

namespace PaymentGateway.Api.Filters;

/// <summary>
/// Marks an action to bypass automatic model-state short-circuiting so the action can perform per-item batch validation.
/// </summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class SkipAutoValidationAttribute : Attribute
{
}

/// <summary>
/// Action filter that returns a consistent <see cref="RejectedPaymentResponse"/> when model validation fails,
/// unless the target action is decorated with <see cref="SkipAutoValidationAttribute"/>.
/// </summary>
public sealed class ValidateModelStateFilter : IActionFilter
{
    /// <inheritdoc />
    public void OnActionExecuting(ActionExecutingContext context)
    {
        if (context.ActionDescriptor.EndpointMetadata.OfType<SkipAutoValidationAttribute>().Any())
        {
            return;
        }

        if (context.ModelState.IsValid)
        {
            return;
        }

        if (HttpMethods.IsPost(context.HttpContext.Request.Method))
        {
            var metrics = context.HttpContext.RequestServices.GetRequiredService<PaymentMetrics>();
            metrics.RecordPaymentOutcome("rejected");
        }

        var errors = context.ModelState
            .Where(entry => entry.Value?.Errors.Count > 0)
            .ToDictionary(
                entry => entry.Key,
                entry => entry.Value!.Errors
                    .Select(error => string.IsNullOrWhiteSpace(error.ErrorMessage)
                        ? "The supplied value is invalid."
                        : error.ErrorMessage)
                    .ToArray());

        var response = new RejectedPaymentResponse
        {
            Status = PaymentStatus.Rejected,
            Message = "The payment request was rejected due to invalid data.",
            CorrelationId = context.HttpContext.TraceIdentifier,
            Errors = errors
        };

        context.Result = new BadRequestObjectResult(response);
    }

    /// <inheritdoc />
    public void OnActionExecuted(ActionExecutedContext context)
    {
    }
}
