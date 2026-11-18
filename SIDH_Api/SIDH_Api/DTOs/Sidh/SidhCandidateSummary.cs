namespace SIDH_Api.DTOs.Sidh
{
    /// <summary>
    /// Candidate row from SIDH for the admin candidate list. Sourced live from the
    /// SIDH service and never persisted.
    /// </summary>
    public class SidhCandidateSummary
    {
        public string ReferenceId { get; set; } = string.Empty;

        public string? Name { get; set; }

        public string? Phone { get; set; }

        public string? Gender { get; set; }

        public string? State { get; set; }

        /// <summary>The state's unique id (States.StateId), as reported by SIDH.</summary>
        public int? StateId { get; set; }
    }
}
