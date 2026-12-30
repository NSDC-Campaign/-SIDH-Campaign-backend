using SIDH_Api.DTOs;
using SIDH_Api.DTOs.Campaigns;

namespace SIDH_Api.Interfaces
{
    public interface ICampaignExecutionService
    {
        /// <summary>
        /// Executes a campaign: fetches every candidate from SIDH and dispatches via
        /// the campaign's channel (SMS / WhatsApp / IVRS), creating a recipient with a
        /// secure token for each. Candidate PII is used in memory only.
        /// </summary>
        Task<ServiceResult<CampaignExecutionResult>> ExecuteAsync(
            int campaignId, ExecuteCampaignRequest request, int userId, CancellationToken cancellationToken = default);
    }
}
