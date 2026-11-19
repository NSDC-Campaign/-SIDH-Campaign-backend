using System.ComponentModel.DataAnnotations;
namespace SIDH_Api.DTOs.Campaigns
{
    /// <summary>
    /// Request to push a campaign's candidates to its Ozonetel outbound campaign.
    /// Carries exactly the shared audience controls — see <see cref="CampaignAudienceRequest"/>.
    /// </summary>
    public class OzonetelPushRequest : CampaignAudienceRequest
    {
    }

    /// <summary>
    /// What a push would send, resolved before anything leaves for Ozonetel: the
    /// candidates included by default, and the earlier-campaign non-responders held
    /// back for the operator to review.
    /// </summary>
    public class CampaignPushPreview
    {
        public int CampaignId { get; set; }

        public string? OzonetelCampaignName { get; set; }

        /// <summary>
        /// How many candidates SIDH holds in the campaign's target states, before any
        /// follow-up rule or manual narrowing is applied.
        /// </summary>
        public int TotalInStates { get; set; }

        /// <summary>
        /// The audience resolved from those: the follow-up rule applied and anyone who
        /// already answered this campaign removed. Equals Included + ExcludedPending +
        /// ExcludedAlreadyPushed, and is the universe a manual selection narrows within.
        /// </summary>
        public int TotalInAudience { get; set; }

        /// <summary>The follow-up series this campaign belongs to, when it has one.</summary>
        public CampaignSeriesSummary? Series { get; set; }

        /// <summary>Pushed unless the operator narrows the selection further.</summary>
        public List<PushCandidatePreview> Included { get; set; } = new();

        /// <summary>Held back because an earlier campaign's form was never submitted.</summary>
        public List<PushCandidatePreview> ExcludedPending { get; set; } = new();

        /// <summary>
        /// Held back because THIS campaign already pushed them and no response has
        /// arrived yet. Tick one to re-push it deliberately.
        /// </summary>
        public List<PushCandidatePreview> ExcludedAlreadyPushed { get; set; } = new();

        /// <summary>
        /// Held back because an agent found their number to be wrong (Numbers to fix): their link would reach someone
        /// else. Tick one to send anyway, for example when SIDH has just corrected the number.
        /// </summary>
        public List<PushCandidatePreview> ExcludedWrongNumber { get; set; } = new();

        /// <summary>
        /// Candidates who have already submitted this campaign's own form. They are
        /// dropped outright and cannot be opted back in — chasing someone who has
        /// answered is what a follow-up campaign is for.
        /// </summary>
        public int ExcludedResponded { get; set; }

        /// <summary>Left out because the person asked not to be contacted on this channel (do-not-contact list). Not a choice the operator can undo here.</summary>
        public int ExcludedOptedOut { get; set; }

        // The size of each group. With a summary preview the lists above hold only the first few names, so these are
        // the real numbers; with a full preview they equal the lists' lengths.
        public int IncludedCount { get; set; }

        public int ExcludedPendingCount { get; set; }

        public int ExcludedAlreadyPushedCount { get; set; }

        public int ExcludedWrongNumberCount { get; set; }

        /// <summary>True when the lists hold only the first few names of each group (a summary preview).</summary>
        public bool ListsTruncated { get; set; }
    }

    /// <summary>
    /// How a follow-up campaign's audience was arrived at, so the operator sees the
    /// arithmetic before anything is sent. "Contacted" and "Responded" accumulate
    /// across every campaign in the series, not just the one being followed up.
    /// </summary>
    public class CampaignSeriesSummary
    {
        /// <summary>Head of the series (the first, standalone campaign).</summary>
        public int RootCampaignId { get; set; }

        public string? RootCampaignName { get; set; }

        /// <summary>The campaign the operator picked to follow up.</summary>
        public int? SourceCampaignId { get; set; }

        public string? SourceCampaignName { get; set; }

        /// <summary>Every campaign in the series, oldest first — the funnel so far.</summary>
        public List<CampaignSeriesStep> Steps { get; set; } = new();

        /// <summary>All, NonResponders or Responders.</summary>
        public string AudienceMode { get; set; } = string.Empty;

        public bool IncludeNewCandidates { get; set; }

        /// <summary>Distinct candidates contacted anywhere in the series.</summary>
        public int Contacted { get; set; }

        /// <summary>Of those, the ones who submitted a form somewhere in the series.</summary>
        public int Responded { get; set; }

        /// <summary>Contacted but never responded — the follow-up pool.</summary>
        public int StillOpen { get; set; }

        /// <summary>
        /// Candidates in the campaign's states that the series has never contacted —
        /// they joined SIDH after it began. Included only when IncludeNewCandidates is set.
        /// </summary>
        public int NewSinceSeriesStarted { get; set; }

        /// <summary>
        /// Still-open candidates SIDH no longer returns at all, so they cannot be
        /// contacted on any channel. Reported so a shrinking total is explained
        /// rather than silently absorbed.
        /// </summary>
        public int NoLongerInSidh { get; set; }
    }

    /// <summary>One campaign's contribution to the series funnel.</summary>
    public class CampaignSeriesStep
    {
        public int CampaignId { get; set; }

        public string CampaignName { get; set; } = string.Empty;

        public string Channel { get; set; } = string.Empty;

        public int Contacted { get; set; }

        public int Responded { get; set; }

        /// <summary>True for the campaign the preview is being run for.</summary>
        public bool IsCurrent { get; set; }
    }

    /// <summary>One candidate in a push preview. Details come live from SIDH and are not stored.</summary>
    public class PushCandidatePreview
    {
        public string ReferenceId { get; set; } = string.Empty;

        public string? Name { get; set; }

        public string? State { get; set; }

        /// <summary>False when SIDH holds no reachable number — the row cannot be pushed.</summary>
        public bool HasPhone { get; set; }

        /// <summary>The earlier campaign whose form this candidate never submitted.</summary>
        public int? PendingCampaignId { get; set; }

        public string? PendingCampaignName { get; set; }

        /// <summary>When that earlier campaign reached the candidate, if recorded.</summary>
        public DateTime? PendingSentDate { get; set; }

        /// <summary>When THIS campaign last pushed the candidate to Ozonetel.</summary>
        public DateTime? PushedDate { get; set; }

        /// <summary>Set when the candidate's number is flagged: WrongNumber or InvalidNumber.</summary>
        public string? WrongNumberReason { get; set; }

        public DateTime? WrongNumberFlaggedDate { get; set; }
    }

    /// <summary>Outcome of a push (one row per batch sent to Ozonetel).</summary>
    public class OzonetelPushResult
    {
        public int CampaignId { get; set; }

        public string OzonetelCampaignName { get; set; } = string.Empty;

        /// <summary>Candidates matched after state filtering and manual selection.</summary>
        public int TotalCandidates { get; set; }

        /// <summary>Rows Ozonetel accepted into its queue.</summary>
        public int QueuedRows { get; set; }

        /// <summary>Rows in batches Ozonetel rejected outright.</summary>
        public int FailedRows { get; set; }

        /// <summary>Candidates skipped because SIDH held no reachable number.</summary>
        public int SkippedNoPhone { get; set; }

        /// <summary>Non-responders from an earlier campaign that were held back.</summary>
        public int ExcludedPending { get; set; }

        /// <summary>Candidates this campaign had already pushed and were not re-pushed.</summary>
        public int ExcludedAlreadyPushed { get; set; }

        /// <summary>Candidates dropped because they already submitted this campaign's form.</summary>
        public int ExcludedResponded { get; set; }

        /// <summary>Left out because the person asked not to be contacted on this channel (do-not-contact list). Not a choice the operator can undo here.</summary>
        public int ExcludedOptedOut { get; set; }

        /// <summary>Held back because their number is flagged as wrong (Numbers to fix).</summary>
        public int ExcludedWrongNumber { get; set; }

        /// <summary>
        /// With "Select all": candidates with a number still to push after this call. A push sends at most
        /// <see cref="ChunkSize"/> at a time; the page calls again until this is 0.
        /// </summary>
        public int Remaining { get; set; }

        /// <summary>The most candidates one push call sends.</summary>
        public int ChunkSize { get; set; }

        /// <summary>What the operator still has to do in the dialer's own portal (for example attach the lead list and start the campaign), when there is something.</summary>
        public string? ProviderNote { get; set; }

        public List<OzonetelUploadResponse> Uploads { get; set; } = new();
    }

    /// <summary>One recorded bulk push, as shown in a campaign's upload history.</summary>
    public class OzonetelUploadResponse
    {
        public long UploadId { get; set; }

        public string OzonetelCampaignName { get; set; } = string.Empty;

        public string? TransactionId { get; set; }

        /// <summary>Queued (awaiting Ozonetel's callback), Completed, or Failed.</summary>
        public string Status { get; set; } = string.Empty;

        public int TotalRows { get; set; }

        public int? NumbersProcessed { get; set; }

        public int? NumbersNotProcessed { get; set; }

        /// <summary>Ozonetel's failed-rows file (pre-signed, expires ~24h after the upload).</summary>
        public string? FailedFilePath { get; set; }

        public string? ErrorMessage { get; set; }

        public DateTime CreatedDate { get; set; }

        public DateTime? CompletedDate { get; set; }
    }
}
