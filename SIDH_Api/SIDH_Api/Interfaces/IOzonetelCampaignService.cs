using SIDH_Api.DTOs;
using SIDH_Api.DTOs.Campaigns;
using SIDH_Api.DTOs.Webhooks;

namespace SIDH_Api.Interfaces
{
    /// <summary>
    /// Prepares a campaign's candidate data and pushes it to the client's Ozonetel
    /// outbound campaign, which then runs the actual communication (SMS / WhatsApp /
    /// IVRS / agent calling). Candidate numbers are resolved live from SIDH and are
    /// never stored here.
    /// </summary>
    public interface IOzonetelCampaignService
    {
        /// <summary>
        /// Resolves the campaign's candidates (target states, optionally narrowed to a
        /// manual selection), generates each one's personalized form URLs, and uploads
        /// them to Ozonetel in throttled batches.
        /// </summary>
        Task<ServiceResult<OzonetelPushResult>> PushAsync(
            int campaignId, OzonetelPushRequest request, int userId, CancellationToken cancellationToken = default);

        /// <summary>
        /// Resolves what a push would send, without sending anything: the candidates
        /// included by default, and those held back because they never submitted an
        /// earlier campaign's form. Uses the same targeting rules as the push itself.
        /// </summary>
        Task<ServiceResult<CampaignPushPreview>> GetPushPreviewAsync(
            int campaignId, OzonetelPushRequest request, CancellationToken cancellationToken = default);

        /// <summary>Upload history for a campaign, newest first.</summary>
        Task<ServiceResult<IReadOnlyList<OzonetelUploadResponse>>> GetUploadsAsync(
            int campaignId, CancellationToken cancellationToken = default);

        /// <summary>Applies Ozonetel's asynchronous upload-result callback to the matching upload row.</summary>
        Task<int> ApplyUploadCallbackAsync(
            OzonetelUploadCallback callback, CancellationToken cancellationToken = default);
    }
}
