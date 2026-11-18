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

        [GeneratedRegex(@"\{\{\s*([A-Za-z0-9_]+)\s*\}\}")]
        private static partial Regex TokenPattern();
    }
}
