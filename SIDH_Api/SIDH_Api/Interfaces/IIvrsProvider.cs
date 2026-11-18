using SIDH_Api.Entities;
using SIDH_Api.Services.Providers.Ivrs;

namespace SIDH_Api.Interfaces
{
    /// <summary>
    /// Abstraction over an IVRS/voice gateway (MSG91 Voice, Exotel, Plivo, …).
    /// Register one implementation per provider; the resolver selects the active
    /// one from CommunicationProviders by <see cref="Name"/>.
    /// </summary>
    public interface IIvrsProvider
    {
        /// <summary>Unique key, matched against CommunicationProvider.ProviderName.</summary>
        string Name { get; }

        Task<IvrsProviderResult> InitiateCallAsync(
            IvrsProviderCall call,
            CommunicationProvider? configuration,
            CancellationToken cancellationToken = default);

        Task<IvrsProviderStatusResult> GetStatusAsync(
            string callId,
            CommunicationProvider? configuration,
            CancellationToken cancellationToken = default);
    }
}
