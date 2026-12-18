using Microsoft.Extensions.Options;

using PaymentGateway.Api.Clients;
using PaymentGateway.Api.Configuration;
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
    private readonly IPaymentFingerprintService _fingerprintService;
    private readonly KeyedAsyncLock _duplicateLock;
    private readonly PaymentMapper _mapper;
    private readonly PaymentMetrics _metrics;
    private readonly TimeProvider _timeProvider;
    private readonly PaymentGatewayOptions _options;
    private readonly ILogger<PaymentsService> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="PaymentsService"/> class.
    /// </summary>
    public PaymentsService(
        IBankSimulatorClient bankSimulatorClient,
        IPaymentsRepository paymentsRepository,
        IIdempotencyStore idempotencyStore,
        IPaymentFingerprintService fingerprintService,
        KeyedAsyncLock duplicateLock,
        PaymentMapper mapper,
        PaymentMetrics metrics,
        TimeProvider timeProvider,
        IOptions<PaymentGatewayOptions> options,
        ILogger<PaymentsService> logger)
    {
        _bankSimulatorClient = bankSimulatorClient ?? throw new ArgumentNullException(nameof(bankSimulatorClient));
        _paymentsRepository = paymentsRepository ?? throw new ArgumentNullException(nameof(paymentsRepository));
        _idempotencyStore = idempotencyStore ?? throw new ArgumentNullException(nameof(idempotencyStore));
        _fingerprintService = fingerprintService ?? throw new ArgumentNullException(nameof(fingerprintService));
        _duplicateLock = duplicateLock ?? throw new ArgumentNullException(nameof(duplicateLock));
        _mapper = mapper ?? throw new ArgumentNullException(nameof(mapper));
        _metrics = metrics ?? throw new ArgumentNullException(nameof(metrics));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
        _options = options?.Value ?? throw new ArgumentNullException(nameof(options));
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
                () => ExecuteBankAuthorizationAsync(request, merchantId, fingerprint, cancellationToken),
                merchantId,
                cancellationToken);
        }

        return ProcessUnkeyedWithDuplicateGuardAsync(request, merchantId, fingerprint, cancellationToken);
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

    private async Task<ProcessPaymentResult> ProcessUnkeyedWithDuplicateGuardAsync(
        PostPaymentRequest request,
        string merchantId,
        string fingerprint,
        CancellationToken cancellationToken)
    {
        if (_options.DuplicateWindowMinutes <= 0)
        {
            return await ExecuteBankAuthorizationAsync(request, merchantId, fingerprint, cancellationToken)
                .ConfigureAwait(false);
        }

        // Serialize check-then-authorize per keyed fingerprint so simultaneous identical unkeyed requests
        // cannot race past duplicate detection and double-charge the card.
        using var fingerprintLock = await _duplicateLock
            .AcquireAsync(fingerprint, cancellationToken)
            .ConfigureAwait(false);

        var now = _timeProvider.GetUtcNow();
        var duplicateWindowStart = now.AddMinutes(-_options.DuplicateWindowMinutes);

        if (_paymentsRepository.HasRecentAuthorizedDuplicate(fingerprint, duplicateWindowStart))
        {
            _logger.LogWarning(
                "Blocked duplicate unkeyed payment for merchant {MerchantId} ({Amount} {Currency}) within {WindowMinutes}m window.",
                merchantId,
                request.Amount,
                request.Currency,
                _options.DuplicateWindowMinutes);

            throw new DuplicatePaymentException();
        }

        return await ExecuteBankAuthorizationAsync(request, merchantId, fingerprint, cancellationToken)
            .ConfigureAwait(false);
    }

    private async Task<ProcessPaymentResult> ExecuteBankAuthorizationAsync(
        PostPaymentRequest request,
        string merchantId,
        string fingerprint,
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

        _paymentsRepository.Add(
            payment,
            authorizedFingerprint: status == PaymentStatus.Authorized ? fingerprint : null);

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
