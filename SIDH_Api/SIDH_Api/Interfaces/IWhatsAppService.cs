using SIDH_Api.DTOs;
using SIDH_Api.DTOs.Common;
using SIDH_Api.DTOs.WhatsApp;
using SIDH_Api.DTOs.Webhooks;

namespace SIDH_Api.Interfaces
{
    public interface IWhatsAppService
    {
        Task<ServiceResult<WhatsAppMessageResponse>> SendAsync(
            SendWhatsAppMessageRequest request, int userId, CancellationToken cancellationToken = default);

        Task<ServiceResult<PagedResult<WhatsAppMessageResponse>>> GetLogsAsync(
            WhatsAppLogQueryParameters parameters, CancellationToken cancellationToken = default);

        Task<ServiceResult<WhatsAppStatusResponse>> GetStatusAsync(
            long whatsAppLogId, CancellationToken cancellationToken = default);

        Task<ServiceResult<WhatsAppDeliveryReportResponse>> GetDeliveryReportAsync(
            int? campaignId, DateTime? fromDate, DateTime? toDate, CancellationToken cancellationToken = default);

        Task<ServiceResult<WhatsAppMessageResponse>> RetryAsync(
            long whatsAppLogId, int userId, CancellationToken cancellationToken = default);

        Task<ServiceResult<RetryFailedWhatsAppResponse>> RetryFailedAsync(
            RetryFailedWhatsAppRequest request, int userId, CancellationToken cancellationToken = default);

        Task<ServiceResult<IReadOnlyList<WhatsAppTemplateResponse>>> GetTemplatesAsync(
            int? providerId, CancellationToken cancellationToken = default);

        Task<ServiceResult<WhatsAppTemplateCreateResponse>> CreateTemplateAsync(
            CreateWhatsAppTemplateRequest request, int userId, CancellationToken cancellationToken = default);

        /// <summary>
        /// Applies gateway delivery-report updates (from a provider webhook) to the
        /// matching WhatsApp logs and their recipients. Returns the number applied.
        /// </summary>
        Task<int> ApplyDeliveryReportsAsync(
            IReadOnlyList<DeliveryReportUpdate> updates, CancellationToken cancellationToken = default);

        /// <summary>
        /// Asks the active provider which of <paramref name="languages"/> the template is approved in. One call per
        /// language; used once before a campaign run.
        /// </summary>
        Task<WhatsAppTemplateLanguages> CheckTemplateLanguagesAsync(
            string templateName, IReadOnlyCollection<string> languages, int? providerId,
            CancellationToken cancellationToken = default);

        /// <summary>
        /// Puts the candidates who replied with an opt-out word (STOP) on the WhatsApp do-not-contact list. A reply is
        /// matched to the message it answers when it quotes one, otherwise by the sender's number among candidates this
        /// app has sent WhatsApp to. Returns the number of people added.
        /// </summary>
        Task<int> ApplyOptOutRepliesAsync(
            IReadOnlyList<Services.Providers.WhatsApp.WhatsAppInboundReply> optOutReplies,
            CancellationToken cancellationToken = default);
    }
}
