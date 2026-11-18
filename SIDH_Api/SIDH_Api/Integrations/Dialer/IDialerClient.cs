namespace SIDH_Api.Integrations.Dialer
{
    /// <summary>
    /// One candidate row handed to the outbound dialer. Every value is resolved live from SIDH at push time and used in
    /// memory only: none of the candidate's details are written to this application's database.
    /// </summary>
    public sealed class DialerLead
    {
        /// <summary>Dialable number, resolved live from SIDH and never stored by us.</summary>
        public required string PhoneNumber { get; init; }

        /// <summary>The form link code for the candidate to open themselves (submissions recorded as Candidate).</summary>
        public required string CandidateUrl { get; init; }

        /// <summary>The same form marked as agent-assisted, for the agent's screen (submissions recorded as an agent's).</summary>
        public required string AgentUrl { get; init; }

        public required string ReferenceId { get; init; }
    }

    /// <summary>A batch for one SIDH campaign, with the dialer-side campaign it belongs to.</summary>
    public sealed class DialerBatch
    {
        public required int CampaignId { get; init; }

        public required string CampaignName { get; init; }

        /// <summary>
        /// The campaign as the dialer knows it: Ozonetel's outbound campaign name, or Smartflo's dialer campaign ID.
        /// Stored on the SIDH campaign (Campaigns.OzonetelCampaignName, whose name predates the second dialer).
        /// </summary>
        public required string ProviderCampaign { get; init; }

        public required IReadOnlyList<DialerLead> Leads { get; init; }

        /// <summary>
        /// The start of a full form link ("{App:PublicBaseUrl}/form/"), for a dialer that shows links as they are (Smartflo).
        /// Ozonetel put its own prefix in front of the bare code, so it ignores this. Null when PublicBaseUrl is not set.
        /// </summary>
        public string? FormLinkBase { get; init; }
    }

    /// <summary>The outcome of handing one batch to the dialer.</summary>
    public sealed class DialerUploadResult
    {
        public bool Success { get; init; }

        /// <summary>The dialer's id for the batch, when it gives one (Ozonetel's transaction id, Smartflo's batch id).</summary>
        public string? TransactionId { get; init; }

        /// <summary>True when the dialer reports the result later (Ozonetel's callback), so the upload starts as "Queued".</summary>
        public bool CompletesLater { get; init; }

        public int RowCount { get; init; }

        public string? ErrorMessage { get; init; }

        /// <summary>A plain instruction for the operator, such as a step the dialer needs done in its portal.</summary>
        public string? Note { get; init; }

        public static DialerUploadResult Accepted(string? transactionId, int rowCount, bool completesLater, string? note = null) => new()
        {
            Success = true,
            TransactionId = transactionId,
            RowCount = rowCount,
            CompletesLater = completesLater,
            Note = note,
        };

        public static DialerUploadResult Rejected(string error, int rowCount) => new()
        {
            Success = false,
            ErrorMessage = error,
            RowCount = rowCount,
        };
    }

    /// <summary>
    /// The outbound dialer that runs agent-assisted campaigns. Which one is used is the <c>Dialer:Provider</c> setting
    /// ("Ozonetel" or "Smartflo"), so the application can move from one to the other without a code change.
    /// </summary>
    public interface IDialerClient
    {
        string ProviderName { get; }

        /// <summary>True when the credentials for this provider are configured.</summary>
        bool IsConfigured { get; }

        /// <summary>Rows per request.</summary>
        int BatchSize { get; }

        /// <summary>The pause to keep between two requests, so the provider's rate limit is respected.</summary>
        TimeSpan MinimumGap { get; }

        /// <summary>What the operator types on the campaign to say which dialer campaign it feeds.</summary>
        string CampaignReferenceHelp { get; }

        Task<DialerUploadResult> UploadBatchAsync(DialerBatch batch, CancellationToken cancellationToken = default);
    }
}
