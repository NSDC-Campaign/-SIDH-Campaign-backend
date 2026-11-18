using SIDH_Api.DTOs;
using SIDH_Api.DTOs.Common;
using SIDH_Api.DTOs.Sms;
using SIDH_Api.DTOs.Webhooks;

namespace SIDH_Api.Interfaces
{
    public interface ISmsService
    {
        Task<ServiceResult<SmsLogResponse>> SendAsync(SendSmsRequest request, int userId, CancellationToken cancellationToken = default);

        Task<ServiceResult<SmsBulkSendResult>> SendBulkAsync(SendBulkSmsRequest request, int userId, CancellationToken cancellationToken = default);

        Task<ServiceResult<PagedResult<SmsLogResponse>>> GetLogsAsync(SmsLogQueryParameters parameters, CancellationToken cancellationToken = default);

        Task<ServiceResult<SmsStatusResponse>> GetStatusAsync(long smsLogId, CancellationToken cancellationToken = default);

        Task<ServiceResult<SmsLogResponse>> RetryAsync(long smsLogId, int userId, CancellationToken cancellationToken = default);

        Task<ServiceResult<SmsDeliveryReportResponse>> GetDeliveryReportAsync(
            int? campaignId,
            DateTime? fromDate,
            DateTime? toDate,
            CancellationToken cancellationToken = default);

        /// <summary>
        /// Applies gateway delivery-report updates (from a provider webhook) to the
        /// matching SMS logs and their recipients. Returns the number applied.
        /// </summary>
        Task<int> ApplyDeliveryReportsAsync(
            IReadOnlyList<DeliveryReportUpdate> updates, CancellationToken cancellationToken = default);
    }
}
