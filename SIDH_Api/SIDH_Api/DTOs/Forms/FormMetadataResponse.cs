namespace SIDH_Api.DTOs.Forms
{
    /// <summary>Form metadata (the HTML itself lives on disk, never in the response).</summary>
    public class FormMetadataResponse
    {
        public int FormId { get; set; }

        public string FormName { get; set; } = string.Empty;

        public string? Description { get; set; }

        public string? Version { get; set; }

        public string? HtmlFile { get; set; }

        public bool IsActive { get; set; }

        public DateTime CreatedDate { get; set; }

        public int? CreatedBy { get; set; }
    }
}
