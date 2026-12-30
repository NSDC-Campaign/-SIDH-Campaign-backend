using SIDH_Api.Entities;
using SIDH_Api.Services.Providers.WhatsApp;

namespace SIDH_Api.Interfaces
{
    /// <summary>
    /// Abstraction over a WhatsApp Business gateway (Tata Tele, Meta Cloud API,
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

        /// <summary>
        /// Whether <paramref name="templateName"/> is approved in <paramref name="languageCode"/> (our language code, as
        /// in the States table). Providers that cannot check keep this default, and runs then go ahead unchecked.
        /// </summary>
        Task<WhatsAppTemplateCheck> CheckTemplateAsync(
            string templateName,
            string languageCode,
            CommunicationProvider? configuration,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(WhatsAppTemplateCheck.NotChecked);

        /// <summary>Submits a new template to the provider for approval.</summary>
        Task<WhatsAppTemplateCreateResult> CreateTemplateAsync(
            WhatsAppTemplateDraft draft,
            CommunicationProvider? configuration,
            CancellationToken cancellationToken = default);
    }
}
