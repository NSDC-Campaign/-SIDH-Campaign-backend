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
    }
}
