namespace PaymentGateway.Api.Models.Responses;

/// <summary>
/// Summary response returned after importing a batch of payments via JSON or CSV.
/// </summary>
public class ImportPaymentsResponse
{
    /// <summary>
    /// Total number of payment items supplied in the batch.
    /// </summary>
    public int TotalCount { get; set; }

    /// <summary>
    /// Number of payments successfully processed by the acquiring bank (Authorized or Declined).
    /// </summary>
    public int SucceededCount { get; set; }

    /// <summary>
    /// Number of payments that failed validation/processing or were not attempted after a fail-fast halt.
    /// </summary>
    public int FailedCount { get; set; }

    /// <summary>
    /// Indicates whether processing was aborted because <c>failOnError=true</c> and at least one item failed.
    /// </summary>
    public bool Aborted { get; set; }

    /// <summary>
    /// Indicates whether the batch halted mid-processing after one or more earlier items were already
    /// submitted to and persisted from the acquiring bank. Already-processed payments are intentionally
    /// preserved (not deleted) because the acquiring bank does not support void/reversal calls.
    /// </summary>
    public bool PartialCommit { get; set; }

    /// <summary>
    /// Per-item processing results in the same order as the input batch.
    /// </summary>
    public IReadOnlyList<ImportPaymentItemResult> Results { get; set; } = Array.Empty<ImportPaymentItemResult>();
}

/// <summary>
/// Processing outcome for a single item within a batch payment import.
/// </summary>
public class ImportPaymentItemResult
{
    /// <summary>
    /// Zero-based index of the item in the submitted batch.
    /// </summary>
    public int Index { get; set; }

    /// <summary>
    /// Outcome status (<see cref="PaymentStatus.Authorized"/>, <see cref="PaymentStatus.Declined"/>, or <see cref="PaymentStatus.Rejected"/>).
    /// </summary>
    public PaymentStatus Status { get; set; }

    /// <summary>
    /// The created payment summary if the item was processed and persisted; otherwise <c>null</c>.
    /// </summary>
    public PostPaymentResponse? Payment { get; set; }

    /// <summary>
    /// Validation or processing errors for this item, if any.
    /// </summary>
    public IDictionary<string, string[]>? Errors { get; set; }
}
