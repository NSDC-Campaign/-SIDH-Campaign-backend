using SIDH_Api.DTOs;
using SIDH_Api.DTOs.Campaigns;

namespace SIDH_Api.Interfaces
{
    /// <summary>Reference to a persisted recipient — carries no candidate PII.</summary>
    public sealed record RecipientHandle(long CampaignRecipientId, string ReferenceId, string Token);

    /// <summary>
    /// Owns the CampaignRecipient lifecycle that the channel senders drive:
    /// create-before-send (with a secure token), delivery-status updates, and the
    /// candidate's form-submitted callback.
    /// </summary>
    public interface ICampaignRecipientService
    {
        /// <summary>
        /// Ensures a recipient exists for (campaign, reference) BEFORE a message is
        /// sent, generating a secure token. Reuses an existing recipient for the same
        /// reference (no duplication); generates a reference when none is supplied.
        /// </summary>
        Task<RecipientHandle> EnsureRecipientAsync(
            int campaignId, string? referenceId, int userId,
            string? language = null, CancellationToken cancellationToken = default);

        /// <summary>
        /// The same for many people at once (a dialer push of thousands): one lookup of who already has a row, one insert
        /// for the rest, one audit entry with the count. Returns how many rows were created.
        /// <paramref name="languages"/> (reference ID to language code) sets each person's language, new row or existing,
        /// so their form opens in it.
        /// </summary>
        Task<int> EnsureRecipientsAsync(
            int campaignId, IReadOnlyCollection<string> referenceIds, int userId,
            IReadOnlyDictionary<string, string>? languages = null, CancellationToken cancellationToken = default);

        /// <summary>Updates a recipient's delivery status / sent / delivered timestamps after a send.</summary>
        Task UpdateDeliveryAsync(
            int campaignId, string referenceId, string? status,
            DateTime? sentDate, DateTime? deliveredDate, CancellationToken cancellationToken = default);

        /// <summary>Marks the recipient identified by the secure token as having submitted the form.</summary>
        Task<ServiceResult<CampaignRecipientResponse>> MarkFormSubmittedAsync(
            string token, CancellationToken cancellationToken = default);
    }
}
