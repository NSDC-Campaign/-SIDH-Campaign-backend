using System.ComponentModel.DataAnnotations;

namespace SIDH_Api.DTOs.Forms
{
    /// <summary>Editable form metadata. The HTML file / version are immutable — upload a new version instead.</summary>
    public class UpdateFormRequest
    {
        [Required]
        [StringLength(200, MinimumLength = 1)]
        public string FormName { get; set; } = null!;

        [StringLength(500)]
        public string? Description { get; set; }

        public bool IsActive { get; set; } = true;
    }
}
