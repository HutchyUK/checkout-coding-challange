using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.Json;

namespace PaymentGateway.Api.Tests.Integration;

/// <summary>
/// Captures details of an outbound HTTP request sent to the simulated acquiring bank.
/// </summary>
public sealed record CapturedBankRequest(HttpMethod Method, Uri? RequestUri, string? Body);

/// <summary>
/// Thread-safe <see cref="HttpMessageHandler"/> mirroring Mountebank's <c>bank_simulator.ejs</c> behavior
/// for end-to-end integration tests without requiring Docker.
/// </summary>
public sealed class SimulatedBankHttpMessageHandler : HttpMessageHandler
{
    private readonly ConcurrentQueue<CapturedBankRequest> _requests = new();

    /// <summary>
    /// Gets or sets a value indicating whether the simulated bank is reachable.
    /// When <c>false</c>, all requests throw <see cref="HttpRequestException"/> to simulate an outage.
    /// </summary>
    public bool IsAvailable { get; set; } = true;

    /// <summary>
    /// Optional forced HTTP status code returned for <c>POST /payments</c> requests (e.g., to test 400 Bad Request handling).
    /// </summary>
    public HttpStatusCode? ForcedPaymentStatusCode { get; set; }

    /// <summary>
    /// Optional artificial latency applied to <c>POST /payments</c> requests (e.g., to test timeouts and concurrency locking).
    /// </summary>
    public TimeSpan SimulatedDelay { get; set; } = TimeSpan.Zero;

    /// <summary>
    /// Gets all captured requests sent to the simulated bank.
    /// </summary>
    public IReadOnlyCollection<CapturedBankRequest> Requests => _requests.ToArray();

    /// <summary>
    /// Gets all captured <c>POST /payments</c> requests sent to the simulated bank.
    /// </summary>
    public IReadOnlyCollection<CapturedBankRequest> PaymentRequests =>
        _requests.Where(r => r.Method == HttpMethod.Post).ToArray();

    /// <inheritdoc />
    protected override async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        var body = request.Content is null
            ? null
            : await request.Content.ReadAsStringAsync(cancellationToken);

        _requests.Enqueue(new CapturedBankRequest(request.Method, request.RequestUri, body));

        if (!IsAvailable)
        {
            throw new HttpRequestException("Simulated acquiring bank outage.");
        }

        // Readiness probe (GET /)
        if (request.Method == HttpMethod.Get)
        {
            return new HttpResponseMessage(HttpStatusCode.OK);
        }

        if (SimulatedDelay > TimeSpan.Zero)
        {
            await Task.Delay(SimulatedDelay, cancellationToken);
        }

        if (ForcedPaymentStatusCode is { } forcedStatus)
        {
            return new HttpResponseMessage(forcedStatus)
            {
                Content = new StringContent("""{"error_message":"Forced bank response"}""", Encoding.UTF8, "application/json")
            };
        }

        if (request.Method != HttpMethod.Post || request.RequestUri?.AbsolutePath != "/payments" || body is null)
        {
            return new HttpResponseMessage(HttpStatusCode.BadRequest);
        }

        using var document = JsonDocument.Parse(body);
        var root = document.RootElement;

        if (!root.TryGetProperty("card_number", out var cardNumberElement)
            || !root.TryGetProperty("expiry_date", out _)
            || !root.TryGetProperty("currency", out _)
            || !root.TryGetProperty("amount", out _)
            || !root.TryGetProperty("cvv", out _))
        {
            return new HttpResponseMessage(HttpStatusCode.BadRequest)
            {
                Content = new StringContent(
                    """{"error_message":"Not all required properties were sent in the request"}""",
                    Encoding.UTF8,
                    "application/json")
            };
        }

        var cardNumber = cardNumberElement.GetString() ?? string.Empty;
        var lastDigit = cardNumber.Length > 0 ? cardNumber[^1] : '0';

        if (lastDigit == '0')
        {
            return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)
            {
                Content = new StringContent("{}", Encoding.UTF8, "application/json")
            };
        }

        var isAuthorized = (lastDigit - '0') % 2 == 1;
        var responseJson = isAuthorized
            ? $"{{\"authorized\":true,\"authorization_code\":\"{Guid.NewGuid()}\"}}"
            : """{"authorized":false,"authorization_code":""}""";

        return new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(responseJson, Encoding.UTF8, "application/json")
        };
    }
}
