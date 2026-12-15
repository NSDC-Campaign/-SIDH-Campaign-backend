using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using SIDH_Api.DTOs;
using SIDH_Api.DTOs.Campaigns;
using SIDH_Api.Entities;
using SIDH_Api.Helpers;
using SIDH_Api.Interfaces;

namespace SIDH_Api.Services
{
    /// <summary>
    /// Implements the campaign-recipient lifecycle:
    /// generate secure token → create recipient (pre-send) → update delivery →
    /// candidate opens form → mark submitted. Stores only opaque identifiers
    /// (ReferenceId, Token) — never candidate PII — plus lifecycle timestamps.
    /// </summary>
    public class CampaignRecipientService : ICampaignRecipientService
    {
        private const int MaxStatusLength = 30;

        private readonly SidhContext _db;
        private readonly IAuditService _audit;
        private readonly ILogger<CampaignRecipientService> _logger;

        public CampaignRecipientService(SidhContext db, IAuditService audit, ILogger<CampaignRecipientService> logger)
        {
            _db = db;
            _audit = audit;
            _logger = logger;
        }

        public async Task<RecipientHandle> EnsureRecipientAsync(
            int campaignId, string? referenceId, int userId,
            string? language = null, CancellationToken cancellationToken = default)
        {
            string? reference = string.IsNullOrWhiteSpace(referenceId) ? null : referenceId.Trim();
            string? lang = string.IsNullOrWhiteSpace(language) ? null : language.Trim();

            // Reuse an existing recipient for the same (campaign, reference) — no duplication.
            if (reference is not null)
            {
                CampaignRecipient? existing = await _db.CampaignRecipients
                    .FirstOrDefaultAsync(r => r.CampaignId == campaignId && r.ReferenceId == reference, cancellationToken);
                if (existing is not null)
                {
                    // Keep the language current with the most recent send.
                    if (lang is not null && !string.Equals(existing.Language, lang, StringComparison.OrdinalIgnoreCase))
                    {
                        existing.Language = lang;
                        await _db.SaveChangesAsync(cancellationToken);
                    }

                    return new RecipientHandle(existing.CampaignRecipientId, existing.ReferenceId, existing.Token);
                }
            }

            string token = ShortLinkCode.New();
            reference ??= $"CR-{token}";

            var recipient = new CampaignRecipient
            {
                CampaignId = campaignId,
                ReferenceId = reference,
                Token = token,
                Language = lang,
                DeliveryStatus = "Pending",
                FormSubmitted = false,
            };

            // Persist BEFORE the message is sent, so the recipient always precedes the send.
            _db.CampaignRecipients.Add(recipient);
            await SaveWithFreshCodesAsync(new[] { recipient }, cancellationToken);

            await _audit.LogAsync(userId, "CreateCampaignRecipient", nameof(CampaignRecipient),
                recipient.CampaignRecipientId.ToString(), cancellationToken);

            return new RecipientHandle(recipient.CampaignRecipientId, recipient.ReferenceId, recipient.Token);
        }

        public async Task<int> EnsureRecipientsAsync(
            int campaignId, IReadOnlyCollection<string> referenceIds, int userId,
            IReadOnlyDictionary<string, string>? languages = null, CancellationToken cancellationToken = default)
        {
            List<string> wanted = referenceIds
                .Where(r => !string.IsNullOrWhiteSpace(r))
                .Select(r => r.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (wanted.Count == 0)
            {
                return 0;
            }

            // Who already has a row, in slices (a query parameter list has a limit).
            var existing = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string[] slice in wanted.Chunk(1000))
            {
                List<string> found = await _db.CampaignRecipients.AsNoTracking()
                    .Where(r => r.CampaignId == campaignId && slice.Contains(r.ReferenceId))
                    .Select(r => r.ReferenceId)
                    .ToListAsync(cancellationToken);
                existing.UnionWith(found);
            }

            List<CampaignRecipient> created = wanted
                .Where(r => !existing.Contains(r))
                .Select(r => new CampaignRecipient
                {
                    CampaignId = campaignId,
                    ReferenceId = r,
                    Token = ShortLinkCode.New(),
                    Language = LanguageOf(languages, r),
                    DeliveryStatus = "Pending",
                    FormSubmitted = false,
                })
                .ToList();

            // People who already had a row: bring their language up to date, one update per language.
            if (languages is { Count: > 0 })
            {
                foreach (IGrouping<string, string> group in existing
                             .Select(r => (Ref: r, Lang: LanguageOf(languages, r)))
                             .Where(x => x.Lang is not null)
                             .GroupBy(x => x.Lang!, x => x.Ref))
                {
                    string lang = group.Key;
                    foreach (string[] slice in group.Chunk(1000))
                    {
                        await _db.CampaignRecipients
                            .Where(r => r.CampaignId == campaignId && slice.Contains(r.ReferenceId)
                                        && (r.Language == null || r.Language != lang))
                            .ExecuteUpdateAsync(s => s.SetProperty(r => r.Language, lang), cancellationToken);
                    }
                }
            }

            if (created.Count == 0)
            {
                return 0;
            }

            // Persist BEFORE anything is sent, as for a single recipient. The rows are not kept in the context afterwards,
            // so a push of thousands does not slow every later save down.
            _db.CampaignRecipients.AddRange(created);
            await SaveWithFreshCodesAsync(created, cancellationToken);
            foreach (CampaignRecipient row in created)
            {
                _db.Entry(row).State = EntityState.Detached;
            }

            await _audit.LogAsync(userId, "CreateCampaignRecipients", nameof(Campaign), campaignId.ToString(),
                cancellationToken, $"{created.Count} recipient(s)");

            return created.Count;
        }

        /// <summary>
        /// Saves new recipients. Codes are random, so two can (very rarely) come out the same; the unique index on
        /// Token then refuses the save, and the new rows get fresh codes and are saved again. Nothing was written by
        /// the refused save, so trying again is safe.
        /// </summary>
        private async Task SaveWithFreshCodesAsync(IReadOnlyCollection<CampaignRecipient> added, CancellationToken cancellationToken)
        {
            const int attempts = 5;
            for (int attempt = 1; ; attempt++)
            {
                try
                {
                    await _db.SaveChangesAsync(cancellationToken);
                    return;
                }
                catch (DbUpdateException ex) when (attempt < attempts && IsCodeClash(ex))
                {
                    _logger.LogWarning("A new form-link code was already taken; trying again with fresh codes (attempt {Attempt}).", attempt);
                    foreach (CampaignRecipient row in added)
                    {
                        string code = ShortLinkCode.New();
                        if (row.ReferenceId == $"CR-{row.Token}")
                        {
                            row.ReferenceId = $"CR-{code}";
                        }

                        row.Token = code;
                    }
                }
            }
        }

        /// <summary>Whether a refused save was the unique index on Token (a code clash), not anything else.</summary>
        internal static bool IsCodeClash(Exception ex)
        {
            for (Exception? e = ex; e is not null; e = e.InnerException)
            {
                if (e is SqlException sql && (sql.Number == 2601 || sql.Number == 2627)
                    && sql.Message.Contains("IX_CampaignRecipients_Token", StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            return false;
        }

        private static string? LanguageOf(IReadOnlyDictionary<string, string>? languages, string referenceId) =>
            languages is not null && languages.TryGetValue(referenceId, out string? lang) && !string.IsNullOrWhiteSpace(lang)
                ? lang.Trim()
                : null;

        public async Task UpdateDeliveryAsync(
            int campaignId, string referenceId, string? status,
            DateTime? sentDate, DateTime? deliveredDate, CancellationToken cancellationToken = default)
        {
            CampaignRecipient? recipient = await _db.CampaignRecipients
                .FirstOrDefaultAsync(r => r.CampaignId == campaignId && r.ReferenceId == referenceId, cancellationToken);
            if (recipient is null)
            {
                return;
            }

            if (!string.IsNullOrWhiteSpace(status))
            {
                recipient.DeliveryStatus = status.Length > MaxStatusLength ? status[..MaxStatusLength] : status;
            }

            // Stamp the first sent time; keep refreshing delivered time.
            if (sentDate is not null && recipient.SentDate is null)
            {
                recipient.SentDate = sentDate;
            }

            if (deliveredDate is not null)
            {
                recipient.DeliveredDate = deliveredDate;
            }

            await _db.SaveChangesAsync(cancellationToken);
        }

        public async Task<ServiceResult<CampaignRecipientResponse>> MarkFormSubmittedAsync(
            string token, CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(token))
            {
                return ServiceResult<CampaignRecipientResponse>.Fail("A token is required.", StatusCodes.Status400BadRequest);
            }

            token = ShortLinkCode.Normalize(token.Trim());

            CampaignRecipient? recipient = await _db.CampaignRecipients
                .FirstOrDefaultAsync(r => r.Token == token, cancellationToken);
            if (recipient is null)
            {
                // Public, unauthenticated, token-guessable endpoint — a miss here is
                // worth surfacing (repeated misses from one caller could indicate
                // token enumeration/brute-forcing).
                _logger.LogWarning("Form-submitted callback presented an unknown token.");
                return ServiceResult<CampaignRecipientResponse>.Fail("Invalid token.", StatusCodes.Status404NotFound);
            }

            // This endpoint is anonymous and the token travels in a URL, so anyone who has the
            // link can call it. Marking a recipient "submitted" stops further follow-ups to
            // them, so it must follow a real submission, not just possession of the link:
            // without this, a link holder could silence a candidate's follow-ups without
            // ever filling the form in. (The submit path itself marks the recipient, so a
            // genuine submission needs no help from this call.)
            bool hasSubmission = await _db.FormResponses.AsNoTracking().AnyAsync(
                r => r.CampaignId == recipient.CampaignId && r.ReferenceId == recipient.ReferenceId,
                cancellationToken);
            if (!hasSubmission)
            {
                _logger.LogWarning(
                    "Form-submitted callback refused for recipient {RecipientId}: no submission is recorded for it.",
                    recipient.CampaignRecipientId);
                return ServiceResult<CampaignRecipientResponse>.Fail(
                    "No submission has been recorded for this link.", StatusCodes.Status409Conflict);
            }

            if (!recipient.FormSubmitted)
            {
                recipient.FormSubmitted = true;
                recipient.SubmittedDate = DateTime.UtcNow;
                await _db.SaveChangesAsync(cancellationToken);

                // Anonymous candidate action — no user id.
                await _audit.LogAsync(null, "FormSubmitted", nameof(CampaignRecipient),
                    recipient.CampaignRecipientId.ToString(), cancellationToken);
            }

            return ServiceResult<CampaignRecipientResponse>.Ok(new CampaignRecipientResponse
            {
                CampaignRecipientId = recipient.CampaignRecipientId,
                CampaignId = recipient.CampaignId,
                ReferenceId = recipient.ReferenceId,
                DeliveryStatus = recipient.DeliveryStatus,
                FormSubmitted = recipient.FormSubmitted,
                SentDate = recipient.SentDate,
                DeliveredDate = recipient.DeliveredDate,
                SubmittedDate = recipient.SubmittedDate,
            }, "Form submission recorded.");
        }
    }
}
