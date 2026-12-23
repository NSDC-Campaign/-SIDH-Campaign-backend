using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using SIDH_Api.Entities;
using SIDH_Api.Helpers;
using SIDH_Api.Interfaces;
using SIDH_Api.Services.Providers.Sms;

namespace SIDH_Api.Services
{
    /// <summary>
    /// One approved Tata Tele template a campaign can choose. <c>Problem</c> says why it cannot be used; null when it can.
    /// One whose name gives no language has an empty <c>Language</c> and no <c>TemplateId</c>: it is only shown with its problem.
    /// </summary>
    public sealed record TataSmsTemplateOption(
        int TemplateId, string Language, string Name, string Text, string DltTemplateId, string? Problem);

    /// <summary><c>Reason</c> is what the person should know: why the list is not there, or not complete.</summary>
    public sealed record TataSmsTemplateList(bool Available, string? Reason, IReadOnlyList<TataSmsTemplateOption> Templates);

    public interface ITataSmsTemplates
    {
        Task<TataSmsTemplateList> ListAsync(bool refresh, int userId, CancellationToken cancellationToken = default);
    }

    /// <summary>
    /// The SMS templates for the campaign form, read from Tata Tele. Campaigns refer to a template by our own ID, so each
    /// one is also kept in the SMS template tables (found again by its DLT template ID). Its language comes from its name,
    /// because Tata labels all of them English; one kept with another language is corrected. Templates made only in this app
    /// have no DLT template ID, cannot be sent, and are not listed.
    /// </summary>
    public sealed class TataSmsTemplates : ITataSmsTemplates
    {
        private const string CacheKey = "tata:sms-templates";
        private static readonly TimeSpan CacheFor = TimeSpan.FromMinutes(5);

        // Two people opening the form at once must not both add the same new template.
        private static readonly SemaphoreSlim Gate = new(1, 1);

        private readonly SidhContext _db;
        private readonly IEnumerable<ISmsProvider> _providers;
        private readonly IMemoryCache _cache;
        private readonly IAuditService _audit;

        public TataSmsTemplates(SidhContext db, IEnumerable<ISmsProvider> providers, IMemoryCache cache, IAuditService audit)
        {
            _db = db;
            _providers = providers;
            _cache = cache;
            _audit = audit;
        }

        public async Task<TataSmsTemplateList> ListAsync(bool refresh, int userId, CancellationToken cancellationToken = default)
        {
            if (!refresh && _cache.TryGetValue(CacheKey, out TataSmsTemplateList? cached) && cached is not null)
            {
                return cached;
            }

            (TataTemplates? list, string? error) =
                await _providers.OfType<TataBulkSmsProvider>().First().ListTemplatesAsync(cancellationToken);
            if (list is null)
            {
                List<TataSmsTemplateOption> saved = await SavedAsync(cancellationToken);
                return new TataSmsTemplateList(
                    false, saved.Count == 0 ? error : $"{error} These are the templates loaded earlier.", saved);
            }

            await Gate.WaitAsync(cancellationToken);
            try
            {
                List<TataSmsTemplateOption> options = await KeepAsync(list.Templates, userId, cancellationToken);
                var result = new TataSmsTemplateList(
                    true,
                    list.Complete ? null : $"Tata Tele gave only {list.Templates.Count} of its {list.Total} templates, so some may be missing here.",
                    options);
                _cache.Set(CacheKey, result, CacheFor);
                return result;
            }
            finally
            {
                Gate.Release();
            }
        }

        /// <summary>Adds the new ones, corrects the changed ones, and returns them all.</summary>
        private async Task<List<TataSmsTemplateOption>> KeepAsync(
            IReadOnlyList<TataTemplate> templates, int userId, CancellationToken cancellationToken)
        {
            List<string> ids = templates.Select(t => t.DltTemplateId).Distinct().ToList();
            List<SmsTemplateLanguage> known = await _db.SmsTemplateLanguages.Include(l => l.Template).ThenInclude(t => t.SmsTemplateLanguages)
                .Where(l => l.DltTemplateId != null && ids.Contains(l.DltTemplateId))
                .OrderByDescending(l => l.IsActive && l.Template.IsActive).ThenBy(l => l.TemplateLanguageId)
                .ToListAsync(cancellationToken);

            var options = new List<TataSmsTemplateOption>();
            var kept = new List<SmsTemplateLanguage>(templates.Count);
            foreach (TataTemplate tata in templates)
            {
                List<SmsTemplateLanguage> same = known.Where(l => l.DltTemplateId == tata.DltTemplateId).ToList();
                if (tata.Language is not { } language)
                {
                    // Not kept, and one kept earlier can no longer be sent: nobody knows who can read it.
                    same.ForEach(l => l.IsActive = false);
                    options.Add(new TataSmsTemplateOption(
                        0, string.Empty, tata.Name, TataBulkSmsProvider.ToOurText(tata.Text), tata.DltTemplateId, SmsTemplateLanguageRule.UnknownName));
                    continue;
                }

                bool Is(SmsTemplateLanguage l) => string.Equals(l.Language.Trim(), language, StringComparison.OrdinalIgnoreCase);
                SmsTemplateLanguage? row = same.FirstOrDefault(Is)
                    ?? same.FirstOrDefault(l => !l.Template.SmsTemplateLanguages.Any(Is));
                foreach (SmsTemplateLanguage extra in same.Where(l => l != row))
                {
                    extra.IsActive = false;
                }

                if (row is null)
                {
                    row = new SmsTemplateLanguage
                    {
                        Language = language,
                        DltTemplateId = tata.DltTemplateId,
                        TemplateContent = TataBulkSmsProvider.ToOurText(tata.Text),
                        Template = new SmsTemplateMaster
                        {
                            TemplateName = Clip(tata.Name, 200),
                            IsActive = true,
                            CreatedDate = DateTime.UtcNow,
                            CreatedBy = userId > 0 ? userId : null,
                        },
                    };
                    _db.SmsTemplateLanguages.Add(row);
                }
                else if (!TataBulkSmsProvider.SameText(TataBulkSmsProvider.ToTataText(row.TemplateContent), tata.Text))
                {
                    row.TemplateContent = TataBulkSmsProvider.ToOurText(tata.Text);
                }

                if (!Is(row))
                {
                    row.Language = language;
                }

                row.ProviderTemplateName = Clip(tata.Name, 100);
                row.IsActive = true;
                row.Template.IsActive = true;
                kept.Add(row);
            }

            int changed = _db.ChangeTracker.Entries<SmsTemplateLanguage>().Count(e => e.State is EntityState.Added or EntityState.Modified);
            await _db.SaveChangesAsync(cancellationToken);
            if (changed > 0)
            {
                await _audit.LogAsync(userId, "LoadTataSmsTemplates", nameof(SmsTemplateMaster), string.Empty, cancellationToken,
                    detail: $"{changed} template(s) added or changed");
            }

            return options.Concat(kept.Select(Option)).OrderBy(o => o.Name, StringComparer.OrdinalIgnoreCase).ToList();
        }

        private async Task<List<TataSmsTemplateOption>> SavedAsync(CancellationToken cancellationToken)
        {
            List<SmsTemplateLanguage> rows = await _db.SmsTemplateLanguages.AsNoTracking().Include(l => l.Template)
                .Where(l => l.DltTemplateId != null && l.DltTemplateId != "" && l.IsActive && l.Template.IsActive)
                .ToListAsync(cancellationToken);
            return rows.Select(Option).OrderBy(o => o.Name, StringComparer.OrdinalIgnoreCase).ToList();
        }

        private static TataSmsTemplateOption Option(SmsTemplateLanguage row) => new(
            row.TemplateId, row.Language.Trim(), row.ProviderTemplateName ?? row.Template.TemplateName, row.TemplateContent,
            row.DltTemplateId!, TataBulkSmsProvider.TextProblem(row.TemplateContent, row.Language));

        private static string Clip(string text, int length) => text.Length <= length ? text : text[..length];
    }
}
