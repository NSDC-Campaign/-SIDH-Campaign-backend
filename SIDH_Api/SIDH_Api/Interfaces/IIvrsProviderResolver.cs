using SIDH_Api.Entities;

namespace SIDH_Api.Interfaces
{
    /// <summary>Selected provider plus the configuration row it was resolved from.</summary>
    public sealed record ResolvedIvrsProvider(IIvrsProvider Provider, CommunicationProvider? Configuration);

    /// <summary>
    /// Picks the IVRS provider to use, based on the active CommunicationProviders
    /// row (optionally a specific one by id).
    /// </summary>
    public interface IIvrsProviderResolver
    {
        Task<ResolvedIvrsProvider> ResolveAsync(int? providerId = null, CancellationToken cancellationToken = default);
    }
}
