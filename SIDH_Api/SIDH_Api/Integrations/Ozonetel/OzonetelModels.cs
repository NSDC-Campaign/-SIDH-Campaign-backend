namespace SIDH_Api.Integrations.Ozonetel
{
    /// <summary>
    /// One candidate row pushed to Ozonetel. Every value here is resolved live from
    /// SIDH at push time and used in memory only — none of the candidate's details
    /// are written to this application's database.
    /// </summary>
    public sealed class OzonetelLead
    {
        /// <summary>Dialable number, resolved live from SIDH and never stored by us.</summary>
        public required string PhoneNumber { get; init; }

        /// <summary>
        /// Candidate name, so Ozonetel's agents and message templates can address
        /// the candidate by name. Empty when SIDH holds no name for the reference.
        /// </summary>
        public string? Name { get; init; }

        /// <summary>Personalized form URL for the candidate to open themselves.</summary>
        public required string CandidateUrl { get; init; }

        /// <summary>Same URL marked as agent-assisted, for an agent's screen pop.</summary>
        public required string AgentUrl { get; init; }
        public required string ReferenceId { get; init; }

}

    /// <summary>The outcome of pushing one batch to Ozonetel.</summary>
    public sealed class OzonetelUploadResult
    {
        public bool Success { get; init; }

        /// <summary>Ozonetel's id for the queued batch — the key their callback reports against.</summary>
        public string? TransactionId { get; init; }

        public int RowCount { get; init; }

        public string? ErrorMessage { get; init; }

        public static OzonetelUploadResult Accepted(string? transactionId, int rowCount) => new()
        {
            Success = true,
            TransactionId = transactionId,
            RowCount = rowCount,
        };

        public static OzonetelUploadResult Rejected(string error, int rowCount) => new()
        {
            Success = false,
            ErrorMessage = error,
            RowCount = rowCount,
        };
    }
}
