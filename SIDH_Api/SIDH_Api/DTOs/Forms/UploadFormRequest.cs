using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Http;

namespace SIDH_Api.DTOs.Forms
{
    /// <summary>Multipart upload of an HTML form template plus its metadata.</summary>
    public class UploadFormRequest
    {
        [Required]
        public IFormFile File { get; set; } = null!;

        [Required]
        [StringLength(200, MinimumLength = 1)]
        public string FormName { get; set; } = null!;

        [StringLength(500)]
        public string? Description { get; set; }

        [StringLength(20)]
        public string? Version { get; set; }
    }
}
