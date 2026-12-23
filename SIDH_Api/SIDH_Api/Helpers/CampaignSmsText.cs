using Microsoft.EntityFrameworkCore;
using SIDH_Api.Entities;
using SIDH_Api.Integrations.Sidh;

namespace SIDH_Api.Helpers
{
    /// <summary>One language of an SMS campaign and the template it is sent with. <c>Text</c> is null when that template no longer has it.</summary>
    public sealed record CampaignSmsText(string Language, int TemplateId, string TemplateName, SmsTemplateLanguage? Text)
    {
        /// <summary>The campaign's languages and templates, by language. Empty for a campaign made before they were kept.</summary>
        public static async Task<List<CampaignSmsText>> LoadAsync(SidhContext db, int campaignId, CancellationToken cancellationToken)
        {
            List<CampaignSmsText> texts = await db.CampaignSmsTemplates.AsNoTracking()
                .Where(t => t.CampaignId == campaignId)
                .Select(t => new CampaignSmsText(
                    t.Language, t.TemplateId, t.Template.TemplateName,
                    t.Template.SmsTemplateLanguages.FirstOrDefault(l => l.Language == t.Language && l.IsActive)))
                .ToListAsync(cancellationToken);
            return texts.Select(t => t with { Language = t.Language.Trim() }).OrderBy(t => t.Language, StringComparer.Ordinal).ToList();
        }
    }

    /// <summary>Which of a campaign's SMS languages a person gets.</summary>
    public static class SmsLanguage
    {
        /// <summary>
        /// Their preferred language when the campaign has it, else their state's. A campaign in one language sends that one
        /// to everyone. Null when the campaign has neither: they are not sent an SMS they may not be able to read.
        /// </summary>
        public static string? For(SidhCandidate candidate, IReadOnlyCollection<string> available, IReadOnlyDictionary<string, string?> stateLanguages)
        {
            string? Has(string? code) => code is null ? null
                : available.FirstOrDefault(a => string.Equals(a, code.Trim(), StringComparison.OrdinalIgnoreCase));

            return Has(CandidateLanguage.Normalize(candidate.LanguagePreference))
                ?? Has(StateLanguage.Resolve(candidate.State?.Trim(), stateLanguages))
                ?? (available.Count == 1 ? available.First() : null);
        }
    }
}
