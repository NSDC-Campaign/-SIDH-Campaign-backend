using System.ComponentModel.DataAnnotations;

namespace SIDH_Api.DTOs.Suppressions
{
    public class AddSuppressionRequest
    {
        [Required, StringLength(100)]
        public string ReferenceId { get; set; } = null!;

        /// <summary>All (default), SMS, WhatsApp or Voice.</summary>
        [StringLength(20)]
        public string? Channel { get; set; }

        /// <summary>StaffRecorded (default), ClientInstruction or Other.</summary>
        [StringLength(30)]
        public string? Reason { get; set; }

        /// <summary>Short non-personal context such as a ticket number. Never a name or phone number.</summary>
        [StringLength(200)]
        public string? Note { get; set; }
    }

    public class RemoveSuppressionRequest
    {
        [StringLength(200)]
        public string? Note { get; set; }
    }

    public class SuppressionQueryParameters
    {
        private int _page = 1;
        private int _pageSize = 20;

        public int Page { get => _page; set => _page = value < 1 ? 1 : value; }

        public int PageSize { get => _pageSize; set => _pageSize = value < 1 ? 20 : Math.Min(value, 100); }

        public string? Search { get; set; }

        public string? Channel { get; set; }

        public bool IncludeRemoved { get; set; }
    }

    public class SuppressionResponse
    {
        public long SuppressionId { get; set; }

        public string ReferenceId { get; set; } = string.Empty;

        public string Channel { get; set; } = string.Empty;

        public string Reason { get; set; } = string.Empty;

        public string? Note { get; set; }

        public DateTime CreatedDate { get; set; }

        public bool RecordedByStaff { get; set; }

        public DateTime? RemovedDate { get; set; }
    }
}
