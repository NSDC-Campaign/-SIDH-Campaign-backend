using SIDH_Api.Entities;
using SIDH_Api.Helpers;
using SIDH_Api.Interfaces;

namespace SIDH_Api.Services.Providers.Sms
{
    /// <summary>
    /// Fallback SMS provider used when no vendor-specific implementation matches
    /// the active configuration. It simulates a gateway (accepts the message and
    /// reports eventual delivery) so the pipeline is fully exercisable without a
    /// live account. Replace/extend by adding another <see cref="ISmsProvider"/>
    /// whose <see cref="Name"/> matches the CommunicationProvider row and POSTing
    /// to <c>configuration.BaseUrl</c> with its credentials.
    ///
    /// It takes files as Tata Tele does, so a campaign's file send can be tried in full without a real SMS.
    /// </summary>
    public class DefaultSmsProvider : IBulkSmsProvider
    {
        public const string ProviderName = "Default";

        private readonly ILogger<DefaultSmsProvider> _logger;

        public DefaultSmsProvider(ILogger<DefaultSmsProvider> logger)
        {
            _logger = logger;
        }

        public string Name => ProviderName;

        public int PeoplePerFile => new TataBulkSmsSettings().EffectivePeoplePerFile;

        public int SmallStatePeople => new TataBulkSmsSettings().EffectiveSmallStatePeople;

        public long MaxFileBytes => new TataBulkSmsSettings().EffectiveMaxFileBytes;

        public TimeSpan UploadTimeout => TimeSpan.FromMinutes(1);

        public string? SetupProblem => null;

        public Task<(BulkSmsTemplate? Template, string? Error)> CheckTemplateAsync(
            BulkSmsTemplate template, CancellationToken cancellationToken = default) =>
            Task.FromResult<(BulkSmsTemplate?, string?)>((template, null));

        public Task<BulkSmsResult> SendFileAsync(
            BulkSmsTemplate template, byte[] file, string fileName, CancellationToken cancellationToken = default)
        {
            string id = $"simulated-{Guid.NewGuid()}";
            _logger.LogInformation("Simulated SMS file {File} ({Kb} KB) accepted as {CampaignId}; nobody was sent anything.",
                fileName, file.Length / 1024, id);
            return Task.FromResult(new BulkSmsResult(BulkSmsOutcome.Accepted, id));
        }

        public Task<SmsProviderResult> SendAsync(
            SmsProviderMessage message,
            CommunicationProvider? configuration,
            CancellationToken cancellationToken = default)
        {
            // Real implementation: HTTP POST to configuration.BaseUrl using
            // configuration.ApiKey / configuration.ApiSecret, then map the vendor
            // response to SmsProviderResult.
            string messageId = Guid.NewGuid().ToString("N");

            // Simulator only. The recipient is masked to its last four digits and the
            // rendered body (which carries the candidate's unique form link) is not
            // written to the log at all — only its length, enough to see that a
            // message was produced. Log files must not hold contact details or a
            // working link.
            _logger.LogInformation(
                "Simulated SMS to {Mobile} (ref {ReferenceId}) via {Provider}; id {MessageId}; body {BodyLength} characters.",
                PiiMasking.MaskPhone(message.MobileNumber), message.ReferenceId,
                configuration?.ProviderName ?? Name, messageId, message.Message?.Length ?? 0);

            return Task.FromResult(SmsProviderResult.Accepted(messageId));
        }

        public Task<SmsProviderStatusResult> GetStatusAsync(
            string providerMessageId,
            CommunicationProvider? configuration,
            CancellationToken cancellationToken = default)
        {
            // Real implementation: query the vendor's delivery-report API by id.
            return Task.FromResult(new SmsProviderStatusResult
            {
                Status = SmsStatus.Delivered,
                DeliveredDate = DateTime.UtcNow,
            });
        }

        public Task<SmsProviderTemplateResult> CreateTemplateAsync(
            SmsProviderTemplateDraft draft,
            CommunicationProvider? configuration,
            CancellationToken cancellationToken = default)
        {
            // Real implementation: POST the DLT template content to the vendor's
            // add-template API and capture the returned template id. The simulator
            // returns a synthetic id so the pipeline is exercisable without a live account.
            string templateId = Guid.NewGuid().ToString("N");
            _logger.LogInformation(
                "Simulated SMS template registration ({Template}) via provider {Provider}; template id {TemplateId}.",
                draft.Name, configuration?.ProviderName ?? Name, templateId);

            return Task.FromResult(SmsProviderTemplateResult.Accepted(templateId, "APPROVED"));
        }
    }
}
