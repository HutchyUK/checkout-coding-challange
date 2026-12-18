using System.Globalization;

using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

using PaymentGateway.Api.Configuration;
using PaymentGateway.Api.Filters;
using PaymentGateway.Api.Models.Domain;
using PaymentGateway.Api.Models.Requests;
using PaymentGateway.Api.Models.Responses;
using PaymentGateway.Api.Observability;
using PaymentGateway.Api.Services;
using PaymentGateway.Common.Models;
using PaymentGateway.Common.Validation;

namespace PaymentGateway.Api.Controllers;

/// <summary>
/// Provides endpoints for processing, importing, querying, and retrieving merchant-scoped card payments.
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
    /// Request header name for scoping operations to a specific merchant tenant.
    /// In production, this identity is derived from an authenticated JWT or API-key claim rather than a raw client header.
    /// </summary>
    public const string MerchantIdHeader = "X-Merchant-Id";

    /// <summary>
    /// Response header indicating a cached response was replayed for an idempotent request.
    /// </summary>
    public const string IdempotentReplayedHeader = "X-Idempotent-Replayed";

    private const long MaxBatchPayloadBytes = 1_048_576; // 1 MB

    private readonly IPaymentsService _paymentsService;
    private readonly IPaymentBatchService _batchService;
    private readonly IPaymentWriteRateLimiter _rateLimiter;
    private readonly PaymentGatewayOptions _options;

    /// <summary>
    /// Initializes a new instance of the <see cref="PaymentsController"/> class.
    /// </summary>
    /// <param name="paymentsService">The single-payment processing and retrieval service.</param>
    /// <param name="batchService">The batch JSON/CSV import service.</param>
    /// <param name="rateLimiter">The item-weighted per-IP write rate limiter.</param>
    /// <param name="options">Payment gateway configuration options.</param>
    public PaymentsController(
        IPaymentsService paymentsService,
        IPaymentBatchService batchService,
        IPaymentWriteRateLimiter rateLimiter,
        IOptions<PaymentGatewayOptions> options)
    {
        _paymentsService = paymentsService ?? throw new ArgumentNullException(nameof(paymentsService));
        _batchService = batchService ?? throw new ArgumentNullException(nameof(batchService));
        _rateLimiter = rateLimiter ?? throw new ArgumentNullException(nameof(rateLimiter));
        _options = options?.Value ?? throw new ArgumentNullException(nameof(options));
    }

    /// <summary>
    /// Processes a card payment through the acquiring bank with optional idempotency and duplicate protection.
    /// </summary>
    /// <param name="request">The card payment request details.</param>
    /// <param name="idempotencyKey">Optional unique key (1-128 safe chars) to safely replay identical requests without double-charging, or to submit intentional repeat purchases.</param>
    /// <param name="merchantId">Optional merchant identifier for tenant isolation (defaults to <c>default</c> when omitted).</param>
    /// <param name="cancellationToken">A token to cancel the request.</param>
    /// <returns>The payment summary including its authorization status and masked card digits.</returns>
    /// <response code="201">The payment was processed by the acquiring bank (Authorized or Declined). Includes a Location header.</response>
    /// <response code="200">Returned when replaying an idempotent request (with X-Idempotent-Replayed: true).</response>
    /// <response code="400">The payment request or headers were rejected due to invalid input data.</response>
    /// <response code="409">The Idempotency-Key was reused with a different payload, or an identical unkeyed payment was already authorized within the duplicate window.</response>
    /// <response code="429">Rate limit exceeded.</response>
    /// <response code="500">An unexpected server error occurred.</response>
    /// <response code="502">The acquiring bank rejected the gateway payload or returned an unreadable response.</response>
    /// <response code="503">The acquiring bank is temporarily unavailable and the payment could not be processed.</response>
    /// <response code="504">The acquiring bank timed out; the payment outcome is unknown and requires reconciliation.</response>
    [HttpPost]
    [Consumes("application/json")]
    [ProducesResponseType(typeof(PostPaymentResponse), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(PostPaymentResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(RejectedPaymentResponse), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status429TooManyRequests)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status500InternalServerError)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status502BadGateway)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status503ServiceUnavailable)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status504GatewayTimeout)]
    public async Task<ActionResult<PostPaymentResponse>> ProcessPaymentAsync(
        [FromBody] PostPaymentRequest request,
        [FromHeader(Name = IdempotencyKeyHeader)] string? idempotencyKey,
        [FromHeader(Name = MerchantIdHeader)] string? merchantId,
        CancellationToken cancellationToken)
    {
        if (!TryResolveMerchantId(merchantId, out var resolvedMerchantId, out var merchantError))
        {
            return BadRequest(merchantError);
        }

        if (!TryValidateIdempotencyKey(idempotencyKey, out var normalizedIdempotencyKey, out var idempotencyError))
        {
            return BadRequest(idempotencyError);
        }

        if (TryCreateRateLimitResponse(permitCount: 1, out var rateLimitResult))
        {
            return rateLimitResult;
        }

        var result = await _paymentsService.ProcessPaymentAsync(
            request,
            normalizedIdempotencyKey,
            resolvedMerchantId,
            cancellationToken);

        if (result.IsReplayed)
        {
            Response.Headers[IdempotentReplayedHeader] = "true";
            return Ok(result.Response);
        }

        return CreatedAtRoute("GetPayment", new { id = result.Response.Id }, result.Response);
    }

    /// <summary>
    /// Retrieves the details of a previously processed payment by its unique identifier within the caller's merchant scope.
    /// </summary>
    /// <param name="id">The unique identifier of the payment.</param>
    /// <param name="merchantId">Optional merchant identifier for tenant isolation (defaults to <c>default</c> when omitted).</param>
    /// <returns>The masked payment details and status.</returns>
    /// <response code="200">The payment was found and returned.</response>
    /// <response code="400">The supplied X-Merchant-Id header is invalid.</response>
    /// <response code="404">No payment was found for the supplied identifier in the merchant's scope.</response>
    /// <response code="500">An unexpected server error occurred.</response>
    [HttpGet("{id:guid}", Name = "GetPayment")]
    [ProducesResponseType(typeof(GetPaymentResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status500InternalServerError)]
    public ActionResult<GetPaymentResponse> GetPayment(
        Guid id,
        [FromHeader(Name = MerchantIdHeader)] string? merchantId)
    {
        if (!TryResolveMerchantId(merchantId, out var resolvedMerchantId, out var merchantError))
        {
            return BadRequest(merchantError);
        }

        var payment = _paymentsService.GetPayment(id, resolvedMerchantId);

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
    /// Retrieves previously processed payments for the caller's merchant scope with optional filtering and pagination.
    /// </summary>
    /// <param name="query">Optional filters (status, currency, minAmount, maxAmount, cardNumberLastFour) and pagination.</param>
    /// <param name="merchantId">Optional merchant identifier for tenant isolation (defaults to <c>default</c> when omitted).</param>
    /// <returns>A paginated list of masked payment details ordered newest first.</returns>
    /// <response code="200">Matching payments returned successfully.</response>
    /// <response code="400">One or more query parameters or headers are invalid.</response>
    [HttpGet]
    [ProducesResponseType(typeof(PagedResponse<GetPaymentResponse>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(RejectedPaymentResponse), StatusCodes.Status400BadRequest)]
    public ActionResult<PagedResponse<GetPaymentResponse>> GetPayments(
        [FromQuery] PaymentQueryParameters query,
        [FromHeader(Name = MerchantIdHeader)] string? merchantId)
    {
        if (!TryResolveMerchantId(merchantId, out var resolvedMerchantId, out var merchantError))
        {
            return BadRequest(merchantError);
        }

        var result = _paymentsService.GetPayments(query, resolvedMerchantId);
        return Ok(result);
    }

    /// <summary>
    /// Retrieves previously processed payments for the caller's merchant scope matching the last four card digits (PCI-DSS safe),
    /// with optional filtering by status, currency, and amount range.
    /// </summary>
    /// <param name="lastFour">The last four numeric digits of the card number.</param>
    /// <param name="query">Optional filters (status, currency, minAmount, maxAmount) and pagination.</param>
    /// <param name="merchantId">Optional merchant identifier for tenant isolation (defaults to <c>default</c> when omitted).</param>
    /// <returns>A paginated list of matching masked payment details ordered newest first.</returns>
    /// <response code="200">Matching payments returned successfully.</response>
    /// <response code="400">The card suffix, query parameters, or headers are invalid.</response>
    [HttpGet("card/{lastFour}")]
    [ProducesResponseType(typeof(PagedResponse<GetPaymentResponse>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(RejectedPaymentResponse), StatusCodes.Status400BadRequest)]
    public ActionResult<PagedResponse<GetPaymentResponse>> GetPaymentsByCard(
        [FromRoute][NumericString(4, 4)] string lastFour,
        [FromQuery] PaymentQueryParameters query,
        [FromHeader(Name = MerchantIdHeader)] string? merchantId)
    {
        if (!TryResolveMerchantId(merchantId, out var resolvedMerchantId, out var merchantError))
        {
            return BadRequest(merchantError);
        }

        query.CardNumberLastFour = lastFour;
        var result = _paymentsService.GetPayments(query, resolvedMerchantId);
        return Ok(result);
    }

    /// <summary>
    /// Imports a batch of card payments supplied as a JSON array (bounded by <c>PaymentGateway:MaxBatchSize</c> and item-weighted rate limiting).
    /// </summary>
    /// <remarks>
    /// PCI-DSS Requirement 3.3: Card verification values (CVVs) must never be persisted at rest by merchants;
    /// this endpoint is intended strictly for transient in-transit batch submission or test harnesses, and discards CVVs immediately after forwarding to the acquiring bank.
    /// </remarks>
    /// <param name="requests">The list of payment requests to import.</param>
    /// <param name="failOnError">When <c>true</c>, upfront validation failures abort with 400 (0 bank calls); mid-batch failures halt remaining items while preserving already-processed payments (207 Multi-Status).</param>
    /// <param name="merchantId">Optional merchant identifier for tenant isolation (defaults to <c>default</c> when omitted).</param>
    /// <param name="cancellationToken">A token to cancel the request.</param>
    /// <returns>Batch import summary and per-item results.</returns>
    /// <response code="200">The batch was processed (all succeeded, or partial success when failOnError=false).</response>
    /// <response code="207">The batch halted mid-processing under failOnError=true; earlier bank-processed payments remain persisted.</response>
    /// <response code="400">The batch was empty, malformed, exceeded MaxBatchSize, or aborted before bank calls due to validation errors.</response>
    /// <response code="429">Rate limit exceeded (each batch item consumes 1 write permit).</response>
    [HttpPost("import")]
    [SkipAutoValidation]
    [RequestSizeLimit(MaxBatchPayloadBytes)]
    [Consumes("application/json")]
    [ProducesResponseType(typeof(ImportPaymentsResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ImportPaymentsResponse), StatusCodes.Status207MultiStatus)]
    [ProducesResponseType(typeof(ImportPaymentsResponse), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status429TooManyRequests)]
    public async Task<ActionResult<ImportPaymentsResponse>> ImportPaymentsJsonAsync(
        [FromBody] List<PostPaymentRequest>? requests,
        [FromQuery] bool failOnError = false,
        [FromHeader(Name = MerchantIdHeader)] string? merchantId = null,
        CancellationToken cancellationToken = default)
    {
        if (!TryResolveMerchantId(merchantId, out var resolvedMerchantId, out var merchantError))
        {
            return BadRequest(merchantError);
        }

        if (requests is null)
        {
            var message = ModelState.IsValid
                ? "At least one payment request must be supplied."
                : "Invalid JSON batch payload.";

            return BadRequest(new ApiErrorResponse
            {
                Message = message,
                CorrelationId = HttpContext.TraceIdentifier
            });
        }

        if (requests.Count == 0)
        {
            return BadRequest(new ApiErrorResponse
            {
                Message = "At least one payment request must be supplied.",
                CorrelationId = HttpContext.TraceIdentifier
            });
        }

        if (requests.Count > _options.MaxBatchSize)
        {
            return BadRequest(new ApiErrorResponse
            {
                Message = $"Batch size ({requests.Count}) exceeds the maximum allowed limit of {_options.MaxBatchSize} items.",
                CorrelationId = HttpContext.TraceIdentifier
            });
        }

        if (TryCreateRateLimitResponse(permitCount: requests.Count, out var rateLimitResult))
        {
            return rateLimitResult;
        }

        var response = await _batchService.ImportPaymentsAsync(
            requests,
            failOnError,
            resolvedMerchantId,
            cancellationToken);

        return ToBatchActionResult(response);
    }

    /// <summary>
    /// Imports a batch of card payments from a CSV file upload (<c>multipart/form-data</c>) or raw <c>text/csv</c> body.
    /// Expected header/columns: <c>CardNumber,ExpiryMonth,ExpiryYear,Currency,Amount,Cvv</c>.
    /// </summary>
    /// <remarks>
    /// PCI-DSS Requirement 3.3: Merchants must never persist CVVs to disk or store CSV files containing CVVs after authorization.
    /// This endpoint is provided strictly for transient streaming ingestion or test harnesses; CVVs are discarded immediately after bank forwarding.
    /// </remarks>
    /// <param name="file">Optional CSV file uploaded via multipart/form-data.</param>
    /// <param name="failOnError">When <c>true</c>, upfront parse/validation failures abort with 400 (0 bank calls); mid-batch failures halt remaining items while preserving already-processed payments (207 Multi-Status).</param>
    /// <param name="merchantId">Optional merchant identifier for tenant isolation (defaults to <c>default</c> when omitted).</param>
    /// <param name="cancellationToken">A token to cancel the request.</param>
    /// <returns>Batch import summary and per-item results.</returns>
    /// <response code="200">The CSV batch was processed (all succeeded, or partial success when failOnError=false).</response>
    /// <response code="207">The CSV batch halted mid-processing under failOnError=true; earlier bank-processed payments remain persisted.</response>
    /// <response code="400">No CSV content was supplied, batch exceeded MaxBatchSize, or aborted before bank calls due to validation errors.</response>
    /// <response code="429">Rate limit exceeded (each CSV row consumes 1 write permit).</response>
    [HttpPost("import/csv")]
    [RequestSizeLimit(MaxBatchPayloadBytes)]
    [Consumes("multipart/form-data", "text/csv")]
    [ProducesResponseType(typeof(ImportPaymentsResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ImportPaymentsResponse), StatusCodes.Status207MultiStatus)]
    [ProducesResponseType(typeof(ImportPaymentsResponse), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status429TooManyRequests)]
    public async Task<ActionResult<ImportPaymentsResponse>> ImportPaymentsCsvAsync(
        IFormFile? file,
        [FromQuery] bool failOnError = false,
        [FromHeader(Name = MerchantIdHeader)] string? merchantId = null,
        CancellationToken cancellationToken = default)
    {
        if (!TryResolveMerchantId(merchantId, out var resolvedMerchantId, out var merchantError))
        {
            return BadRequest(merchantError);
        }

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

        var parsedBatch = _batchService.ParseCsv(csvContent);
        if (parsedBatch.Count == 0)
        {
            return BadRequest(new ApiErrorResponse
            {
                Message = "At least one payment row must be supplied in the CSV.",
                CorrelationId = HttpContext.TraceIdentifier
            });
        }

        if (parsedBatch.Count > _options.MaxBatchSize)
        {
            return BadRequest(new ApiErrorResponse
            {
                Message = $"Batch size ({parsedBatch.Count}) exceeds the maximum allowed limit of {_options.MaxBatchSize} items.",
                CorrelationId = HttpContext.TraceIdentifier
            });
        }

        if (TryCreateRateLimitResponse(permitCount: parsedBatch.Count, out var rateLimitResult))
        {
            return rateLimitResult;
        }

        var response = await _batchService.ImportPaymentsAsync(
            parsedBatch,
            failOnError,
            resolvedMerchantId,
            cancellationToken);

        return ToBatchActionResult(response);
    }

    private ActionResult<ImportPaymentsResponse> ToBatchActionResult(ImportPaymentsResponse response)
    {
        if (!response.Aborted)
        {
            return Ok(response);
        }

        if (response.PartialCommit)
        {
            return StatusCode(StatusCodes.Status207MultiStatus, response);
        }

        return BadRequest(response);
    }

    private bool TryCreateRateLimitResponse(int permitCount, out ObjectResult rateLimitResult)
    {
        var partitionKey = HttpContext.Connection.RemoteIpAddress?.ToString() ?? "local";
        var attempt = _rateLimiter.AttemptAcquire(partitionKey, permitCount);

        if (attempt.IsAcquired)
        {
            rateLimitResult = null!;
            return false;
        }

        Response.Headers.RetryAfter = Math.Max(1, attempt.RetryAfterSeconds).ToString(CultureInfo.InvariantCulture);
        rateLimitResult = StatusCode(
            StatusCodes.Status429TooManyRequests,
            new ApiErrorResponse
            {
                Message = "Too many payment requests. Please wait a moment and try again.",
                CorrelationId = HttpContext.TraceIdentifier
            });
        return true;
    }

    private bool TryResolveMerchantId(string? rawHeader, out string merchantId, out ApiErrorResponse? error)
    {
        if (string.IsNullOrWhiteSpace(rawHeader))
        {
            merchantId = Payment.DefaultMerchantId;
            error = null;
            return true;
        }

        var trimmed = rawHeader.Trim();
        if (!SafeHeaderIdentifier.IsValidIdentifier(trimmed))
        {
            merchantId = string.Empty;
            error = new ApiErrorResponse
            {
                Message = "The X-Merchant-Id header must be 1 to 64 characters containing only letters, digits, '.', '_', or '-'.",
                CorrelationId = HttpContext.TraceIdentifier
            };
            return false;
        }

        merchantId = trimmed;
        error = null;
        return true;
    }

    private bool TryValidateIdempotencyKey(string? rawHeader, out string? normalizedKey, out ApiErrorResponse? error)
    {
        if (string.IsNullOrWhiteSpace(rawHeader))
        {
            normalizedKey = null;
            error = null;
            return true;
        }

        var trimmed = rawHeader.Trim();
        if (!SafeHeaderIdentifier.IsValidIdempotencyKey(trimmed))
        {
            normalizedKey = null;
            error = new ApiErrorResponse
            {
                Message = "The Idempotency-Key header must be 1 to 128 characters containing only letters, digits, '.', '_', '-', or ':'.",
                CorrelationId = HttpContext.TraceIdentifier
            };
            return false;
        }

        normalizedKey = trimmed;
        error = null;
        return true;
    }
}
