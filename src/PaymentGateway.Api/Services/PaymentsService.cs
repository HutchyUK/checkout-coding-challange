using System.ComponentModel.DataAnnotations;

using Microsoft.Extensions.Options;

using PaymentGateway.Api.Clients;
using PaymentGateway.Api.Configuration;
using PaymentGateway.Api.Mappers;
using PaymentGateway.Api.Models;
using PaymentGateway.Api.Models.Requests;
using PaymentGateway.Api.Models.Responses;
using PaymentGateway.Api.Observability;
using PaymentGateway.Common.Models;
using PaymentGateway.Common.Utilities;

namespace PaymentGateway.Api.Services;

/// <summary>
/// Coordinates payment authorization, idempotency, duplicate detection, batch import, and retrieval.
/// </summary>
public class PaymentsService : IPaymentsService
{
    private readonly IBankSimulatorClient _bankSimulatorClient;
    private readonly IPaymentsRepository _paymentsRepository;
    private readonly IIdempotencyStore _idempotencyStore;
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
        PaymentMapper mapper,
        PaymentMetrics metrics,
        TimeProvider timeProvider,
        IOptions<PaymentGatewayOptions> options,
        ILogger<PaymentsService> logger)
    {
        _bankSimulatorClient = bankSimulatorClient ?? throw new ArgumentNullException(nameof(bankSimulatorClient));
        _paymentsRepository = paymentsRepository ?? throw new ArgumentNullException(nameof(paymentsRepository));
        _idempotencyStore = idempotencyStore ?? throw new ArgumentNullException(nameof(idempotencyStore));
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
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var fingerprint = ComputeFingerprint(request);

        if (!string.IsNullOrWhiteSpace(idempotencyKey))
        {
            return _idempotencyStore.ExecuteAsync(
                idempotencyKey.Trim(),
                fingerprint,
                () => ProcessCoreAsync(request, fingerprint, cancellationToken),
                cancellationToken);
        }

        return ProcessCoreAsync(request, fingerprint, cancellationToken);
    }

    /// <inheritdoc />
    public GetPaymentResponse? GetPayment(Guid id)
    {
        var payment = _paymentsRepository.Get(id);
        return payment is null ? null : _mapper.ToGetPaymentResponse(payment);
    }

    /// <inheritdoc />
    public PagedResponse<GetPaymentResponse> GetPayments(PaymentQueryParameters query)
    {
        ArgumentNullException.ThrowIfNull(query);

        var queryResult = _paymentsRepository.Query(query);
        var mapped = queryResult.Items.Select(_mapper.ToGetPaymentResponse).ToList();

        return new PagedResponse<GetPaymentResponse>
        {
            Items = mapped,
            Page = query.Page,
            PageSize = query.PageSize,
            TotalCount = queryResult.TotalCount
        };
    }

    /// <inheritdoc />
    public Task<ImportPaymentsResponse> ImportPaymentsAsync(
        IReadOnlyList<PostPaymentRequest> requests,
        bool failOnError,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(requests);

        var parsedItems = requests
            .Select((req, index) => new ParsedBatchItem(index, req, null))
            .ToList();

        return ImportParsedItemsAsync(parsedItems, failOnError, cancellationToken);
    }

    /// <inheritdoc />
    public Task<ImportPaymentsResponse> ImportPaymentsFromCsvAsync(
        string csvContent,
        bool failOnError,
        CancellationToken cancellationToken = default)
    {
        var parsedItems = CsvPaymentParser.Parse(csvContent);
        return ImportParsedItemsAsync(parsedItems, failOnError, cancellationToken);
    }

    private async Task<ProcessPaymentResult> ProcessCoreAsync(
        PostPaymentRequest request,
        string fingerprint,
        CancellationToken cancellationToken)
    {
        var now = _timeProvider.GetUtcNow();
        var duplicateWindowStart = now.AddMinutes(-_options.DuplicateWindowMinutes);

        if (_paymentsRepository.HasRecentAuthorizedDuplicate(fingerprint, duplicateWindowStart))
        {
            var declinedDuplicate = _mapper.ToPayment(
                request,
                Guid.NewGuid(),
                PaymentStatus.Declined,
                authorizationCode: null,
                fingerprint,
                now);

            _paymentsRepository.Add(declinedDuplicate);
            _metrics.RecordPaymentOutcome("duplicate_declined", declinedDuplicate.Currency);

            _logger.LogWarning(
                "Declined duplicate payment {PaymentId} for {Amount} {Currency} without contacting acquiring bank.",
                declinedDuplicate.Id,
                declinedDuplicate.Amount,
                declinedDuplicate.Currency);

            return new ProcessPaymentResult(
                _mapper.ToPostPaymentResponse(declinedDuplicate),
                IsReplayed: false,
                IsDuplicateDeclined: true);
        }

        var bankRequest = _mapper.ToBankSimulatorRequest(request);
        var bankResponse = await _bankSimulatorClient
            .ProcessPaymentAsync(bankRequest, cancellationToken)
            .ConfigureAwait(false);

        var status = bankResponse.Authorized
            ? PaymentStatus.Authorized
            : PaymentStatus.Declined;

        var payment = _mapper.ToPayment(
            request,
            Guid.NewGuid(),
            status,
            bankResponse.AuthorizationCode,
            fingerprint,
            now);

        _paymentsRepository.Add(payment);

        _metrics.RecordPaymentOutcome(
            status == PaymentStatus.Authorized ? "authorized" : "declined",
            payment.Currency);

        _logger.LogInformation(
            "Processed payment {PaymentId} with status {PaymentStatus} for {Amount} {Currency}.",
            payment.Id,
            payment.Status,
            payment.Amount,
            payment.Currency);

        return new ProcessPaymentResult(_mapper.ToPostPaymentResponse(payment));
    }

    private async Task<ImportPaymentsResponse> ImportParsedItemsAsync(
        IReadOnlyList<ParsedBatchItem> items,
        bool failOnError,
        CancellationToken cancellationToken)
    {
        var results = new ImportPaymentItemResult[items.Count];
        var validationFailed = ValidateBatchUpfront(items, results);

        if (failOnError && validationFailed)
        {
            MarkBatchRolledBack(items, results, "Batch was aborted because another item failed validation.");
            return BuildImportResponse(items.Count, results, rolledBack: true);
        }

        var persistedIds = new List<Guid>();
        var rolledBack = false;

        for (var i = 0; i < items.Count; i++)
        {
            if (results[i] is not null)
            {
                _metrics.RecordPaymentOutcome("rejected");
                continue;
            }

            try
            {
                var processed = await ProcessPaymentAsync(items[i].Request!, idempotencyKey: null, cancellationToken)
                    .ConfigureAwait(false);

                persistedIds.Add(processed.Response.Id);
                results[i] = new ImportPaymentItemResult
                {
                    Index = items[i].Index,
                    Status = processed.Response.Status,
                    Payment = processed.Response
                };
            }
            catch (BankSimulatorUnavailableException)
            {
                _metrics.RecordPaymentOutcome("unavailable");
                results[i] = CreateRejectedItem(items[i].Index, "BankSimulator", "Acquiring bank is temporarily unavailable.");

                if (failOnError)
                {
                    rolledBack = true;
                    foreach (var id in persistedIds)
                    {
                        _paymentsRepository.Remove(id);
                    }

                    MarkBatchRolledBack(items, results, "Batch was rolled back because another item failed processing.");
                    break;
                }
            }
        }

        return BuildImportResponse(items.Count, results, rolledBack);
    }

    private bool ValidateBatchUpfront(IReadOnlyList<ParsedBatchItem> items, ImportPaymentItemResult[] results)
    {
        var anyFailed = false;

        for (var i = 0; i < items.Count; i++)
        {
            var item = items[i];
            if (item.ParseError is not null || item.Request is null)
            {
                anyFailed = true;
                results[i] = CreateRejectedItem(item.Index, "Row", item.ParseError ?? "Invalid payment entry.");
                continue;
            }

            var validationErrors = ValidateRequest(item.Request);
            if (validationErrors.Count > 0)
            {
                anyFailed = true;
                results[i] = new ImportPaymentItemResult
                {
                    Index = item.Index,
                    Status = PaymentStatus.Rejected,
                    Errors = validationErrors
                };
            }
        }

        return anyFailed;
    }

    private static void MarkBatchRolledBack(
        IReadOnlyList<ParsedBatchItem> items,
        ImportPaymentItemResult[] results,
        string reason)
    {
        for (var i = 0; i < items.Count; i++)
        {
            if (results[i] is null || results[i].Payment is not null)
            {
                results[i] = CreateRejectedItem(items[i].Index, "Batch", reason);
            }
        }
    }

    private static ImportPaymentItemResult CreateRejectedItem(int index, string errorKey, string errorMessage)
    {
        return new ImportPaymentItemResult
        {
            Index = index,
            Status = PaymentStatus.Rejected,
            Errors = new Dictionary<string, string[]> { [errorKey] = [errorMessage] }
        };
    }

    private static ImportPaymentsResponse BuildImportResponse(
        int totalCount,
        ImportPaymentItemResult[] results,
        bool rolledBack)
    {
        var succeededCount = rolledBack ? 0 : results.Count(r => r.Payment is not null);
        return new ImportPaymentsResponse
        {
            TotalCount = totalCount,
            SucceededCount = succeededCount,
            FailedCount = totalCount - succeededCount,
            RolledBack = rolledBack,
            Results = results
        };
    }

    private Dictionary<string, string[]> ValidateRequest(PostPaymentRequest request)
    {
        var context = new ValidationContext(request, new TimeProviderServiceProvider(_timeProvider), items: null);
        var validationResults = new List<ValidationResult>();
        Validator.TryValidateObject(request, context, validationResults, validateAllProperties: true);

        var errors = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var result in validationResults)
        {
            var members = result.MemberNames.Any() ? result.MemberNames : ["Request"];
            var message = result.ErrorMessage ?? "The supplied value is invalid.";

            foreach (var member in members)
            {
                if (!errors.TryGetValue(member, out var list))
                {
                    list = [];
                    errors[member] = list;
                }

                list.Add(message);
            }
        }

        return errors.ToDictionary(kvp => kvp.Key, kvp => kvp.Value.ToArray(), StringComparer.Ordinal);
    }

    private static string ComputeFingerprint(PostPaymentRequest request)
    {
        var canonical = $"{request.CardNumber}|{request.ExpiryMonth:D2}|{request.ExpiryYear:D4}|{request.Currency}|{request.Amount}";
        return HashingUtility.ComputeSha256Hex(canonical);
    }

    private sealed class TimeProviderServiceProvider(TimeProvider timeProvider) : IServiceProvider
    {
        public object? GetService(Type serviceType)
        {
            return serviceType == typeof(TimeProvider) ? timeProvider : null;
        }
    }
}
