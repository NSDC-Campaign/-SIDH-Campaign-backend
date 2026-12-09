using Microsoft.EntityFrameworkCore;
using SIDH_Api.Entities;
using SIDH_Api.Integrations.Sidh;
using SIDH_Api.Interfaces;

namespace SIDH_Api.Helpers
{
    /// <summary>
    /// Who a campaign targets: its target states and its target languages. Each is optional (none = no limit); with
    /// both, a candidate must match both. A candidate's language is <see cref="CandidateLanguage.Resolve"/>.
    /// </summary>
    public sealed class CampaignTargeting
    {
        public CampaignTargeting(
            IEnumerable<int> stateIds,
            IEnumerable<string> languages,
            IReadOnlyDictionary<string, int> stateIdByName,
            IReadOnlyDictionary<string, string?> stateLanguages)
        {
            StateIds = stateIds.ToHashSet();
            Languages = languages.Where(l => !string.IsNullOrWhiteSpace(l)).Select(l => l.Trim())
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            StateIdByName = stateIdByName;
            StateLanguages = stateLanguages;
        }

        public HashSet<int> StateIds { get; }

        public HashSet<string> Languages { get; }

        public IReadOnlyDictionary<string, int> StateIdByName { get; }

        public IReadOnlyDictionary<string, string?> StateLanguages { get; }

        public bool Matches(SidhCandidate candidate) => InStates(candidate) && SpeaksTarget(candidate);

        /// <summary>In one of the target states (by id, or by name when the source gives no id).</summary>
        public bool InStates(SidhCandidate candidate) =>
            StateIds.Count == 0
            || (candidate.StateId is int direct && StateIds.Contains(direct))
            || (candidate.StateId is null
                && candidate.State is not null
                && StateIdByName.TryGetValue(candidate.State.Trim(), out int id)
                && StateIds.Contains(id));

        /// <summary>Their language is one of the target languages.</summary>
        public bool SpeaksTarget(SidhCandidate candidate) =>
            Languages.Count == 0 || Languages.Contains(LanguageOf(candidate));

        public string LanguageOf(SidhCandidate candidate) => CandidateLanguage.Resolve(candidate, StateLanguages);

        public static async Task<CampaignTargeting> LoadAsync(
            SidhContext db, IStateService states, int campaignId, CancellationToken cancellationToken)
        {
            List<int> stateIds = await db.CampaignStates.AsNoTracking()
                .Where(cs => cs.CampaignId == campaignId)
                .Select(cs => cs.StateId)
                .ToListAsync(cancellationToken);
            List<string> languages = await db.CampaignLanguages.AsNoTracking()
                .Where(cl => cl.CampaignId == campaignId)
                .Select(cl => cl.LanguageCode)
                .ToListAsync(cancellationToken);

            return new CampaignTargeting(
                stateIds,
                languages,
                await states.GetStateIdMapAsync(cancellationToken),
                await states.GetStateLanguageMapAsync(cancellationToken));
        }
    }
}
