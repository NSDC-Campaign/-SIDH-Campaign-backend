namespace SIDH_Api.DTOs.Campaigns
{
    /// <summary>Request to generate per-candidate encoded form links (no message is sent).</summary>
    public class GenerateFormLinksRequest
    {
        /// <summary>
        /// SIDH reference ids selected by the operator. When empty, every candidate
        /// returned by SIDH is targeted.
        /// </summary>
        public List<string>? ReferenceIds { get; set; }
    }

    /// <summary>One candidate's generated form links (name is transient from SIDH, never stored).</summary>
    public class GeneratedFormLink
    {
        public string ReferenceId { get; set; } = string.Empty;

        public string? Name { get; set; }

        /// <summary>Bare link for the candidate — submissions default to SubmittedBy=Candidate.</summary>
        public string CandidateUrl { get; set; } = string.Empty;

        /// <summary>Same link with agent markers — submissions record SubmittedBy=OzonetelAgent.</summary>
        public string AgentUrl { get; set; } = string.Empty;
    }
}
