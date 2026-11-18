using System.ComponentModel.DataAnnotations;

namespace SIDH_Api.DTOs.NumberFlags
{
    public class NumberFlagQueryParameters
    {
        private int _page = 1;
        private int _pageSize = 25;

        public int Page { get => _page; set => _page = value < 1 ? 1 : value; }

        public int PageSize { get => _pageSize; set => _pageSize = value < 1 ? 25 : Math.Min(value, 100); }

        /// <summary>Part of a reference ID.</summary>
        public string? Search { get; set; }

        /// <summary>Only candidates SIDH currently places in this state.</summary>
        public int? StateId { get; set; }

        /// <summary>WrongNumber or InvalidNumber.</summary>
        public string? Reason { get; set; }

        /// <summary>Also list flags that have been cleared.</summary>
        public bool IncludeCleared { get; set; }
    }

    public class ClearNumberFlagRequest
    {
        /// <summary>Why the flag is being cleared, e.g. "SIDH corrected the number". Required. Never the number itself.</summary>
        [Required, StringLength(200, MinimumLength = 3)]
        public string Note { get; set; } = null!;
    }

    public class NumberFlagResponse
    {
        public long NumberFlagId { get; set; }

        public string ReferenceId { get; set; } = string.Empty;

        /// <summary>The candidate's state as SIDH reports it now; null when SIDH no longer returns the candidate.</summary>
        public string? State { get; set; }

        public int? StateId { get; set; }

        /// <summary>False when SIDH no longer returns the candidate at all.</summary>
        public bool InSidh { get; set; }

        public string Reason { get; set; } = string.Empty;

        public string ReasonLabel { get; set; } = string.Empty;

        public string Channel { get; set; } = string.Empty;

        public string Source { get; set; } = string.Empty;

        /// <summary>The evidence, e.g. the disposition the agent chose.</summary>
        public string? Detail { get; set; }

        public int? CampaignId { get; set; }

        public string? CampaignName { get; set; }

        /// <summary>The dialer's ID for the agent whose disposition raised the flag.</summary>
        public string? Agent { get; set; }

        public DateTime FlaggedDate { get; set; }

        public DateTime? ClearedDate { get; set; }

        /// <summary>True when staff cleared it; false when a later answered call did.</summary>
        public bool ClearedByStaff { get; set; }

        public string? ClearedNote { get; set; }
    }

    /// <summary>A flag as the audience rules need it: why, and since when.</summary>
    public sealed record NumberFlagInfo(string Reason, DateTime FlaggedDate);

    /// <summary>What a call's disposition did to the candidate's flag.</summary>
    public enum NumberFlagChange
    {
        None,
        Flagged,
        AlreadyFlagged,
        Cleared,
    }
}
