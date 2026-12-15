namespace SIDH_Api.DTOs.Nsdc
{
    /// <summary>
    /// The body of a manual sync: no states (or none at all) syncs every state; no dates syncs every certificate date.
    /// </summary>
    public sealed class NsdcSyncRequestDto
    {
        /// <summary>The states to sync, as offered in the status's StateOptions.</summary>
        public List<string>? States { get; set; }

        /// <summary>
        /// "Sync by date": only certificates issued from this date (yyyy-MM-dd, inclusive). Give both dates or neither.
        /// </summary>
        public DateOnly? FromDate { get; set; }

        /// <summary>"Sync by date": only certificates issued up to this date (yyyy-MM-dd, inclusive).</summary>
        public DateOnly? ToDate { get; set; }
    }
}
