using SIDH_Api.DTOs;
using SIDH_Api.DTOs.Campaigns;

namespace SIDH_Api.Interfaces
{
    /// <summary>
    /// Background sending of a campaign: Start records a run and returns at once; the worker (CampaignRunWorker) then
    /// sends to the whole audience in batches. SMS only for now.
    /// </summary>
    public interface ICampaignRunService
    {
        Task<ServiceResult<CampaignRunResponse>> StartAsync(
            int campaignId, ExecuteCampaignRequest request, int userId, CancellationToken cancellationToken = default);

        /// <summary>How many people the same request would send to in each language. Sends nothing.</summary>
        Task<ServiceResult<CampaignSmsCountResponse>> CountAsync(
            int campaignId, ExecuteCampaignRequest request, CancellationToken cancellationToken = default);

        /// <summary>The campaign's newest run, or null data when it has none.</summary>
        Task<ServiceResult<CampaignRunResponse?>> GetCurrentAsync(int campaignId, CancellationToken cancellationToken = default);

        Task<ServiceResult<CampaignRunResponse>> PauseAsync(int campaignId, int runId, int userId, CancellationToken cancellationToken = default);

        Task<ServiceResult<CampaignRunResponse>> ResumeAsync(int campaignId, int runId, int userId, CancellationToken cancellationToken = default);

        Task<ServiceResult<CampaignRunResponse>> StopAsync(int campaignId, int runId, int userId, CancellationToken cancellationToken = default);

        /// <summary>Takes a running run no other server holds, for <paramref name="owner"/>. Null when there is none.</summary>
        Task<int?> ClaimNextAsync(string owner, IReadOnlyCollection<int> skip, CancellationToken cancellationToken = default);

        /// <summary>Sends the claimed run until it is done, paused, stopped or halted, or the server shuts down.</summary>
        Task ProcessAsync(int runId, string owner, CancellationToken stoppingToken);
    }
}
