namespace SIDH_Api.DTOs.WhatsApp
{
    /// <summary>Which languages a WhatsApp template is approved in, as the provider reported before a run.</summary>
    public sealed class WhatsAppTemplateLanguages
    {
        /// <summary>False when the provider cannot check templates; the run then sends as before, without a language check.</summary>
        public bool Checked { get; init; }

        /// <summary>Our language codes the template is approved in.</summary>
        public IReadOnlySet<string> Approved { get; init; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        /// <summary>Languages it is not approved in, with what the provider said (for the message to the operator).</summary>
        public IReadOnlyDictionary<string, string?> NotApproved { get; init; } =
            new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);

        /// <summary>Set when the check could not be done for a reason that would stop every send (token, account, provider down).</summary>
        public string? HaltReason { get; init; }
    }
}
