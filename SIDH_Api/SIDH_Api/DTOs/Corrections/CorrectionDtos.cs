using System.ComponentModel.DataAnnotations;

namespace SIDH_Api.DTOs.Corrections
{
    public class AnswerChange
    {
        [Required, StringLength(100)]
        public string Field { get; set; } = null!;

        /// <summary>The corrected answer. Empty or missing clears the answer.</summary>
        public string? NewValue { get; set; }
    }

    public class CorrectResponseRequest
    {
        [Range(1, long.MaxValue)]
        public long ResponseId { get; set; }

        [Required, MinLength(1), MaxLength(50)]
        public List<AnswerChange> Changes { get; set; } = new();

        /// <summary>Why the answer is being corrected. No personal data.</summary>
        [Required, StringLength(300)]
        public string Reason { get; set; } = null!;

        /// <summary>The Client's request number: ties the change to a verified request from the person.</summary>
        [Required, StringLength(100)]
        public string RequestReference { get; set; } = null!;
    }

    public class CorrectionResult
    {
        public long ResponseId { get; set; }

        /// <summary>Fields whose answer was changed.</summary>
        public List<string> Changed { get; set; } = new();

        /// <summary>Fields that already had the value sent, left alone.</summary>
        public List<string> Unchanged { get; set; } = new();
    }

    public class CorrectionEntry
    {
        public long CorrectionId { get; set; }

        public string FieldName { get; set; } = string.Empty;

        public string? OldValue { get; set; }

        public string? NewValue { get; set; }

        public string Reason { get; set; } = string.Empty;

        public string? RequestReference { get; set; }

        public int? CorrectedBy { get; set; }

        public DateTime CorrectedDate { get; set; }
    }

    public class PersonResponse
    {
        public long ResponseId { get; set; }

        public int CampaignId { get; set; }

        public int? FormId { get; set; }

        public DateTime SubmittedDate { get; set; }

        public string? Disposition { get; set; }

        public Dictionary<string, string?> Values { get; set; } = new();

        public List<CorrectionEntry> Corrections { get; set; } = new();
    }

    public class PersonAnswers
    {
        public string ReferenceId { get; set; } = string.Empty;

        public List<PersonResponse> Responses { get; set; } = new();
    }
}
