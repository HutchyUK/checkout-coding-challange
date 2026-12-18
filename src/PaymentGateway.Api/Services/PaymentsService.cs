using PaymentGateway.Api.Clients;
using PaymentGateway.Api.Mappers;
using PaymentGateway.Api.Models;
using PaymentGateway.Api.Models.Domain;
using PaymentGateway.Api.Models.Requests;
using PaymentGateway.Api.Models.Responses;
using PaymentGateway.Api.Observability;
using PaymentGateway.Common.Models;

namespace PaymentGateway.Api.Services;

/// <summary>
/// Coordinates single-payment authorization, idempotency, concurrency-safe duplicate protection, and retrieval.
/// </summary>
public class PaymentsService : IPaymentsService
{
    private readonly IBankSimulatorClient _bankSimulatorClient;
    private readonly IPaymentsRepository _paymentsRepository;
    private readonly IIdempotencyStore _idempotencyStore;
    private readonly IDuplicatePaymentGuard _duplicateGuard;
    private readonly IPaymentFingerprintService _fingerprintService;
    private readonly PaymentMapper _mapper;
    private readonly PaymentMetrics _metrics;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<PaymentsService> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="PaymentsService"/> class.
    /// </summary>
    public PaymentsService(
        IBankSimulatorClient bankSimulatorClient,
        IPaymentsRepository paymentsRepository,
        IIdempotencyStore idempotencyStore,
        IDuplicatePaymentGuard duplicateGuard,
        IPaymentFingerprintService fingerprintService,
        PaymentMapper mapper,
        PaymentMetrics metrics,
        TimeProvider timeProvider,
        ILogger<PaymentsService> logger)
    {
        _bankSimulatorClient = bankSimulatorClient ?? throw new ArgumentNullException(nameof(bankSimulatorClient));
        _paymentsRepository = paymentsRepository ?? throw new ArgumentNullException(nameof(paymentsRepository));
        _idempotencyStore = idempotencyStore ?? throw new ArgumentNullException(nameof(idempotencyStore));
        _duplicateGuard = duplicateGuard ?? throw new ArgumentNullException(nameof(duplicateGuard));
        _fingerprintService = fingerprintService ?? throw new ArgumentNullException(nameof(fingerprintService));
        _mapper = mapper ?? throw new ArgumentNullException(nameof(mapper));
        _metrics = metrics ?? throw new ArgumentNullException(nameof(metrics));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <inheritdoc />
    public Task<ProcessPaymentResult> ProcessPaymentAsync(
        PostPaymentRequest request,
        string? idempotencyKey = null,
        string merchantId = Payment.DefaultMerchantId,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(merchantId);

        var fingerprint = _fingerprintService.ComputeFingerprint(merchantId, request);

        if (!string.IsNullOrWhiteSpace(idempotencyKey))
        {
            // Explicit Idempotency-Key expresses merchant intent: same key replays, new key permits intentional repeat purchases.
            return _idempotencyStore.ExecuteAsync(
                idempotencyKey.Trim(),
                fingerprint,
                () => ExecuteBankAuthorizationAsync(request, merchantId, fingerprint, recordDuplicateIndex: true, cancellationToken),
                merchantId,
                cancellationToken);
        }

        return _duplicateGuard.ExecuteGuardedAsync(
            fingerprint,
            () => ExecuteBankAuthorizationAsync(request, merchantId, fingerprint, recordDuplicateIndex: false, cancellationToken),
            cancellationToken);
    }

    /// <inheritdoc />
    public GetPaymentResponse? GetPayment(Guid id, string merchantId = Payment.DefaultMerchantId)
    {
        var payment = _paymentsRepository.Get(id, merchantId);
        return payment is null ? null : _mapper.ToGetPaymentResponse(payment);
    }

    /// <inheritdoc />
    public PagedResponse<GetPaymentResponse> GetPayments(
        PaymentQueryParameters query,
        string merchantId = Payment.DefaultMerchantId)
    {
        ArgumentNullException.ThrowIfNull(query);

        var queryResult = _paymentsRepository.Query(query, merchantId);
        var mapped = queryResult.Items.Select(_mapper.ToGetPaymentResponse).ToList();

        return new PagedResponse<GetPaymentResponse>
        {
            Items = mapped,
            Page = query.Page,
            PageSize = query.PageSize,
            TotalCount = queryResult.TotalCount
        };
    }

    private async Task<ProcessPaymentResult> ExecuteBankAuthorizationAsync(
        PostPaymentRequest request,
        string merchantId,
        string fingerprint,
        bool recordDuplicateIndex,
        CancellationToken cancellationToken)
    {
        var bankRequest = _mapper.ToBankSimulatorRequest(request);
        var bankResponse = await _bankSimulatorClient
            .ProcessPaymentAsync(bankRequest, cancellationToken)
            .ConfigureAwait(false);

        var status = bankResponse.Authorized
            ? PaymentStatus.Authorized
            : PaymentStatus.Declined;

        var now = _timeProvider.GetUtcNow();
        var payment = _mapper.ToPayment(
            request,
            Guid.NewGuid(),
            merchantId,
            status,
            bankResponse.AuthorizationCode,
            now);

        _paymentsRepository.Add(payment);

        if (recordDuplicateIndex && status == PaymentStatus.Authorized)
        {
            _duplicateGuard.RecordAuthorized(fingerprint, now);
        }

        _metrics.RecordPaymentOutcome(
            status == PaymentStatus.Authorized ? "authorized" : "declined",
            payment.Currency);

        _logger.LogInformation(
            "Processed payment {PaymentId} for merchant {MerchantId} with status {PaymentStatus} for {Amount} {Currency}.",
            payment.Id,
            merchantId,
            payment.Status,
            payment.Amount,
            payment.Currency);

        return new ProcessPaymentResult(_mapper.ToPostPaymentResponse(payment));
    }
}
