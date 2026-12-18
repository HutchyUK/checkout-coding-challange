using System.ComponentModel.DataAnnotations;

using Microsoft.Extensions.Options;

using PaymentGateway.Api.Clients;
using PaymentGateway.Api.Configuration;
using PaymentGateway.Api.Models;
using PaymentGateway.Api.Models.Domain;
using PaymentGateway.Api.Models.Requests;
using PaymentGateway.Api.Models.Responses;
using PaymentGateway.Api.Observability;

namespace PaymentGateway.Api.Services;

/// <summary>
/// Coordinates JSON and CSV batch payment imports with upfront validation, bounded concurrency,
/// and fail-fast halting that preserves already-authorized acquiring bank payments.
/// </summary>
public sealed class PaymentBatchService : IPaymentBatchService
{
    private readonly IPaymentsService _paymentsService;
    private readonly PaymentMetrics _metrics;
    private readonly TimeProvider _timeProvider;
    private readonly PaymentGatewayOptions _options;
    private readonly ILogger<PaymentBatchService> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="PaymentBatchService"/> class.
    /// </summary>
    public PaymentBatchService(
        IPaymentsService paymentsService,
        PaymentMetrics metrics,
        TimeProvider timeProvider,
        IOptions<PaymentGatewayOptions> options,
        ILogger<PaymentBatchService> logger)
    {
        _paymentsService = paymentsService ?? throw new ArgumentNullException(nameof(paymentsService));
        _metrics = metrics ?? throw new ArgumentNullException(nameof(metrics));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
        _options = options?.Value ?? throw new ArgumentNullException(nameof(options));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <inheritdoc />
    public int CountCsvItems(string csvContent)
    {
        return CsvPaymentParser.Parse(csvContent).Count;
    }

    /// <inheritdoc />
    public Task<ImportPaymentsResponse> ImportPaymentsAsync(
        IReadOnlyList<PostPaymentRequest> requests,
        bool failOnError,
        string merchantId = Payment.DefaultMerchantId,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(requests);

        var parsedItems = requests
            .Select((req, index) => new ParsedBatchItem(index, req, null))
            .ToList();

        return ImportParsedItemsAsync(parsedItems, failOnError, merchantId, cancellationToken);
    }

    /// <inheritdoc />
    public Task<ImportPaymentsResponse> ImportPaymentsFromCsvAsync(
        string csvContent,
        bool failOnError,
        string merchantId = Payment.DefaultMerchantId,
        CancellationToken cancellationToken = default)
    {
        var parsedItems = CsvPaymentParser.Parse(csvContent);
        return ImportParsedItemsAsync(parsedItems, failOnError, merchantId, cancellationToken);
    }

    private async Task<ImportPaymentsResponse> ImportParsedItemsAsync(
        IReadOnlyList<ParsedBatchItem> items,
        bool failOnError,
        string merchantId,
        CancellationToken cancellationToken)
    {
        var results = new ImportPaymentItemResult[items.Count];
        var validationFailed = ValidateBatchUpfront(items, results);

        if (failOnError && validationFailed)
        {
            MarkUnprocessedItemsAborted(items, results, "Batch was aborted before processing because another item failed validation.");
            return BuildImportResponse(items.Count, results, aborted: true);
        }

        if (failOnError)
        {
            var aborted = await ProcessSequentiallyWithFailFastAsync(items, results, merchantId, cancellationToken)
                .ConfigureAwait(false);
            return BuildImportResponse(items.Count, results, aborted);
        }

        await ProcessWithBoundedConcurrencyAsync(items, results, merchantId, cancellationToken)
            .ConfigureAwait(false);
        return BuildImportResponse(items.Count, results, aborted: false);
    }

    private async Task<bool> ProcessSequentiallyWithFailFastAsync(
        IReadOnlyList<ParsedBatchItem> items,
        ImportPaymentItemResult[] results,
        string merchantId,
        CancellationToken cancellationToken)
    {
        for (var i = 0; i < items.Count; i++)
        {
            if (results[i] is not null)
            {
                _metrics.RecordPaymentOutcome("rejected");
                continue;
            }

            var (itemResult, failed) = await ProcessSingleItemAsync(items[i], merchantId, cancellationToken)
                .ConfigureAwait(false);
            results[i] = itemResult;

            if (failed)
            {
                // Preserve already-processed payments (never delete bank-authorized records) and halt remaining items.
                _logger.LogWarning(
                    "Halting batch import for merchant {MerchantId} at item {Index} (failOnError=true). Previously processed payments remain persisted.",
                    merchantId,
                    items[i].Index);

                MarkUnprocessedItemsAborted(
                    items,
                    results,
                    "Item was not sent to the acquiring bank because an earlier item failed processing.");
                return true;
            }
        }

        return false;
    }

    private async Task ProcessWithBoundedConcurrencyAsync(
        IReadOnlyList<ParsedBatchItem> items,
        ImportPaymentItemResult[] results,
        string merchantId,
        CancellationToken cancellationToken)
    {
        var maxConcurrency = Math.Max(1, _options.MaxBatchConcurrency);
        using var semaphore = new SemaphoreSlim(maxConcurrency, maxConcurrency);
        var tasks = new List<Task>(items.Count);

        for (var i = 0; i < items.Count; i++)
        {
            if (results[i] is not null)
            {
                _metrics.RecordPaymentOutcome("rejected");
                continue;
            }

            var index = i;
            var item = items[index];

            tasks.Add(Task.Run(async () =>
            {
                await semaphore.WaitAsync(cancellationToken).ConfigureAwait(false);
                try
                {
                    var (itemResult, _) = await ProcessSingleItemAsync(item, merchantId, cancellationToken)
                        .ConfigureAwait(false);
                    results[index] = itemResult;
                }
                finally
                {
                    semaphore.Release();
                }
            }, cancellationToken));
        }

        await Task.WhenAll(tasks).ConfigureAwait(false);
    }

    private async Task<(ImportPaymentItemResult Result, bool Failed)> ProcessSingleItemAsync(
        ParsedBatchItem item,
        string merchantId,
        CancellationToken cancellationToken)
    {
        try
        {
            var processed = await _paymentsService
                .ProcessPaymentAsync(item.Request!, idempotencyKey: null, merchantId, cancellationToken)
                .ConfigureAwait(false);

            return (new ImportPaymentItemResult
            {
                Index = item.Index,
                Status = processed.Response.Status,
                Payment = processed.Response
            }, false);
        }
        catch (BankSimulatorUnavailableException)
        {
            _metrics.RecordPaymentOutcome("unavailable");
            return (CreateRejectedItem(item.Index, "BankSimulator", "Acquiring bank is temporarily unavailable."), true);
        }
        catch (BankSimulatorBadGatewayException)
        {
            _metrics.RecordPaymentOutcome("bad_gateway");
            return (CreateRejectedItem(item.Index, "BankSimulator", "Acquiring bank rejected the gateway request."), true);
        }
        catch (BankSimulatorTimeoutException)
        {
            _metrics.RecordPaymentOutcome("timeout");
            return (CreateRejectedItem(item.Index, "BankSimulator", "Acquiring bank timed out; payment outcome is unknown."), true);
        }
        catch (DuplicatePaymentException ex)
        {
            _metrics.RecordPaymentOutcome("duplicate_blocked");
            return (CreateRejectedItem(item.Index, "Duplicate", ex.Message), true);
        }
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

    private static void MarkUnprocessedItemsAborted(
        IReadOnlyList<ParsedBatchItem> items,
        ImportPaymentItemResult[] results,
        string reason)
    {
        for (var i = 0; i < items.Count; i++)
        {
            if (results[i] is null)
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
        bool aborted)
    {
        var succeededCount = results.Count(r => r.Payment is not null);
        return new ImportPaymentsResponse
        {
            TotalCount = totalCount,
            SucceededCount = succeededCount,
            FailedCount = totalCount - succeededCount,
            Aborted = aborted,
            PartialCommit = aborted && succeededCount > 0,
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

    private sealed class TimeProviderServiceProvider(TimeProvider timeProvider) : IServiceProvider
    {
        public object? GetService(Type serviceType)
        {
            return serviceType == typeof(TimeProvider) ? timeProvider : null;
        }
    }
}
