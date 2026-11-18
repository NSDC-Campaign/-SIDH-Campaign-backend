namespace SIDH_Api.DTOs.SmsTemplates
{
    /// <summary>A targetable state and its communication language.</summary>
    public class StateDto
    {
        public int StateId { get; set; }

        public string StateName { get; set; } = string.Empty;

        public string? LanguageCode { get; set; }

        public bool IsActive { get; set; }
    }
}
