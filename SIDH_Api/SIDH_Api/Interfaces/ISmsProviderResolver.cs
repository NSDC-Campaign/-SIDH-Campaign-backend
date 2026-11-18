using SIDH_Api.Entities;

namespace SIDH_Api.Interfaces
{
    /// <summary>Selected provider plus the configuration row it was resolved from.</summary>
    public sealed record ResolvedSmsProvider(ISmsProvider Provider, CommunicationProvider? Configuration);

    /// <summary>
    /// Picks the SMS provider to use for a send, based on the active
    /// CommunicationProviders row (optionally a specific one by id).
    /// </summary>
    public interface ISmsProviderResolver
    {
        Task<ResolvedSmsProvider> ResolveAsync(int? providerId = null, CancellationToken cancellationToken = default);
    }
}
