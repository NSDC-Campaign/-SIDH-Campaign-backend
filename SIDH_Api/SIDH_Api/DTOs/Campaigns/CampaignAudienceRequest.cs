using System.ComponentModel.DataAnnotations;

namespace SIDH_Api.DTOs.Campaigns
{
    /// <summary>
    /// The audience controls shared by every way of contacting a campaign's
    /// candidates — pushing to the dialer, sending WhatsApp, and SMS. The
    /// server resolves the same audience from the same rules whichever channel
    /// carries the message, so the operator sees one review step everywhere.
    /// </summary>
    public class CampaignAudienceRequest
    {
        /// <summary>
        /// Optional manual narrowing: SIDH reference ids picked by the operator.
        /// When empty, every candidate the campaign targets is included.
        /// </summary>
        // Bounded at the edge as well as in the service: the send path already
        // caps candidates, but rejecting an oversized list before it is bound
        // avoids materialising it at all.
        [MaxLength(5000, ErrorMessage = "Too many candidates were selected in one request.")]
        public List<string>? ReferenceIds { get; set; }

        /// <summary>
        /// Candidates who did not submit an earlier campaign's form and are therefore
        /// excluded by default — listing one here opts it back in.
        /// </summary>
        [MaxLength(5000, ErrorMessage = "Too many candidates were selected in one request.")]
        public List<string>? IncludePendingReferenceIds { get; set; }

        /// <summary>
        /// Candidates this campaign has already contacted, excluded by default so a
        /// second click cannot silently reach them twice — listing one here opts it
        /// back in (a deliberate reminder, or recovering a failed batch).
        /// </summary>
        [MaxLength(5000, ErrorMessage = "Too many candidates were selected in one request.")]
        public List<string>? IncludeAlreadyPushedReferenceIds { get; set; }

        /// <summary>
        /// Candidates whose number is flagged as wrong (Numbers to fix), excluded by default so their form link does not
        /// reach a stranger — listing one here sends to them anyway (for example when SIDH has just corrected the number).
        /// </summary>
        [MaxLength(5000, ErrorMessage = "Too many candidates were selected in one request.")]
        public List<string>? IncludeWrongNumberReferenceIds { get; set; }

        /// <summary>
        /// The operator chose "Select all" in the picker: every candidate in the audience, without listing them. A dialer
        /// push then requires either this or a non-empty <see cref="ReferenceIds"/>: nothing ticked pushes nobody.
        /// </summary>
        public bool SelectAll { get; set; }

        /// <summary>
        /// Include every non-responder from an earlier campaign (the whole held-back group, not only the names shown),
        /// without listing them. Safe across a push in chunks: once pushed they count as already pushed and drop out.
        /// </summary>
        public bool IncludeAllPending { get; set; }

        /// <summary>
        /// Preview only: return the counts of each group and only the first few names of each, instead of every
        /// candidate (with 1.2 lakh candidates the full lists are tens of MB). The push dialog asks for this.
        /// </summary>
        public bool Summary { get; set; }
    }
}

namespace SIDH_Api.DTOs.Campaigns
{
    /// <summary>GET api/campaigns/{id}/candidate-count: how many candidates SIDH holds in the campaign's target states.</summary>
    public class CampaignCandidateCount
    {
        public int CampaignId { get; set; }

        /// <summary>The campaign's target states; empty when it targets every state.</summary>
        public List<int> StateIds { get; set; } = new();

        /// <summary>Candidates in those states, before the campaign's own rules are applied.</summary>
        public int InStates { get; set; }
    }

    /// <summary>One candidate in the campaign's picker (a page of the audience). The phone is masked on the server.</summary>
    public class CampaignCandidateRow
    {
        public string ReferenceId { get; set; } = string.Empty;

        public string? Name { get; set; }

        public string? Phone { get; set; }

        public string? State { get; set; }

        public bool HasPhone { get; set; }

        /// <summary>Included (pushed by default), Pending, AlreadyPushed or WrongNumber (held back, see the review).</summary>
        public string Group { get; set; } = "Included";
    }

    /// <summary>GET api/campaigns/{id}/candidates: one page of the campaign's audience.</summary>
    public class CampaignCandidatePage
    {
        public List<CampaignCandidateRow> Items { get; set; } = new();

        /// <summary>Candidates matching the search (the whole audience when there is none).</summary>
        public int Total { get; set; }

        /// <summary>The whole audience, whatever the search: what "Select all" selects.</summary>
        public int AudienceTotal { get; set; }

        public int Page { get; set; }

        public int PageSize { get; set; }
    }
}
