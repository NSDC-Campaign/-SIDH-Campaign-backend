using SIDH_Api.Entities;
using SIDH_Api.Services.Providers.WhatsApp;

namespace SIDH_Api.Interfaces
{
    /// <summary>
    /// Abstraction over a WhatsApp Business gateway (MSG91, Meta Cloud API,
    /// Gupshup, …). Register one implementation per provider; the resolver selects
    /// the active one from CommunicationProviders by <see cref="Name"/>.
    /// </summary>
    public interface IWhatsAppProvider
    {
        /// <summary>Unique key, matched against CommunicationProvider.ProviderName.</summary>
        string Name { get; }

        Task<WhatsAppProviderResult> SendAsync(
            WhatsAppProviderMessage message,
            CommunicationProvider? configuration,
            CancellationToken cancellationToken = default);

        Task<WhatsAppProviderStatusResult> GetStatusAsync(
            string providerMessageId,
            CommunicationProvider? configuration,
            CancellationToken cancellationToken = default);

        /// <summary>Approved templates available on the provider account.</summary>
        Task<IReadOnlyList<WhatsAppTemplateInfo>> GetTemplatesAsync(
            CommunicationProvider? configuration,
            CancellationToken cancellationToken = default);

        /// <summary>Submits a new template to the provider for approval.</summary>
        Task<WhatsAppTemplateCreateResult> CreateTemplateAsync(
            WhatsAppTemplateDraft draft,
            CommunicationProvider? configuration,
            CancellationToken cancellationToken = default);
    }
}
