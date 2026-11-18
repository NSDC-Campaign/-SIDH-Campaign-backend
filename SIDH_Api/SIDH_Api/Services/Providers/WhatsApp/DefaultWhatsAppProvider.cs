using SIDH_Api.Entities;
using SIDH_Api.Helpers;
using SIDH_Api.Interfaces;

namespace SIDH_Api.Services.Providers.WhatsApp
{
    /// <summary>
    /// Fallback WhatsApp provider used when no vendor-specific implementation
    /// matches the active configuration. It simulates the Meta Cloud API (accepts
    /// template messages, reports delivery, and returns a fixed approved-template
    /// catalogue) so the pipeline is fully exercisable without a live account.
    /// Replace/extend by adding another <see cref="IWhatsAppProvider"/> whose
    /// <see cref="Name"/> matches the CommunicationProvider row.
    /// </summary>
    public class DefaultWhatsAppProvider : IWhatsAppProvider
    {
        public const string ProviderName = "Default";

        private static readonly IReadOnlyList<WhatsAppTemplateInfo> Templates = new List<WhatsAppTemplateInfo>
        {
            new() { Name = "welcome_message", LanguageCode = "en", Category = "MARKETING", Body = "Hi {{1}}, welcome to SIDH!", ParameterCount = 1 },
            new() { Name = "otp_verification", LanguageCode = "en", Category = "AUTHENTICATION", Body = "Your verification code is {{1}}.", ParameterCount = 1 },
            new() { Name = "order_confirmation", LanguageCode = "en", Category = "UTILITY", Body = "Hi {{1}}, your order {{2}} is confirmed.", ParameterCount = 2 },
            new() { Name = "appointment_reminder", LanguageCode = "en", Category = "UTILITY", Body = "Reminder: your appointment is on {{1}} at {{2}}.", ParameterCount = 2 },
            new() { Name = "payment_reminder", LanguageCode = "en", Category = "UTILITY", Body = "Hi {{1}}, a payment of {{2}} is due on {{3}}.", ParameterCount = 3 },
        };

        private readonly ILogger<DefaultWhatsAppProvider> _logger;

        public DefaultWhatsAppProvider(ILogger<DefaultWhatsAppProvider> logger)
        {
            _logger = logger;
        }

        public string Name => ProviderName;

        public Task<WhatsAppProviderResult> SendAsync(
            WhatsAppProviderMessage message,
            CommunicationProvider? configuration,
            CancellationToken cancellationToken = default)
        {
            // Real implementation: POST the template payload to configuration.BaseUrl
            // (Meta graph endpoint) using configuration.ApiKey as the bearer token.
            string messageId = $"wamid.{Guid.NewGuid():N}";
            // Only the number of parameters is logged. The rendered values carry
            // candidate details and must not be written to log files.
            _logger.LogInformation(
                "Simulated WhatsApp send (template {Template}, ref {ReferenceId}) via {Provider}; message id {MessageId}; {ParameterCount} parameter(s).",
                message.TemplateName, message.ReferenceId, configuration?.ProviderName ?? Name, messageId, message.Parameters.Count);

            return Task.FromResult(WhatsAppProviderResult.Accepted(messageId));
        }

        public Task<WhatsAppProviderStatusResult> GetStatusAsync(
            string providerMessageId,
            CommunicationProvider? configuration,
            CancellationToken cancellationToken = default)
        {
            // Real implementation: reconcile against delivery webhooks / status API.
            return Task.FromResult(new WhatsAppProviderStatusResult
            {
                Status = WhatsAppStatus.Delivered,
                DeliveredDate = DateTime.UtcNow,
            });
        }

        public Task<IReadOnlyList<WhatsAppTemplateInfo>> GetTemplatesAsync(
            CommunicationProvider? configuration,
            CancellationToken cancellationToken = default)
        {
            // Real implementation: GET the message_templates resource for the WABA.
            return Task.FromResult(Templates);
        }

        public Task<WhatsAppTemplateCreateResult> CreateTemplateAsync(
            WhatsAppTemplateDraft draft,
            CommunicationProvider? configuration,
            CancellationToken cancellationToken = default)
        {
            // Real implementation: POST the template definition to the provider and
            // track the returned review status. The simulator accepts it as pending.
            _logger.LogInformation(
                "Simulated WhatsApp template creation ({Template}, {Language}) via {Provider}.",
                draft.Name, draft.LanguageCode, configuration?.ProviderName ?? Name);

            return Task.FromResult(WhatsAppTemplateCreateResult.Accepted(
                draft.Name, templateId: Guid.NewGuid().ToString("N"), status: "PENDING"));
        }
    }
}
