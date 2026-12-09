namespace SIDH_Api.Helpers
{
    /// <summary>
    /// The approved dynamic variables usable in SMS/WhatsApp templates. Rendering
    /// replaces these; any unrecognised {{token}} is stripped so it never goes out.
    /// </summary>
    public static class TemplateVariables
    {
        public const string CandidateName = "CandidateName";
        public const string State = "State";
        public const string ReferenceId = "ReferenceId";
        public const string Gender = "Gender";
        public const string FormLink = "FormLink";

        public static readonly IReadOnlyList<string> Approved = new[]
        {
            CandidateName, State, ReferenceId, Gender, FormLink,
        };

        /// <summary>
        /// The values of the approved variables for one candidate. The form link is {publicBaseUrl}/form/{token}, or empty
        /// when no public base URL is configured. Used wherever an SMS is composed, so every path fills them the same way.
        /// </summary>
        public static Dictionary<string, string?> ForCandidate(
            Integrations.Sidh.SidhCandidate candidate, string? publicBaseUrl, string token)
        {
            string baseUrl = (publicBaseUrl ?? string.Empty).TrimEnd('/');
            return new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
            {
                [CandidateName] = candidate.FullName,
                [State] = candidate.State,
                [ReferenceId] = candidate.ReferenceId,
                [Gender] = candidate.Gender,
                [FormLink] = string.IsNullOrEmpty(baseUrl) ? string.Empty : $"{baseUrl}/form/{token}",
            };
        }
    }
}
