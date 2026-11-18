namespace SIDH_Api.Interfaces
{
    /// <summary>
    /// Channel-agnostic {{variable}} substitution. Reused by SMS now and WhatsApp
    /// later. Known variables are replaced; unknown tokens are stripped.
    /// </summary>
    public interface ITemplateRenderer
    {
        string Render(string template, IReadOnlyDictionary<string, string?> values);

        /// <summary>Returns any {{tokens}} in the template that are not in the approved set.</summary>
        IReadOnlyList<string> FindUnknownVariables(string template);
    }
}
