using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace PaymentGateway.Api.Observability;

/// <summary>
/// Emits domain metrics for payment processing and acquiring bank latency using <see cref="Meter"/>.
/// </summary>
public sealed class PaymentMetrics : IDisposable
{
    /// <summary>
    /// The meter name registered with OpenTelemetry and .NET diagnostics tools.
    /// </summary>
    public const string MeterName = "PaymentGateway.Api";

    private readonly Meter _meter;
    private readonly Counter<long> _paymentsProcessed;
    private readonly Histogram<double> _bankSimulatorDurationMs;

    /// <summary>
    /// Initializes a new instance of the <see cref="PaymentMetrics"/> class.
    /// </summary>
    public PaymentMetrics()
    {
        _meter = new Meter(MeterName, "1.0.0");

        _paymentsProcessed = _meter.CreateCounter<long>(
            name: "payments.processed",
            unit: "{payment}",
            description: "Total number of payment requests processed, tagged by outcome status and currency.");

        _bankSimulatorDurationMs = _meter.CreateHistogram<double>(
            name: "payments.bank_simulator.duration",
            unit: "ms",
            description: "Duration of HTTP calls to the acquiring bank simulator in milliseconds.");
    }

    /// <summary>
    /// Records a payment processing outcome.
    /// </summary>
    /// <param name="status">The outcome status (e.g., authorized, declined, rejected, unavailable).</param>
    /// <param name="currency">The ISO currency code, if supplied.</param>
    public void RecordPaymentOutcome(string status, string? currency = null)
    {
        var tags = new TagList
        {
            { "status", status }
        };

        if (!string.IsNullOrWhiteSpace(currency))
        {
            tags.Add("currency", currency);
        }

        _paymentsProcessed.Add(1, tags);
    }

    /// <summary>
    /// Records the duration of a call to the acquiring bank simulator.
    /// </summary>
    /// <param name="durationMs">Elapsed time in milliseconds.</param>
    /// <param name="outcome">The call outcome (e.g., success, error).</param>
    public void RecordBankSimulatorDuration(double durationMs, string outcome)
    {
        _bankSimulatorDurationMs.Record(
            durationMs,
            new KeyValuePair<string, object?>("outcome", outcome));
    }

    /// <inheritdoc />
    public void Dispose()
    {
        _meter.Dispose();
    }
}
