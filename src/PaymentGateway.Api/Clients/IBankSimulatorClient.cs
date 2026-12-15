using PaymentGateway.Api.Models.BankSimulator;

namespace PaymentGateway.Api.Clients;

/// <summary>
/// Client abstraction for communicating with the acquiring bank simulator.
/// </summary>
public interface IBankSimulatorClient
{
    /// <summary>
    /// Submits a payment authorization request to the acquiring bank simulator.
    /// </summary>
    /// <param name="request">The bank simulator request payload.</param>
    /// <param name="cancellationToken">A token to cancel the HTTP request.</param>
    /// <returns>The bank authorization response.</returns>
    /// <exception cref="BankSimulatorUnavailableException">Thrown when the acquiring bank is unavailable or returns an unexpected error.</exception>
    Task<BankSimulatorResponse> ProcessPaymentAsync(
        BankSimulatorRequest request,
        CancellationToken cancellationToken = default);
}
