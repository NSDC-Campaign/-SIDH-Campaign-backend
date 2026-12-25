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
        /// The values of the approved variables for one candidate. The form link is built by <see cref="FormLinkUrl"/>.
        /// Used wherever an SMS is composed, so every path fills them the same way.
        /// </summary>
        public static Dictionary<string, string?> ForCandidate(
            Integrations.Sidh.SidhCandidate candidate, string? publicBaseUrl, string token, string? shortLinkBase = null)
        {
            return new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
            {
                [CandidateName] = candidate.FullName,
                [State] = candidate.State,
                [ReferenceId] = candidate.ReferenceId,
                [Gender] = candidate.Gender,
                [FormLink] = FormLinkUrl(publicBaseUrl, shortLinkBase, token),
            };
        }

        /// <summary>
        /// A candidate's form link. With a short link base (App:ShortLinkBase, e.g. "nsdcpmkvy4.in/f/") and a short code
        /// it is that base plus the code, e.g. nsdcpmkvy4.in/f/k7m2xq9bh4tw. Otherwise {publicBaseUrl}/form/{token} as
        /// before, so long tokens made before short codes keep their usual link. Empty when no public base URL is set.
        /// </summary>
        public static string FormLinkUrl(string? publicBaseUrl, string? shortLinkBase, string token)
        {
            string shortBase = (shortLinkBase ?? string.Empty).Trim();
            if (shortBase.Length > 0 && ShortLinkCode.IsShortCode(token))
            {
                return (shortBase.EndsWith('/') ? shortBase : shortBase + "/") + token;
            }

            string baseUrl = (publicBaseUrl ?? string.Empty).Trim().TrimEnd('/');
            return string.IsNullOrEmpty(baseUrl) ? string.Empty : $"{baseUrl}/form/{token}";
        }

        /// <summary>
        /// The form link a recipient was given, for the campaign's recipient list. The dialer and WhatsApp record the code
        /// they hand out (<paramref name="formLinkCode"/>). An SMS carries the recipient's own token instead, so for an SMS
        /// campaign the token is used, once the SMS has gone out. Null when no link was given or no base URL is set.
        /// </summary>
        public static string? RecipientFormUrl(
            string? publicBaseUrl, string? shortLinkBase, string? channel, string? formLinkCode, string? token, DateTime? sentDate)
        {
            bool sentBySms = sentDate is not null && string.Equals(channel, CampaignChannel.Sms, StringComparison.OrdinalIgnoreCase);
            string? code = !string.IsNullOrWhiteSpace(formLinkCode) ? formLinkCode : sentBySms ? token : null;
            string url = string.IsNullOrWhiteSpace(code) ? string.Empty : FormLinkUrl(publicBaseUrl, shortLinkBase, code);
            return url.Length == 0 ? null : url;
        }
    }
}
