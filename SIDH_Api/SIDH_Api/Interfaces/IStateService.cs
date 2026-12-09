using SIDH_Api.DTOs;
using SIDH_Api.DTOs.SmsTemplates;

namespace SIDH_Api.Interfaces
{
    public interface IStateService
    {
        Task<ServiceResult<IReadOnlyList<StateDto>>> GetStatesAsync(CancellationToken cancellationToken = default);

        /// <summary>The languages a campaign can target (the Languages table), each with the states that speak it.</summary>
        Task<ServiceResult<IReadOnlyList<LanguageDto>>> GetLanguagesAsync(CancellationToken cancellationToken = default);

        /// <summary>Map of StateName → LanguageCode (case-insensitive) for active states.</summary>
        Task<IReadOnlyDictionary<string, string?>> GetStateLanguageMapAsync(CancellationToken cancellationToken = default);

        /// <summary>
        /// Map of StateName → StateId (case-insensitive) for active states. SIDH
        /// reports a candidate's state as a name; this translates it once at the
        /// boundary so all matching/storage happens on the id — the unique key.
        /// </summary>
        Task<IReadOnlyDictionary<string, int>> GetStateIdMapAsync(CancellationToken cancellationToken = default);
    }
}
