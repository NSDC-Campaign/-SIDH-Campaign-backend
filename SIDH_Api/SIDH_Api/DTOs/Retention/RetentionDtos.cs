using System.ComponentModel.DataAnnotations;

namespace SIDH_Api.DTOs.Retention
{
    /// <summary>What a purge would do (or did) for one data set.</summary>
    public class PurgeDataSetResult
    {
        public string DataSet { get; set; } = string.Empty;

        /// <summary>The configured period in months, or 0 when this data set is not purged.</summary>
        public int Months { get; set; }

        /// <summary>Records dated before this are past their period. Null when the data set is not purged.</summary>
        public DateTime? Cutoff { get; set; }

        /// <summary>Past the period and free to delete.</summary>
        public int Eligible { get; set; }

        /// <summary>Past the period but kept because of a legal hold.</summary>
        public int Held { get; set; }

        /// <summary>Actually deleted in this run (0 for a dry run).</summary>
        public int Deleted { get; set; }

        public DateTime? OldestRecord { get; set; }

        public string? Note { get; set; }
    }

    public class PurgeReport
    {
        public bool Enabled { get; set; }

        public bool Applied { get; set; }

        public int ActiveHolds { get; set; }

        public DateTime RunAtUtc { get; set; }

        public List<PurgeDataSetResult> DataSets { get; set; } = new();
    }

    public class RunPurgeRequest
    {
        /// <summary>false (default) = count only. true = delete, and requires Confirm = "DELETE".</summary>
        public bool Apply { get; set; }

        public string? Confirm { get; set; }
    }

    public class ErasePersonRequest
    {
        [Required, StringLength(100)]
        public string ReferenceId { get; set; } = null!;

        /// <summary>The Client's request number. Required to apply.</summary>
        [StringLength(100)]
        public string? RequestReference { get; set; }

        public bool Apply { get; set; }

        /// <summary>Required to apply: must be "ERASE".</summary>
        public string? Confirm { get; set; }

        /// <summary>Also put the person on the do-not-contact list (all channels) so a later campaign does not contact them again.</summary>
        public bool AlsoDoNotContact { get; set; }
    }

    public class ErasePersonResult
    {
        public bool Applied { get; set; }

        public bool Blocked { get; set; }

        public string? BlockedReason { get; set; }

        public bool AddedToDoNotContact { get; set; }

        public List<PurgeDataSetResult> DataSets { get; set; } = new();
    }

    public class AddLegalHoldRequest
    {
        public int? CampaignId { get; set; }

        [StringLength(100)]
        public string? ReferenceId { get; set; }

        /// <summary>The Client's reference for the hold (ticket or letter number). Not personal data.</summary>
        [Required, StringLength(100)]
        public string Reference { get; set; } = null!;

        [StringLength(200)]
        public string? Note { get; set; }
    }

    public class LegalHoldResponse
    {
        public long HoldId { get; set; }

        public int? CampaignId { get; set; }

        public string? ReferenceId { get; set; }

        public string Reference { get; set; } = string.Empty;

        public string? Note { get; set; }

        public DateTime CreatedDate { get; set; }

        public DateTime? LiftedDate { get; set; }
    }

    public class DeletionLogResponse
    {
        public long DeletionId { get; set; }

        public DateTime RunDate { get; set; }

        public string Kind { get; set; } = string.Empty;

        public string DataSet { get; set; } = string.Empty;

        public string? Criteria { get; set; }

        public int RowsDeleted { get; set; }

        public int RowsHeld { get; set; }

        public bool DryRun { get; set; }

        public string? RequestRef { get; set; }

        public int? PerformedBy { get; set; }
    }

    /// <summary>Records that become due for deletion soon, so the Client can warn people first (control RET-05).</summary>
    public class UpcomingDeletions
    {
        public int Days { get; set; }

        public List<PurgeDataSetResult> DataSets { get; set; } = new();

        /// <summary>Distinct reference IDs with form answers or recipient rows becoming due, up to a limit. Reference IDs only.</summary>
        public List<string> ReferenceIds { get; set; } = new();

        public bool ReferenceIdsTruncated { get; set; }
    }
}
