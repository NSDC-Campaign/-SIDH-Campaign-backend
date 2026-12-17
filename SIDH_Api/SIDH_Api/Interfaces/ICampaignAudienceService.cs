using SIDH_Api.DTOs;
using SIDH_Api.DTOs.Campaigns;
using SIDH_Api.DTOs.NumberFlags;
using SIDH_Api.Entities;
using SIDH_Api.Integrations.Sidh;

namespace SIDH_Api.Interfaces
{
    /// <summary>An earlier campaign whose form a candidate never submitted.</summary>
    public sealed record CampaignPendingInfo(int CampaignId, string CampaignName, DateTime? SentDate);

    /// <summary>
    /// A campaign's resolved audience: who it targets, who is held back and why,
    /// and — after the operator's opt-ins are applied — who actually gets contacted.
    /// Candidate details come live from SIDH and are used in memory only.
    /// </summary>
    public sealed class ResolvedAudience
    {
        /// <summary>
        /// The campaign's resolved audience: state-filtered, follow-up rule applied,
        /// after any manual narrowing. Equals Targets + the two held-back groups.
        /// </summary>
        public List<SidhCandidate> All { get; init; } = new();

        /// <summary>
        /// How many candidates SIDH holds in the campaign's target states, before
        /// any rule or manual narrowing. Reported so the summary can contrast the
        /// state population with the audience actually resolved from it.
        /// </summary>
        public int InStatesCount { get; init; }

        /// <summary>Reference id → the earlier campaign they never responded to.</summary>
        public Dictionary<string, CampaignPendingInfo> Pending { get; init; } = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// Reference id → when THIS campaign last contacted them. Held back from a
        /// second send unless the operator ticks them back in.
        /// </summary>
        public Dictionary<string, DateTime?> AlreadySent { get; init; } = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>Dropped outright: they already submitted this campaign's own form.</summary>
        public int RespondedHere { get; init; }

        /// <summary>Dropped outright: they asked not to be contacted on this channel (do-not-contact list).</summary>
        public int OptedOut { get; init; }

        /// <summary>
        /// Reference id → their wrong-number flag. Held back ahead of the other groups (their link would reach someone
        /// else) unless the operator ticks them back in.
        /// </summary>
        public Dictionary<string, NumberFlagInfo> WrongNumber { get; init; } = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>How a follow-up campaign's audience was arrived at; null for standalone campaigns.</summary>
        public CampaignSeriesSummary? Series { get; init; }

        /// <summary>
        /// Who gets contacted: <see cref="All"/> minus the held-back groups, plus
        /// whichever of those the operator opted back in.
        /// </summary>
        public List<SidhCandidate> Targets { get; init; } = new();

        /// <summary>Held back because an earlier campaign's form was never submitted.</summary>
        public int ExcludedPending { get; init; }

        /// <summary>Held back because this campaign already contacted them.</summary>
        public int ExcludedAlreadySent { get; init; }

        /// <summary>Held back because their number is flagged as wrong.</summary>
        public int ExcludedWrongNumber { get; init; }

        /// <summary>The people counted in <see cref="OptedOut"/> who are otherwise in this audience (for the skipped list).</summary>
        public List<SidhCandidate> OptedOutPeople { get; init; } = new();

        /// <summary>The people held back because they did not answer an earlier campaign.</summary>
        public List<SidhCandidate> HeldBackPending { get; init; } = new();

        /// <summary>The people held back because their number is flagged as wrong.</summary>
        public List<SidhCandidate> HeldBackWrongNumber { get; init; } = new();

        /// <summary>Everyone this audience leaves out on purpose, with the reason, for the campaign's Skipped list.</summary>
        public List<SkipEntry> SkippedEntries() =>
            OptedOutPeople.Select(c => new SkipEntry(c.ReferenceId, Helpers.SkipReason.OptedOut, null, c.StateId))
                .Concat(HeldBackWrongNumber.Select(c => new SkipEntry(c.ReferenceId, Helpers.SkipReason.WrongNumber, null, c.StateId)))
                .Concat(HeldBackPending.Select(c => new SkipEntry(c.ReferenceId, Helpers.SkipReason.HeldBack, null, c.StateId)))
                .ToList();

        /// <summary>
        /// Why nothing would be sent, when <see cref="Targets"/> is empty. The verb
        /// ("push" / "send") is the channel's own word for contacting someone.
        /// </summary>
        public string EmptyReason(string verb, string pastVerb)
        {
            if (ExcludedAlreadySent > 0)
            {
                return $"Nothing new to {verb} — all {ExcludedAlreadySent} matching candidate(s) were already {pastVerb} by this campaign. Tick the ones to send again if that is what you want.";
            }

            return Series switch
            {
                { AudienceMode: Helpers.CampaignAudience.NonResponders } s =>
                    $"Nobody is left to follow up — all {s.Responded} candidate(s) contacted in this series have already submitted the form.",
                { AudienceMode: Helpers.CampaignAudience.Responders } =>
                    "No candidate in this series has submitted the form yet, so there is nobody to reach.",
                _ when ExcludedPending > 0 =>
                    "Every matching candidate is a non-responder from an earlier campaign. Tick the ones to include and try again.",
                _ when ExcludedWrongNumber > 0 =>
                    $"Every matching candidate ({ExcludedWrongNumber}) has a number flagged as wrong. See Numbers to fix.",
                _ => "No candidates matched this campaign's target states and selection.",
            };
        }
    }

    /// <summary>
    /// Resolves who a campaign contacts. One set of rules shared by every channel
    /// (dialer push, WhatsApp and SMS): the campaign's target states, its
    /// follow-up rule when it has one, candidates who already answered, candidates
    /// this campaign already reached, and non-responders from other campaigns.
    /// </summary>
    public interface ICampaignAudienceService
    {
        /// <summary>
        /// Resolves the audience and applies the request's manual narrowing and
        /// opt-in lists, so <see cref="ResolvedAudience.Targets"/> is exactly who
        /// to contact. Throws when SIDH cannot be reached.
        /// </summary>
        Task<ResolvedAudience> ResolveAsync(
            Campaign campaign, CampaignAudienceRequest request, CancellationToken cancellationToken = default);

        /// <summary>
        /// What a send would reach, without sending anything: the candidates included
        /// by default and the ones held back for the operator to review. Uses the same
        /// rules as <see cref="ResolveAsync"/>, so what is reviewed is what goes out.
        /// </summary>
        Task<ServiceResult<CampaignPushPreview>> GetPreviewAsync(
            int campaignId, CampaignAudienceRequest request, CancellationToken cancellationToken = default);

        /// <summary>
        /// How many candidates SIDH holds in the campaign's target states: a number only, cheap enough for a page
        /// header. The exact audience after the campaign's rules (already contacted, opted out, wrong number) is in the
        /// preview.
        /// </summary>
        Task<ServiceResult<CampaignCandidateCount>> GetCandidateCountAsync(int campaignId, CancellationToken cancellationToken = default);

        /// <summary>
        /// One page of the campaign's audience for the picker (search by reference ID or name), so the browser never
        /// receives the whole list. Phones are masked.
        /// </summary>
        Task<ServiceResult<CampaignCandidatePage>> GetCandidatePageAsync(
            int campaignId, string? search, int page, int pageSize, CancellationToken cancellationToken = default);

        /// <summary>
        /// One page of the review's "didn't respond to an earlier campaign" group, searchable by reference ID or name,
        /// instead of the first names of the summary preview.
        /// </summary>
        Task<ServiceResult<HeldBackPage>> GetPendingPageAsync(
            int campaignId, HeldBackPageRequest request, CancellationToken cancellationToken = default);
    }
}
