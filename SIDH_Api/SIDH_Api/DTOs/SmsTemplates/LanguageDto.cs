namespace SIDH_Api.DTOs.SmsTemplates
{
    /// <summary>A language a campaign can target, and the states whose language it is.</summary>
    public class LanguageDto
    {
        public string Code { get; set; } = string.Empty;

        public string Name { get; set; } = string.Empty;

        /// <summary>Active states whose language this is (shown beside the language when picking).</summary>
        public List<string> States { get; set; } = new();
    }
}
