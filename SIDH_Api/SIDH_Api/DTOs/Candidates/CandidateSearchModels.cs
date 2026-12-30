namespace SIDH_Api.DTOs.Candidates
{
    /// <summary>The filters of the Candidates page. A status, or the start of a reference ID, is required.</summary>
    public class CandidateSearchQuery
    {
        /// <summary>A <see cref="Helpers.CandidateStatus"/> value; empty only when looking up a reference ID.</summary>
        public string? Status { get; set; }

        /// <summary>A SkipReason value, with the status Skipped only.</summary>
        public string? Reason { get; set; }

        public int? StateId { get; set; }

        public int? CampaignId { get; set; }

        /// <summary>First Indian day (yyyy-MM-dd) of what the status is about: the skip, the send or the answer.</summary>
        public DateOnly? From { get; set; }

        /// <summary>Last Indian day, inclusive.</summary>
        public DateOnly? To { get; set; }

        /// <summary>The start of a reference ID.</summary>
        public string? Search { get; set; }
    }

    public sealed class CandidateSearchPageQuery : CandidateSearchQuery
    {
        public int Page { get; set; } = 1;

        public int PageSize { get; set; } = 25;
    }

    /// <summary>One thing that happened to a person in one campaign.</summary>
    public sealed class CandidateEntry
    {
        public string Status { get; set; } = string.Empty;
        public string StatusLabel { get; set; } = string.Empty;
        public int CampaignId { get; set; }
        public string Campaign { get; set; } = string.Empty;
        public string Channel { get; set; } = string.Empty;

        /// <summary>Why they were skipped, in plain words.</summary>
        public string? Reason { get; set; }
        public string? Detail { get; set; }
        public DateTime? When { get; set; }
    }

    /// <summary>One person: reference ID and state only, never a name, number or e-mail address.</summary>
    public sealed class CandidateRow
    {
        public string ReferenceId { get; set; } = string.Empty;
        public string? State { get; set; }

        /// <summary>The entries that match the filters, newest first. Empty for people not contacted yet.</summary>
        public List<CandidateEntry> Entries { get; set; } = new();
    }

    /// <summary>One page. The total is asked for separately: counting lakhs of people takes longer than listing 25.</summary>
    public sealed class CandidatePage
    {
        public List<CandidateRow> Items { get; set; } = new();
        public int Page { get; set; }
        public int PageSize { get; set; }
        public bool HasNext { get; set; }
    }

    public sealed class CandidateReasonCount
    {
        public string Reason { get; set; } = string.Empty;
        public string Label { get; set; } = string.Empty;
        public int Count { get; set; }
    }

    public sealed class CandidateCount
    {
        /// <summary>Different people.</summary>
        public int People { get; set; }

        /// <summary>Rows a download would hold: one per person and campaign.</summary>
        public int Entries { get; set; }

        /// <summary>Status Skipped only: entries by reason, whatever reason is chosen.</summary>
        public List<CandidateReasonCount> Reasons { get; set; } = new();
    }

    public sealed class CandidateCampaignOption
    {
        public int Id { get; set; }
        public string Name { get; set; } = string.Empty;
        public string Channel { get; set; } = string.Empty;
    }
}
