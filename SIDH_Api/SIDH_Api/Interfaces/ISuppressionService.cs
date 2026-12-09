using SIDH_Api.DTOs;
using SIDH_Api.DTOs.Common;
using SIDH_Api.DTOs.Suppressions;

namespace SIDH_Api.Interfaces
{
    /// <summary>
    /// The do-not-contact list. Every path that picks people to contact asks this service first; a
    /// person on the list for a channel (or for All) is skipped and counted, never contacted.
    /// </summary>
    public interface ISuppressionService
    {
        /// <summary>Reference IDs that must not be contacted on <paramref name="channel"/> (that channel or All). Case-insensitive.</summary>
        Task<HashSet<string>> GetSuppressedAsync(string channel, CancellationToken cancellationToken = default);

        Task<bool> IsSuppressedAsync(string? referenceId, string channel, CancellationToken cancellationToken = default);

        /// <summary>Staff records a request. Idempotent: an existing active row for the same person and channel is returned.</summary>
        Task<ServiceResult<SuppressionResponse>> AddAsync(AddSuppressionRequest request, int userId, CancellationToken cancellationToken = default);

        /// <summary>The person asked, through their own form link: all channels, no staff user.</summary>
        Task<ServiceResult<SuppressionResponse>> AddFromCandidateAsync(string referenceId, CancellationToken cancellationToken = default);

        /// <summary>The person replied STOP (or another opt-out word) on WhatsApp: WhatsApp only, no staff user.</summary>
        Task<ServiceResult<SuppressionResponse>> AddFromWhatsAppReplyAsync(string referenceId, CancellationToken cancellationToken = default);

        Task<ServiceResult<string>> RemoveAsync(long suppressionId, RemoveSuppressionRequest request, int userId, CancellationToken cancellationToken = default);

        Task<ServiceResult<PagedResult<SuppressionResponse>>> ListAsync(SuppressionQueryParameters query, CancellationToken cancellationToken = default);
    }
}
