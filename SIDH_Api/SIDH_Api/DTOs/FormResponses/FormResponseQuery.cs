using SIDH_Api.Helpers;

namespace SIDH_Api.DTOs.FormResponses
{
    /// <summary>A single field=value filter over form responses.</summary>
    public class FormResponseFilter
    {
        public string Field { get; set; } = null!;

        public string? Value { get; set; }
    }

    /// <summary>Query/filter/paging options for browsing a form's responses.</summary>
    public class FormResponseQueryRequest
    {
        private const int MaxPageSize = 100;
        private int _page = 1;
        private int _pageSize = 20;

        public int Page
        {
            get => _page;
            set => _page = value < 1 ? 1 : value;
        }

        public int PageSize
        {
            get => _pageSize;
            set => _pageSize = value < 1 ? 20 : Math.Min(value, MaxPageSize);
        }

        public int? CampaignId { get; set; }

        public DateTime? FromDate { get; set; }

        public DateTime? ToDate { get; set; }

        /// <summary>Field=value filters, AND-combined. Values are matched exactly.</summary>
        public List<FormResponseFilter>? Filters { get; set; }

        /// <summary>Free-text match across any submitted value.</summary>
        public string? Search { get; set; }

        /// <summary>"Candidate" or "Agent" to filter by submission source; null/empty = all.</summary>
        public string? SubmittedBy { get; set; }

        /// <summary>States.StateId to filter by the candidate's state; null = all states.</summary>
        public int? StateId { get; set; }

        /// <summary>
        /// How the interaction ended. Null or empty returns COMPLETED responses only,
        /// so the list length matches the response counts reported everywhere else.
        /// Pass a code ("WrongContact", "TrainingNotConfirmed") to inspect closed
        /// interactions, or "All" to see every submission regardless of outcome.
        /// </summary>
        public string? Disposition { get; set; }
    }

    /// <summary>Asks for the answers to one question, for the submissions the other filters match.</summary>
    public class FormAnswersRequest : FormResponseQueryRequest
    {
        public string Field { get; set; } = string.Empty;

        /// <summary>Text to look for in the answers to this question; null/empty = all of them.</summary>
        public string? Find { get; set; }
    }

    /// <summary>One submission, pivoted to a field→value map.</summary>
    public class FormResponseRow
    {
        public long ResponseId { get; set; }

        public int CampaignId { get; set; }

        /// <summary>The candidate's unique reference (their SIDH id).</summary>
        public string ReferenceId { get; set; } = string.Empty;

        public DateTime SubmittedDate { get; set; }

        /// <summary>"Candidate" or "Agent" (legacy rows report Candidate).</summary>
        public string SubmittedBy { get; set; } = "Candidate";

        /// <summary>
        /// How the interaction ended: "Completed", or a terminal code such as
        /// "WrongContact" / "TrainingNotConfirmed" (agreement clause 7).
        /// </summary>
        public string Disposition { get; set; } = "Completed";

        /// <summary>Agent identifier when the submission was agent-assisted.</summary>
        public string? AgentId { get; set; }

        /// <summary>
        /// The device the form was filled on: Android, iPhone / iPad, Keypad phone, Computer or Unknown. "Agent" when an
        /// agent filled it in on a call (the device would be the agent's computer, which says nothing about the candidate).
        /// </summary>
        public string Device { get; set; } = DeviceGroup.Unknown;

        /// <summary>Language the form was filled in (e.g. "en", "hi").</summary>
        public string? Language { get; set; }

        /// <summary>The candidate's state id (the unique key) at submission time.</summary>
        public int? StateId { get; set; }

        /// <summary>Display name for <see cref="StateId"/> — presentation only.</summary>
        public string? StateName { get; set; }

        public Dictionary<string, string?> Values { get; set; } = new();
    }

    /// <summary>A field and its distinct submitted values (drives dynamic filters + columns).</summary>
    public class FormFieldOptions
    {
        public string Field { get; set; } = string.Empty;

        public List<string> Values { get; set; } = new();
    }

    /// <summary>The filterable shape of a form's responses.</summary>
    public class FormResponseSchema
    {
        public int FormId { get; set; }

        public long TotalResponses { get; set; }

        public List<FormFieldOptions> Fields { get; set; } = new();

        /// <summary>
        /// Question → stored value → the wording the form shows for it ("1" → "Training centre did not provide…").
        /// For display only: filters still send the stored value.
        /// </summary>
        public Dictionary<string, Dictionary<string, string>> Choices { get; set; } = new();
    }
}
