using SIDH_Api.DTOs;
using SIDH_Api.DTOs.Campaigns;

namespace SIDH_Api.Interfaces
{
    /// <summary>
    /// Prepares an agent-assisted campaign's candidate data and pushes it to the outbound dialer (Tata Smartflo), whose
    /// agents then call the candidates. Candidate numbers are resolved live from SIDH and are never stored here.
    /// </summary>
    public interface IDialerPushService
    {
        /// <summary>
        /// Resolves the campaign's candidates (target states, optionally narrowed to a
        /// manual selection), generates each one's personalized form URLs, and uploads
        /// them to the dialer in throttled batches.
        /// </summary>
        Task<ServiceResult<DialerPushResult>> PushAsync(
            int campaignId, DialerPushRequest request, int userId, CancellationToken cancellationToken = default);

        /// <summary>
        /// Resolves what a push would send, without sending anything: the candidates
        /// included by default, and those held back because they never submitted an
        /// earlier campaign's form. Uses the same targeting rules as the push itself.
        /// </summary>
        Task<ServiceResult<CampaignPushPreview>> GetPushPreviewAsync(
            int campaignId, DialerPushRequest request, CancellationToken cancellationToken = default);

        /// <summary>Upload history for a campaign, newest first.</summary>
        Task<ServiceResult<IReadOnlyList<DialerUploadResponse>>> GetUploadsAsync(
            int campaignId, CancellationToken cancellationToken = default);
    }
}
