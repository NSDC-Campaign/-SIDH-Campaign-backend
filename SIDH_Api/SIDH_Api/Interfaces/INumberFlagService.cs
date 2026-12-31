using SIDH_Api.DTOs;
using SIDH_Api.DTOs.Common;
using SIDH_Api.DTOs.NumberFlags;
using SIDH_Api.Services.Exports;

namespace SIDH_Api.Interfaces
{
    /// <summary>
    /// Candidates whose number is known to be wrong. Every path that picks people to contact asks this service, next to
    /// the do-not-contact list: a flagged candidate is left out on the channels the flag covers, so their form link never
    /// reaches whoever the number now belongs to. Flags are raised by an agent's disposition on a dialer call and cleared
    /// by staff with a note, or by a later call the agent marks as answered.
    /// </summary>
    public interface INumberFlagService
    {
        /// <summary>Reference ID → the active flag that stops contact on <paramref name="channel"/> (that channel or All). Case-insensitive.</summary>
        Task<Dictionary<string, NumberFlagInfo>> GetFlaggedAsync(string channel, CancellationToken cancellationToken = default);

        Task<bool> IsFlaggedAsync(string? referenceId, string channel, CancellationToken cancellationToken = default);

        /// <summary>Applies what an agent's disposition says about the number: raise a flag, clear one, or nothing.</summary>
        Task<NumberFlagChange> ApplyDispositionAsync(
            string referenceId, int campaignId, string? callId, string? agent, string? disposition, CancellationToken cancellationToken = default);

        Task<ServiceResult<PagedResult<NumberFlagResponse>>> ListAsync(NumberFlagQueryParameters query, CancellationToken cancellationToken = default);

        /// <summary>The flags matching the same filters (not paged), ready to be written as an Excel file for SIDH. Reference IDs and states only.</summary>
        Task<ServiceResult<ExportPlan>> PlanExportAsync(NumberFlagQueryParameters query, CancellationToken cancellationToken = default);

        Task<ServiceResult<string>> ClearAsync(long numberFlagId, ClearNumberFlagRequest request, int userId, CancellationToken cancellationToken = default);
    }
}
