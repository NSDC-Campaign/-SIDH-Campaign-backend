using System.ComponentModel.DataAnnotations;

namespace SIDH_Api.DTOs.Campaigns
{
    /// <summary>
    /// The audience controls shared by every way of contacting a campaign's
    /// candidates — pushing to Ozonetel, sending WhatsApp, and (later) SMS. The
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
    }
}
