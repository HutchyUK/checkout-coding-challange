using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

using PaymentGateway.Api.Filters;
using PaymentGateway.Api.Models.Requests;
using PaymentGateway.Api.Models.Responses;
using PaymentGateway.Api.Services;
using PaymentGateway.Common.Models;
using PaymentGateway.Common.Validation;

namespace PaymentGateway.Api.Controllers;

/// <summary>
/// Provides endpoints for processing, importing, querying, and retrieving card payments.
/// </summary>
[Route("api/[controller]")]
[ApiController]
[Produces("application/json")]
public class PaymentsController : ControllerBase
{
    /// <summary>
    /// Request header name for merchant-supplied idempotency keys.
    /// </summary>
    public const string IdempotencyKeyHeader = "Idempotency-Key";

    /// <summary>
    /// Response header indicating a cached response was replayed for an idempotent request.
    /// </summary>
    public const string IdempotentReplayedHeader = "X-Idempotent-Replayed";

    private readonly IPaymentsService _paymentsService;

    /// <summary>
    /// Initializes a new instance of the <see cref="PaymentsController"/> class.
    /// </summary>
    /// <param name="paymentsService">The payment processing service.</param>
    public PaymentsController(IPaymentsService paymentsService)
    {
        _paymentsService = paymentsService ?? throw new ArgumentNullException(nameof(paymentsService));
    }

    /// <summary>
    /// Processes a card payment through the acquiring bank with optional idempotency and duplicate protection.
    /// </summary>
    /// <param name="request">The card payment request details.</param>
    /// <param name="idempotencyKey">Optional unique key to safely replay identical requests without double-charging.</param>
    /// <param name="cancellationToken">A token to cancel the request.</param>
    /// <returns>The payment summary including its authorization status and masked card digits.</returns>
    /// <response code="201">The payment was processed by the acquiring bank (Authorized or Declined). Includes a Location header.</response>
    /// <response code="200">Returned when replaying an idempotent request (with X-Idempotent-Replayed: true) or when declining a duplicate payment.</response>
    /// <response code="400">The payment request was rejected due to invalid input data.</response>
    /// <response code="409">The supplied Idempotency-Key was previously used with a different payment payload.</response>
    /// <response code="429">Rate limit exceeded.</response>
    /// <response code="500">An unexpected server error occurred.</response>
    /// <response code="503">The acquiring bank is temporarily unavailable and the payment could not be processed.</response>
    [HttpPost]
    [EnableRateLimiting("payments-write")]
    [Consumes("application/json")]
    [ProducesResponseType(typeof(PostPaymentResponse), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(PostPaymentResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(RejectedPaymentResponse), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status429TooManyRequests)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status500InternalServerError)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status503ServiceUnavailable)]
    public async Task<ActionResult<PostPaymentResponse>> ProcessPaymentAsync(
        [FromBody] PostPaymentRequest request,
        [FromHeader(Name = IdempotencyKeyHeader)] string? idempotencyKey,
        CancellationToken cancellationToken)
    {
        var result = await _paymentsService.ProcessPaymentAsync(request, idempotencyKey, cancellationToken);

        if (result.IsReplayed)
        {
            Response.Headers[IdempotentReplayedHeader] = "true";
            return Ok(result.Response);
        }

        if (result.IsDuplicateDeclined)
        {
            return Ok(result.Response);
        }

        return CreatedAtRoute("GetPayment", new { id = result.Response.Id }, result.Response);
    }

    /// <summary>
    /// Retrieves the details of a previously processed payment by its unique identifier.
    /// </summary>
    /// <param name="id">The unique identifier of the payment.</param>
    /// <returns>The masked payment details and status.</returns>
    /// <response code="200">The payment was found and returned.</response>
    /// <response code="404">No payment was found for the supplied identifier.</response>
    /// <response code="500">An unexpected server error occurred.</response>
    [HttpGet("{id:guid}", Name = "GetPayment")]
    [ProducesResponseType(typeof(GetPaymentResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status500InternalServerError)]
    public ActionResult<GetPaymentResponse> GetPayment(Guid id)
    {
        var payment = _paymentsService.GetPayment(id);

        if (payment is null)
        {
            return NotFound(new ApiErrorResponse
            {
                Message = "Payment not found.",
                CorrelationId = HttpContext.TraceIdentifier
            });
        }

        return Ok(payment);
    }

    /// <summary>
    /// Retrieves all previously processed payments with optional filtering and pagination.
    /// </summary>
    /// <param name="query">Optional filters (status, currency, minAmount, maxAmount, cardNumberLastFour) and pagination.</param>
    /// <returns>A paginated list of masked payment details ordered newest first.</returns>
    /// <response code="200">Matching payments returned successfully.</response>
    /// <response code="400">One or more query parameters are invalid.</response>
    [HttpGet]
    [ProducesResponseType(typeof(PagedResponse<GetPaymentResponse>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(RejectedPaymentResponse), StatusCodes.Status400BadRequest)]
    public ActionResult<PagedResponse<GetPaymentResponse>> GetPayments([FromQuery] PaymentQueryParameters query)
    {
        var result = _paymentsService.GetPayments(query);
        return Ok(result);
    }

    /// <summary>
    /// Retrieves previously processed payments matching the last four card digits (PCI-DSS safe),
    /// with optional filtering by status, currency, and amount range.
    /// </summary>
    /// <param name="lastFour">The last four numeric digits of the card number.</param>
    /// <param name="query">Optional filters (status, currency, minAmount, maxAmount) and pagination.</param>
    /// <returns>A paginated list of matching masked payment details ordered newest first.</returns>
    /// <response code="200">Matching payments returned successfully.</response>
    /// <response code="400">The card suffix or query parameters are invalid.</response>
    [HttpGet("card/{lastFour}")]
    [ProducesResponseType(typeof(PagedResponse<GetPaymentResponse>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(RejectedPaymentResponse), StatusCodes.Status400BadRequest)]
    public ActionResult<PagedResponse<GetPaymentResponse>> GetPaymentsByCard(
        [FromRoute][NumericString(4, 4)] string lastFour,
        [FromQuery] PaymentQueryParameters query)
    {
        query.CardNumberLastFour = lastFour;
        var result = _paymentsService.GetPayments(query);
        return Ok(result);
    }

    /// <summary>
    /// Imports a batch of card payments supplied as a JSON array.
    /// </summary>
    /// <param name="requests">The list of payment requests to import.</param>
    /// <param name="failOnError">When <c>true</c>, any validation or processing failure aborts/rolls back the entire batch.</param>
    /// <param name="cancellationToken">A token to cancel the request.</param>
    /// <returns>Batch import summary and per-item results.</returns>
    /// <response code="200">The batch was processed (all succeeded, or partial success when failOnError=false).</response>
    /// <response code="400">The batch was empty, or failed and was rolled back because failOnError=true.</response>
    /// <response code="429">Rate limit exceeded.</response>
    [HttpPost("import")]
    [SkipAutoValidation]
    [EnableRateLimiting("payments-write")]
    [Consumes("application/json")]
    [ProducesResponseType(typeof(ImportPaymentsResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ImportPaymentsResponse), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status429TooManyRequests)]
    public async Task<ActionResult<ImportPaymentsResponse>> ImportPaymentsJsonAsync(
        [FromBody] List<PostPaymentRequest>? requests,
        [FromQuery] bool failOnError = false,
        CancellationToken cancellationToken = default)
    {
        if (requests is null || requests.Count == 0)
        {
            return BadRequest(new ApiErrorResponse
            {
                Message = "At least one payment request must be supplied.",
                CorrelationId = HttpContext.TraceIdentifier
            });
        }

        var response = await _paymentsService.ImportPaymentsAsync(requests, failOnError, cancellationToken);
        return response.RolledBack ? BadRequest(response) : Ok(response);
    }

    /// <summary>
    /// Imports a batch of card payments from a CSV file upload (<c>multipart/form-data</c>) or raw <c>text/csv</c> body.
    /// Expected header/columns: <c>CardNumber,ExpiryMonth,ExpiryYear,Currency,Amount,Cvv</c>.
    /// </summary>
    /// <param name="file">Optional CSV file uploaded via multipart/form-data.</param>
    /// <param name="failOnError">When <c>true</c>, any parse, validation, or processing failure aborts/rolls back the entire batch.</param>
    /// <param name="cancellationToken">A token to cancel the request.</param>
    /// <returns>Batch import summary and per-item results.</returns>
    /// <response code="200">The CSV batch was processed (all succeeded, or partial success when failOnError=false).</response>
    /// <response code="400">No CSV content was supplied, or the batch failed and was rolled back because failOnError=true.</response>
    /// <response code="429">Rate limit exceeded.</response>
    [HttpPost("import/csv")]
    [EnableRateLimiting("payments-write")]
    [Consumes("multipart/form-data", "text/csv")]
    [ProducesResponseType(typeof(ImportPaymentsResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ImportPaymentsResponse), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status429TooManyRequests)]
    public async Task<ActionResult<ImportPaymentsResponse>> ImportPaymentsCsvAsync(
        IFormFile? file,
        [FromQuery] bool failOnError = false,
        CancellationToken cancellationToken = default)
    {
        string csvContent;

        if (file is not null)
        {
            using var reader = new StreamReader(file.OpenReadStream());
            csvContent = await reader.ReadToEndAsync(cancellationToken);
        }
        else
        {
            using var reader = new StreamReader(Request.Body);
            csvContent = await reader.ReadToEndAsync(cancellationToken);
        }

        if (string.IsNullOrWhiteSpace(csvContent))
        {
            return BadRequest(new ApiErrorResponse
            {
                Message = "CSV content must not be empty.",
                CorrelationId = HttpContext.TraceIdentifier
            });
        }

        var response = await _paymentsService.ImportPaymentsFromCsvAsync(csvContent, failOnError, cancellationToken);
        if (response.TotalCount == 0)
        {
            return BadRequest(new ApiErrorResponse
            {
                Message = "At least one payment row must be supplied in the CSV.",
                CorrelationId = HttpContext.TraceIdentifier
            });
        }

        return response.RolledBack ? BadRequest(response) : Ok(response);
    }
}
