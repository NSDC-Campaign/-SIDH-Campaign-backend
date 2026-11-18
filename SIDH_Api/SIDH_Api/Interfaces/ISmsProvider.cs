using SIDH_Api.Entities;
using SIDH_Api.Services.Providers.Sms;

namespace SIDH_Api.Interfaces
{
    /// <summary>
    /// Abstraction over an SMS gateway. Register one implementation per provider
    /// (MSG91, Kaleyra, a local aggregator, …); the resolver selects the active
    /// one from the CommunicationProviders configuration by <see cref="Name"/>.
    /// </summary>
    public interface ISmsProvider
    {
        /// <summary>Unique key, matched against CommunicationProvider.ProviderName.</summary>
        string Name { get; }

        Task<SmsProviderResult> SendAsync(
            SmsProviderMessage message,
            CommunicationProvider? configuration,
            CancellationToken cancellationToken = default);

        Task<SmsProviderStatusResult> GetStatusAsync(
            string providerMessageId,
            CommunicationProvider? configuration,
            CancellationToken cancellationToken = default);

        /// <summary>Registers a new SMS/DLT template with the provider and returns its id.</summary>
        Task<SmsProviderTemplateResult> CreateTemplateAsync(
            SmsProviderTemplateDraft draft,
            CommunicationProvider? configuration,
            CancellationToken cancellationToken = default);
    }
}
