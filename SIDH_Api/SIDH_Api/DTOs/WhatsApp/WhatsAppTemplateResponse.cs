namespace SIDH_Api.DTOs.WhatsApp
{
    /// <summary>An approved WhatsApp message template exposed to clients.</summary>
    public class WhatsAppTemplateResponse
    {
        public string Name { get; set; } = string.Empty;

        public string LanguageCode { get; set; } = "en";

        public string? Category { get; set; }

        public string? Body { get; set; }

        public int ParameterCount { get; set; }
    }
}
