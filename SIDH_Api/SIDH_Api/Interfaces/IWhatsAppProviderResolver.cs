using SIDH_Api.Entities;

namespace SIDH_Api.Interfaces
{
    /// <summary>Selected provider plus the configuration row it was resolved from.</summary>
    public sealed record ResolvedWhatsAppProvider(IWhatsAppProvider Provider, CommunicationProvider? Configuration);

    /// <summary>
    /// Picks the WhatsApp provider to use, based on the active CommunicationProviders
    /// row (optionally a specific one by id).
    /// </summary>
    public interface IWhatsAppProviderResolver
    {
        Task<ResolvedWhatsAppProvider> ResolveAsync(int? providerId = null, CancellationToken cancellationToken = default);
    }
}
