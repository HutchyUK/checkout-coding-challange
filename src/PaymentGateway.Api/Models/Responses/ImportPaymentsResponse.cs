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
    /// Number of payments that failed validation or processing.
    /// </summary>
    public int FailedCount { get; set; }

    /// <summary>
    /// Indicates whether the entire batch was rolled back because <c>failOnError=true</c> and at least one item failed.
    /// </summary>
    public bool RolledBack { get; set; }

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
