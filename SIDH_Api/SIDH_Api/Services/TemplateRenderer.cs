using System.Text.RegularExpressions;
using SIDH_Api.Helpers;
using SIDH_Api.Interfaces;

namespace SIDH_Api.Services
{
    public partial class TemplateRenderer : ITemplateRenderer
    {
        public string Render(string template, IReadOnlyDictionary<string, string?> values)
        {
            if (string.IsNullOrEmpty(template))
            {
                return string.Empty;
            }

            return TokenPattern().Replace(template, match =>
            {
                string name = match.Groups[1].Value;
                return values.TryGetValue(name, out string? value) ? value ?? string.Empty : string.Empty;
            });
        }

        public IReadOnlyList<string> FindUnknownVariables(string template)
        {
            if (string.IsNullOrEmpty(template))
            {
                return Array.Empty<string>();
            }

            return TokenPattern().Matches(template)
                .Select(m => m.Groups[1].Value)
                .Where(name => !TemplateVariables.Approved.Contains(name, StringComparer.OrdinalIgnoreCase))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        /// <summary>
        /// The {{variables}} of a template in the order they appear, repeats included. Gateways that take positional
        /// values (Tata Tele: {{1}}, {{2}}, ...) get the values in this order, so the template text here must keep its
        /// variables in the same order as the DLT-approved text.
        /// </summary>
        public static IReadOnlyList<string> VariablesInOrder(string? template) =>
            string.IsNullOrEmpty(template)
                ? Array.Empty<string>()
                : TokenPattern().Matches(template).Select(m => m.Groups[1].Value).ToList();

        [GeneratedRegex(@"\{\{\s*([A-Za-z0-9_]+)\s*\}\}")]
        private static partial Regex TokenPattern();
    }
}
