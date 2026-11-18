namespace SIDH_Api.Helpers
{
    /// <summary>
    /// Why a campaign may contact people (lawful basis) and what kind of message it is (message class), with the one
    /// hard rule that follows: promotion needs consent. See Scripts/2026-10-22_CampaignLawfulBasis.sql.
    /// </summary>
    public static class CampaignBasis
    {
        public const string Consent = "Consent";
        public const string LegitimateUse = "LegitimateUse";
        public const string LegalObligation = "LegalObligation";

        /// <summary>What every campaign that existed before this was introduced carries: the Client has not yet confirmed it.</summary>
        public const string NotStated = "NotStated";

        public const string Service = "Service";
        public const string Marketing = "Marketing";

        public static readonly string[] Bases = { Consent, LegitimateUse, LegalObligation, NotStated };
        public static readonly string[] Classes = { Service, Marketing };

        public static string? NormaliseBasis(string? value) =>
            Bases.FirstOrDefault(b => string.Equals(b, value?.Trim(), StringComparison.OrdinalIgnoreCase));

        public static string? NormaliseClass(string? value) =>
            Classes.FirstOrDefault(c => string.Equals(c, value?.Trim(), StringComparison.OrdinalIgnoreCase));

        /// <summary>
        /// The rule for what may be saved. Null means fine, otherwise the message to show. Marketing is only allowed with
        /// Consent as its basis: a person who agreed to a survey about their training has not agreed to be sold something.
        /// </summary>
        public static string? Validate(string basis, string messageClass)
        {
            if (messageClass == Marketing && basis != Consent)
            {
                return "A marketing campaign needs consent as its lawful basis. Choose \"Consent\", or set the message class to \"Service\" if this is the programme's own message.";
            }

            return null;
        }

        /// <summary>
        /// The rule for what may run. Null means it may; otherwise why not. The marketing rule is re-checked here as well
        /// (a row edited directly in the database must not bypass it). With <paramref name="requireBasisStated"/> a campaign
        /// whose basis the Client has not yet confirmed does not run either (setting Campaigns__RequireLawfulBasis).
        /// </summary>
        public static string? RunBlockedReason(string? basis, string? messageClass, bool requireBasisStated)
        {
            string b = NormaliseBasis(basis) ?? NotStated;
            string c = NormaliseClass(messageClass) ?? Service;

            if (Validate(b, c) is { } invalid)
            {
                return invalid;
            }

            if (requireBasisStated && b == NotStated)
            {
                return "This campaign has no lawful basis recorded. Edit the campaign and choose why it may contact people before it is run.";
            }

            return null;
        }
    }

    /// <summary>Settings under "Campaigns". Off by default so deploying does not stop any existing campaign.</summary>
    public sealed class CampaignRulesSettings
    {
        /// <summary>When true, a campaign whose lawful basis is still "NotStated" cannot be run, pushed or sent.</summary>
        public bool RequireLawfulBasis { get; set; }
    }
}
