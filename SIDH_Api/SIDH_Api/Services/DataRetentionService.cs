using System.Linq.Expressions;
using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using SIDH_Api.DTOs;
using SIDH_Api.DTOs.Retention;
using SIDH_Api.DTOs.Suppressions;
using SIDH_Api.Entities;
using SIDH_Api.Helpers;
using SIDH_Api.Interfaces;

namespace SIDH_Api.Services
{
    public class DataRetentionService : IDataRetentionService
    {
        private const string PurgeKind = "Purge";
        private const string ErasureKind = "Erasure";
        private const int UpcomingReferenceLimit = 1000;

        private readonly SidhContext _db;
        private readonly RetentionSettings _settings;
        private readonly ISuppressionService _suppressions;
        private readonly IConsentService _consent;
        private readonly IAuditService _audit;
        private readonly ILogger<DataRetentionService> _logger;
        private readonly TimeProvider _clock;

        public DataRetentionService(
            SidhContext db,
            IOptions<RetentionSettings> settings,
            ISuppressionService suppressions,
            IConsentService consent,
            IAuditService audit,
            ILogger<DataRetentionService> logger,
            TimeProvider? clock = null)
        {
            _db = db;
            _settings = settings.Value;
            _suppressions = suppressions;
            _consent = consent;
            _audit = audit;
            _logger = logger;
            _clock = clock ?? TimeProvider.System;
        }

        // =================================================================== the period rule

        /// <summary>The date before which a record is past its period; null when the period is 0 (never purged).</summary>
        public static DateTime? Cutoff(DateTime nowUtc, int months) => months > 0 ? nowUtc.AddMonths(-months) : null;

        // =================================================================== purge

        public Task<PurgeReport> PreviewAsync(CancellationToken cancellationToken = default) =>
            RunPurgeAsync(apply: false, userId: null, cancellationToken, log: false);

        public Task<PurgeReport> RunPurgeAsync(bool apply, int? userId, CancellationToken cancellationToken = default) =>
            RunPurgeAsync(apply, userId, cancellationToken, log: true);

        private async Task<PurgeReport> RunPurgeAsync(bool apply, int? userId, CancellationToken cancellationToken, bool log)
        {
            DateTime now = _clock.GetUtcNow().UtcDateTime;
            bool really = apply && _settings.Enabled;   // the master switch decides; a disabled purge only counts
            Holds holds = await LoadHoldsAsync(cancellationToken);
            int max = Math.Max(1, _settings.MaxRowsPerRun);
            RetentionMonths m = _settings.Months;

            var report = new PurgeReport { Enabled = _settings.Enabled, Applied = really, ActiveHolds = holds.Count, RunAtUtc = now };

            // Form answers (their detail rows go with them by cascade).
            report.DataSets.Add(await RunSetAsync<FormResponse>("FormResponses", m.FormResponses, now, really, max, "ResponseId", r => r.SubmittedDate,
                (from, until) => _db.FormResponses.Where(r => r.SubmittedDate < until && (from == null || r.SubmittedDate >= from)),
                q => q.Where(r => !holds.Campaigns.Contains(r.CampaignId) && !holds.References.Contains(r.ReferenceId)),
                cancellationToken));

            report.DataSets.Add(await RunSetAsync<CampaignRecipient>("CampaignRecipients", m.CampaignRecipients, now, really, max, "CampaignRecipientId",
                r => r.SentDate ?? r.SubmittedDate,
                (from, until) => _db.CampaignRecipients.Where(r => (r.SentDate ?? r.SubmittedDate) < until && (from == null || (r.SentDate ?? r.SubmittedDate) >= from)),
                q => q.Where(r => !holds.Campaigns.Contains(r.CampaignId) && !holds.References.Contains(r.ReferenceId)),
                cancellationToken));

            report.DataSets.Add(await RunSetAsync<Smslog>("SMSLogs", m.MessageLogs, now, really, max, "SmslogId", r => r.SentDate,
                (from, until) => _db.Smslogs.Where(r => r.SentDate < until && (from == null || r.SentDate >= from)),
                q => q.Where(r => !holds.Campaigns.Contains(r.CampaignId) && !holds.References.Contains(r.ReferenceId)),
                cancellationToken));

            report.DataSets.Add(await RunSetAsync<WhatsAppLog>("WhatsAppLogs", m.MessageLogs, now, really, max, "WhatsAppLogId", r => r.SentDate,
                (from, until) => _db.WhatsAppLogs.Where(r => r.SentDate < until && (from == null || r.SentDate >= from)),
                q => q.Where(r => !holds.Campaigns.Contains(r.CampaignId) && !holds.References.Contains(r.ReferenceId)),
                cancellationToken));

            report.DataSets.Add(await RunSetAsync<Ivrslog>("IVRSLogs", m.MessageLogs, now, really, max, "IvrslogId", r => r.StartedOn,
                (from, until) => _db.Ivrslogs.Where(r => r.StartedOn < until && (from == null || r.StartedOn >= from)),
                q => q.Where(r => !holds.Campaigns.Contains(r.CampaignId) && !holds.References.Contains(r.ReferenceId)),
                cancellationToken));

            report.DataSets.Add(await RunSetAsync<DialerCall>("DialerCalls", m.MessageLogs, now, really, max, "DialerCallId", r => r.StartedOn ?? r.CreatedDate,
                (from, until) => _db.DialerCalls.Where(r => (r.StartedOn ?? r.CreatedDate) < until && (from == null || (r.StartedOn ?? r.CreatedDate) >= from)),
                q => q.Where(r => !holds.Campaigns.Contains(r.CampaignId) && !holds.References.Contains(r.ReferenceId)),
                cancellationToken));

            // Link opens (device counts) age out with the message logs that carried the link.
            report.DataSets.Add(await RunSetAsync<FormOpen>("FormOpens", m.MessageLogs, now, really, max, "FormOpenId", r => r.LastOpenedDate,
                (from, until) => _db.FormOpens.Where(r => r.LastOpenedDate < until && (from == null || r.LastOpenedDate >= from)),
                q => q.Where(r => !holds.Campaigns.Contains(r.CampaignId) && !holds.References.Contains(r.ReferenceId)),
                cancellationToken));

            // Wrong-number flags age out with the call logs that raised them: a number wrong that long ago may well have
            // been corrected, and a fresh call flags it again if not.
            report.DataSets.Add(await RunSetAsync<NumberFlag>("NumberFlags", m.MessageLogs, now, really, max, "NumberFlagId", r => r.FlaggedDate,
                (from, until) => _db.NumberFlags.Where(r => r.FlaggedDate < until && (from == null || r.FlaggedDate >= from)),
                q => q.Where(r => (r.CampaignId == null || !holds.Campaigns.Contains(r.CampaignId.Value)) && !holds.References.Contains(r.ReferenceId)),
                cancellationToken));

            // The API log and the audit trail carry no campaign or person key, so a hold freezes them whole.
            const string frozen = "Not purged while a legal hold is active.";
            report.DataSets.Add(await RunSetAsync<ApitransactionLog>("APITransactionLogs", m.ApiLogs, now, really, max, "ApiLogId", r => r.RequestTime,
                (from, until) => _db.ApitransactionLogs.Where(r => r.RequestTime < until && (from == null || r.RequestTime >= from)),
                q => holds.Count > 0 ? q.Where(r => false) : q, cancellationToken, holds.Count > 0 ? frozen : null));

            report.DataSets.Add(await RunSetAsync<AuditLog>("AuditLogs", m.AuditLogs, now, really, max, "AuditId", r => r.CreatedDate,
                (from, until) => _db.AuditLogs.Where(r => r.CreatedDate < until && (from == null || r.CreatedDate >= from)),
                q => holds.Count > 0 ? q.Where(r => false) : q, cancellationToken, holds.Count > 0 ? frozen : null));

            report.DataSets.Add(await PurgeConsentRecordsAsync(now, really, max, holds, cancellationToken));

            report.DataSets.Add(await PurgeSessionsAsync(now, really, max, cancellationToken));

            if (!_settings.Enabled && apply)
            {
                foreach (PurgeDataSetResult set in report.DataSets)
                {
                    set.Note = "Retention is not enabled (Retention__Enabled), so nothing was deleted.";
                }
            }

            if (log && really)
            {
                foreach (PurgeDataSetResult set in report.DataSets.Where(s => s.Deleted > 0 || s.Held > 0))
                {
                    _db.DeletionLogs.Add(new DeletionLog
                    {
                        RunDate = now,
                        Kind = PurgeKind,
                        DataSet = set.DataSet,
                        Criteria = set.Cutoff is null ? set.Note : $"dated before {set.Cutoff:yyyy-MM-dd} ({set.Months} months)",
                        RowsDeleted = set.Deleted,
                        RowsHeld = set.Held,
                        DryRun = false,
                        PerformedBy = userId,
                    });
                }

                await _db.SaveChangesAsync(cancellationToken);
                await _audit.LogAsync(userId, "RetentionPurge", "DeletionLog", null, CancellationToken.None,
                    $"deleted {report.DataSets.Sum(s => s.Deleted)} row(s); held {report.DataSets.Sum(s => s.Held)}");
            }

            return report;
        }

        /// <summary>
        /// Counts (and, when really, deletes) one data set. <paramref name="past"/> selects everything in a date window,
        /// <paramref name="free"/> narrows it to what no hold covers; the difference is what the holds are keeping.
        /// </summary>
        private async Task<PurgeDataSetResult> RunSetAsync<T>(
            string name, int months, DateTime now, bool really, int max, string keyName,
            Expression<Func<T, DateTime?>> dateOf,
            Func<DateTime?, DateTime, IQueryable<T>> past,
            Func<IQueryable<T>, IQueryable<T>> free,
            CancellationToken cancellationToken, string? note = null, int lookaheadDays = 0)
            where T : class
        {
            var result = new PurgeDataSetResult { DataSet = name, Months = months };
            DateTime? cutoff = Cutoff(now, months);
            if (cutoff is null)
            {
                result.Note = "Not purged: no period is set for this data set.";
                return result;
            }

            // lookaheadDays > 0 means "what falls due in the next N days": the window [cutoff, cutoff + N days).
            DateTime until = lookaheadDays > 0 ? cutoff.Value.AddDays(lookaheadDays) : cutoff.Value;
            DateTime? from = lookaheadDays > 0 ? cutoff : null;
            result.Cutoff = cutoff;
            result.Note = note;

            IQueryable<T> pastQuery = past(from, until);
            IQueryable<T> freeQuery = free(pastQuery);

            int pastCount = await pastQuery.CountAsync(cancellationToken);
            result.Eligible = await freeQuery.CountAsync(cancellationToken);
            result.Held = pastCount - result.Eligible;
            result.OldestRecord = pastCount > 0 ? await pastQuery.MinAsync(dateOf, cancellationToken) : null;

            if (really && lookaheadDays == 0 && result.Eligible > 0)
            {
                // Oldest first, a bounded batch at a time; the next run takes the next batch.
                List<long> ids = await freeQuery
                    .OrderBy(dateOf)
                    .Select(e => EF.Property<long>(e, keyName))
                    .Take(max)
                    .ToListAsync(cancellationToken);

                if (ids.Count > 0)
                {
                    result.Deleted = await _db.Set<T>()
                        .Where(e => ids.Contains(EF.Property<long>(e, keyName)))
                        .ExecuteDeleteAsync(cancellationToken);
                }
            }

            return result;
        }

        /// <summary>
        /// Consent events. They are evidence for the processing they cover, so they leave with it, not before: set this period
        /// to at least the period of the form answers. The table refuses a delete from anywhere but this code path.
        /// </summary>
        private async Task<PurgeDataSetResult> PurgeConsentRecordsAsync(
            DateTime now, bool really, int max, Holds holds, CancellationToken cancellationToken)
        {
            int months = _settings.Months.ConsentRecords;
            var result = new PurgeDataSetResult { DataSet = "ConsentRecords", Months = months };
            DateTime? cutoff = Cutoff(now, months);
            if (cutoff is null)
            {
                result.Note = "Not purged: no period is set for this data set.";
                return result;
            }

            result.Cutoff = cutoff;
            (int eligible, int held, DateTime? oldest, int deleted) =
                await _consent.PurgeBeforeAsync(cutoff.Value, holds.Campaigns, holds.References, max, really, cancellationToken);
            result.Eligible = eligible;
            result.Held = held;
            result.OldestRecord = oldest;
            result.Deleted = deleted;
            return result;
        }

        private async Task<PurgeDataSetResult> PurgeSessionsAsync(DateTime now, bool really, int max, CancellationToken cancellationToken)
        {
            var result = new PurgeDataSetResult { DataSet = "Sessions (refresh tokens)" };
            int days = _settings.SessionDaysAfterExpiry;
            if (days <= 0)
            {
                result.Note = "Not purged: Retention__SessionDaysAfterExpiry is 0.";
                return result;
            }

            DateTime cutoff = now.AddDays(-days);
            result.Cutoff = cutoff;
            result.Note = $"Expired sessions, {days} day(s) after expiry.";
            IQueryable<Refreshtoken> query = _db.Refreshtokens.Where(t => t.ExpiresAt != null && t.ExpiresAt < cutoff);

            result.Eligible = await query.CountAsync(cancellationToken);
            result.OldestRecord = result.Eligible > 0 ? await query.MinAsync(t => t.ExpiresAt, cancellationToken) : null;

            if (really && result.Eligible > 0)
            {
                List<int> ids = await query.OrderBy(t => t.ExpiresAt).Select(t => t.RefreshTokenId).Take(max).ToListAsync(cancellationToken);
                result.Deleted = await _db.Refreshtokens.Where(t => ids.Contains(t.RefreshTokenId)).ExecuteDeleteAsync(cancellationToken);
            }

            return result;
        }

        // =================================================================== what is coming up (RET-05)

        public async Task<UpcomingDeletions> GetUpcomingAsync(int days, CancellationToken cancellationToken = default)
        {
            days = Math.Clamp(days, 1, 365);
            DateTime now = _clock.GetUtcNow().UtcDateTime;
            Holds holds = await LoadHoldsAsync(cancellationToken);
            RetentionMonths m = _settings.Months;
            var result = new UpcomingDeletions { Days = days };

            result.DataSets.Add(await RunSetAsync<FormResponse>("FormResponses", m.FormResponses, now, false, 1, "ResponseId", r => r.SubmittedDate,
                (from, until) => _db.FormResponses.Where(r => r.SubmittedDate < until && (from == null || r.SubmittedDate >= from)),
                q => q.Where(r => !holds.Campaigns.Contains(r.CampaignId) && !holds.References.Contains(r.ReferenceId)),
                cancellationToken, lookaheadDays: days));

            result.DataSets.Add(await RunSetAsync<CampaignRecipient>("CampaignRecipients", m.CampaignRecipients, now, false, 1, "CampaignRecipientId",
                r => r.SentDate ?? r.SubmittedDate,
                (from, until) => _db.CampaignRecipients.Where(r => (r.SentDate ?? r.SubmittedDate) < until && (from == null || (r.SentDate ?? r.SubmittedDate) >= from)),
                q => q.Where(r => !holds.Campaigns.Contains(r.CampaignId) && !holds.References.Contains(r.ReferenceId)),
                cancellationToken, lookaheadDays: days));

            // The people whose form answers or recipient rows fall due, so the Client can warn them first.
            var refs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (Cutoff(now, m.FormResponses) is { } c1)
            {
                DateTime until = c1.AddDays(days);
                refs.UnionWith(await _db.FormResponses
                    .Where(r => r.SubmittedDate >= c1 && r.SubmittedDate < until && !holds.Campaigns.Contains(r.CampaignId) && !holds.References.Contains(r.ReferenceId))
                    .Select(r => r.ReferenceId).Distinct().Take(UpcomingReferenceLimit + 1).ToListAsync(cancellationToken));
            }

            if (Cutoff(now, m.CampaignRecipients) is { } c2)
            {
                DateTime until = c2.AddDays(days);
                refs.UnionWith(await _db.CampaignRecipients
                    .Where(r => (r.SentDate ?? r.SubmittedDate) >= c2 && (r.SentDate ?? r.SubmittedDate) < until && !holds.Campaigns.Contains(r.CampaignId) && !holds.References.Contains(r.ReferenceId))
                    .Select(r => r.ReferenceId).Distinct().Take(UpcomingReferenceLimit + 1).ToListAsync(cancellationToken));
            }

            result.ReferenceIdsTruncated = refs.Count > UpcomingReferenceLimit;
            result.ReferenceIds = refs.OrderBy(r => r, StringComparer.OrdinalIgnoreCase).Take(UpcomingReferenceLimit).ToList();
            return result;
        }

        // =================================================================== erasure

        public async Task<ServiceResult<ErasePersonResult>> ErasePersonAsync(
            ErasePersonRequest request, int userId, CancellationToken cancellationToken = default)
        {
            string referenceId = request.ReferenceId?.Trim() ?? string.Empty;
            if (referenceId.Length == 0 || referenceId.Length > 100)
            {
                return ServiceResult<ErasePersonResult>.Fail("A reference ID of up to 100 characters is required.");
            }

            if (request.Apply)
            {
                if (string.IsNullOrWhiteSpace(request.RequestReference))
                {
                    return ServiceResult<ErasePersonResult>.Fail("The Client's request number is required to erase.");
                }

                if (!string.Equals(request.Confirm, "ERASE", StringComparison.Ordinal))
                {
                    return ServiceResult<ErasePersonResult>.Fail("To erase, send confirm = \"ERASE\". Nothing was deleted.");
                }
            }

            Holds holds = await LoadHoldsAsync(cancellationToken);

            // A hold on the person stops everything: it is not for us to decide which records matter.
            if (holds.References.Contains(referenceId, StringComparer.OrdinalIgnoreCase))
            {
                return ServiceResult<ErasePersonResult>.Fail(
                    "A legal hold applies to this person, so nothing was erased. Lift the hold first, with the Client's authority.",
                    StatusCodes.Status409Conflict);
            }

            var result = new ErasePersonResult { Applied = request.Apply };

            // Their records, minus those in a campaign that is under hold (reported as held).
            result.DataSets.Add(await CountOrEraseAsync<FormResponse>("FormResponses", request.Apply, "ResponseId",
                _db.FormResponses.Where(r => r.ReferenceId == referenceId), r => r.CampaignId, holds, cancellationToken));
            result.DataSets.Add(await CountOrEraseAsync<CampaignRecipient>("CampaignRecipients", request.Apply, "CampaignRecipientId",
                _db.CampaignRecipients.Where(r => r.ReferenceId == referenceId), r => r.CampaignId, holds, cancellationToken));
            result.DataSets.Add(await CountOrEraseAsync<Smslog>("SMSLogs", request.Apply, "SmslogId",
                _db.Smslogs.Where(r => r.ReferenceId == referenceId), r => r.CampaignId, holds, cancellationToken));
            result.DataSets.Add(await CountOrEraseAsync<WhatsAppLog>("WhatsAppLogs", request.Apply, "WhatsAppLogId",
                _db.WhatsAppLogs.Where(r => r.ReferenceId == referenceId), r => r.CampaignId, holds, cancellationToken));
            result.DataSets.Add(await CountOrEraseAsync<Ivrslog>("IVRSLogs", request.Apply, "IvrslogId",
                _db.Ivrslogs.Where(r => r.ReferenceId == referenceId), r => r.CampaignId, holds, cancellationToken));
            result.DataSets.Add(await CountOrEraseAsync<DialerCall>("DialerCalls", request.Apply, "DialerCallId",
                _db.DialerCalls.Where(r => r.ReferenceId == referenceId), r => r.CampaignId, holds, cancellationToken));
            result.DataSets.Add(await CountOrEraseAsync<FormOpen>("FormOpens", request.Apply, "FormOpenId",
                _db.FormOpens.Where(r => r.ReferenceId == referenceId), r => r.CampaignId, holds, cancellationToken));
            result.DataSets.Add(await CountOrEraseAsync<NumberFlag>("NumberFlags", request.Apply, "NumberFlagId",
                _db.NumberFlags.Where(r => r.ReferenceId == referenceId), r => r.CampaignId ?? 0, holds, cancellationToken));

            // The person's consent evidence goes with their answers (its append-only trigger is lifted for this one call).
            {
                int allConsent = await _db.ConsentRecords.CountAsync(c => c.ReferenceId == referenceId, cancellationToken);
                int removable = await _consent.EraseForPersonAsync(referenceId, holds.Campaigns, request.Apply, cancellationToken);
                int eligibleConsent = request.Apply ? await _db.ConsentRecords.CountAsync(c => c.ReferenceId == referenceId, cancellationToken) : removable;
                result.DataSets.Add(new PurgeDataSetResult
                {
                    DataSet = "ConsentRecords",
                    Eligible = request.Apply ? removable : eligibleConsent,
                    Deleted = request.Apply ? removable : 0,
                    Held = request.Apply ? eligibleConsent : allConsent - removable,
                });
            }

            if (!request.Apply)
            {
                return ServiceResult<ErasePersonResult>.Ok(result, "Dry run: nothing was deleted.");
            }

            string subject = SubjectHash(referenceId);
            foreach (PurgeDataSetResult set in result.DataSets)
            {
                _db.DeletionLogs.Add(new DeletionLog
                {
                    RunDate = _clock.GetUtcNow().UtcDateTime,
                    Kind = ErasureKind,
                    DataSet = set.DataSet,
                    Criteria = "erasure by reference ID",
                    RowsDeleted = set.Deleted,
                    RowsHeld = set.Held,
                    RequestRef = Clip(request.RequestReference, 100),
                    SubjectHash = subject,
                    PerformedBy = userId,
                });
            }

            await _db.SaveChangesAsync(cancellationToken);

            if (request.AlsoDoNotContact)
            {
                ServiceResult<SuppressionResponse> added = await _suppressions.AddAsync(new AddSuppressionRequest
                {
                    ReferenceId = referenceId,
                    Channel = SuppressionChannel.All,
                    Reason = SuppressionReason.ClientInstruction,
                    Note = Clip($"erasure request {request.RequestReference}", 200),
                }, userId, cancellationToken);
                result.AddedToDoNotContact = added.Success;
            }

            // The audit entry names the request and the counts, never the person.
            await _audit.LogAsync(userId, "ErasePerson", "DeletionLog", Clip(request.RequestReference, 100), CancellationToken.None,
                $"deleted {result.DataSets.Sum(s => s.Deleted)} row(s); held {result.DataSets.Sum(s => s.Held)}");

            return ServiceResult<ErasePersonResult>.Ok(result, "The person's records were erased.");
        }

        private async Task<PurgeDataSetResult> CountOrEraseAsync<T>(
            string name, bool apply, string keyName, IQueryable<T> theirs, Expression<Func<T, int>> campaignOf, Holds holds,
            CancellationToken cancellationToken)
            where T : class
        {
            var result = new PurgeDataSetResult { DataSet = name };
            int all = await theirs.CountAsync(cancellationToken);

            // Rows in a campaign that is under hold stay.
            ParameterExpression p = campaignOf.Parameters[0];
            Expression<Func<T, bool>> notHeld = Expression.Lambda<Func<T, bool>>(
                Expression.Not(Expression.Call(
                    Expression.Constant(holds.Campaigns), typeof(List<int>).GetMethod(nameof(List<int>.Contains))!, campaignOf.Body)),
                p);
            IQueryable<T> free = theirs.Where(notHeld);

            result.Eligible = await free.CountAsync(cancellationToken);
            result.Held = all - result.Eligible;

            if (apply && result.Eligible > 0)
            {
                List<long> ids = await free.Select(e => EF.Property<long>(e, keyName)).ToListAsync(cancellationToken);
                result.Deleted = await _db.Set<T>()
                    .Where(e => ids.Contains(EF.Property<long>(e, keyName)))
                    .ExecuteDeleteAsync(cancellationToken);
            }

            return result;
        }

        // =================================================================== legal holds

        public async Task<ServiceResult<LegalHoldResponse>> AddHoldAsync(
            AddLegalHoldRequest request, int userId, CancellationToken cancellationToken = default)
        {
            string? referenceId = string.IsNullOrWhiteSpace(request.ReferenceId) ? null : request.ReferenceId.Trim();
            if (request.CampaignId is null && referenceId is null)
            {
                return ServiceResult<LegalHoldResponse>.Fail("A hold must cover a campaign, a person (reference ID), or both.");
            }

            if (string.IsNullOrWhiteSpace(request.Reference))
            {
                return ServiceResult<LegalHoldResponse>.Fail("The Client's reference for the hold (ticket or letter number) is required.");
            }

            if (request.CampaignId is int campaignId
                && !await _db.Campaigns.AsNoTracking().AnyAsync(c => c.CampaignId == campaignId, cancellationToken))
            {
                return ServiceResult<LegalHoldResponse>.Fail($"Campaign {campaignId} was not found.", StatusCodes.Status404NotFound);
            }

            var hold = new LegalHold
            {
                CampaignId = request.CampaignId,
                ReferenceId = referenceId,
                Reference = request.Reference.Trim(),
                Note = Clip(request.Note, 200),
                CreatedBy = userId,
                CreatedDate = _clock.GetUtcNow().UtcDateTime,
            };
            _db.LegalHolds.Add(hold);
            await _db.SaveChangesAsync(cancellationToken);

            await _audit.LogAsync(userId, "AddLegalHold", "LegalHold", hold.HoldId.ToString(), CancellationToken.None,
                $"{(hold.CampaignId is null ? "person" : hold.ReferenceId is null ? "campaign" : "campaign and person")} hold");

            return ServiceResult<LegalHoldResponse>.Ok(ToResponse(hold), "Legal hold recorded. Deletion of the records it covers is suspended.");
        }

        public async Task<ServiceResult<string>> LiftHoldAsync(long holdId, int userId, CancellationToken cancellationToken = default)
        {
            LegalHold? hold = await _db.LegalHolds.FirstOrDefaultAsync(h => h.HoldId == holdId, cancellationToken);
            if (hold is null)
            {
                return ServiceResult<string>.Fail("That hold was not found.", StatusCodes.Status404NotFound);
            }

            if (hold.LiftedDate is not null)
            {
                return ServiceResult<string>.Ok("Already lifted.", "Already lifted.");
            }

            hold.LiftedDate = _clock.GetUtcNow().UtcDateTime;
            hold.LiftedBy = userId;
            await _db.SaveChangesAsync(cancellationToken);

            await _audit.LogAsync(userId, "LiftLegalHold", "LegalHold", hold.HoldId.ToString(), CancellationToken.None);
            return ServiceResult<string>.Ok("Lifted.", "Hold lifted. The records it covered can now be deleted when their period ends.");
        }

        public async Task<ServiceResult<IReadOnlyList<LegalHoldResponse>>> ListHoldsAsync(bool includeLifted, CancellationToken cancellationToken = default)
        {
            IQueryable<LegalHold> query = _db.LegalHolds.AsNoTracking();
            if (!includeLifted)
            {
                query = query.Where(h => h.LiftedDate == null);
            }

            List<LegalHold> rows = await query.OrderByDescending(h => h.CreatedDate).Take(500).ToListAsync(cancellationToken);
            return ServiceResult<IReadOnlyList<LegalHoldResponse>>.Ok(rows.Select(ToResponse).ToList());
        }

        public async Task<ServiceResult<IReadOnlyList<DeletionLogResponse>>> GetDeletionLogAsync(int take, CancellationToken cancellationToken = default)
        {
            take = Math.Clamp(take, 1, 500);
            List<DeletionLog> rows = await _db.DeletionLogs.AsNoTracking()
                .OrderByDescending(d => d.DeletionId).Take(take).ToListAsync(cancellationToken);

            return ServiceResult<IReadOnlyList<DeletionLogResponse>>.Ok(rows.Select(d => new DeletionLogResponse
            {
                DeletionId = d.DeletionId,
                RunDate = d.RunDate,
                Kind = d.Kind,
                DataSet = d.DataSet,
                Criteria = d.Criteria,
                RowsDeleted = d.RowsDeleted,
                RowsHeld = d.RowsHeld,
                DryRun = d.DryRun,
                RequestRef = d.RequestRef,
                PerformedBy = d.PerformedBy,
            }).ToList());
        }

        // =================================================================== helpers

        private sealed record Holds(List<int> Campaigns, List<string> References)
        {
            public int Count => Campaigns.Count + References.Count;
        }

        private async Task<Holds> LoadHoldsAsync(CancellationToken cancellationToken)
        {
            var active = await _db.LegalHolds.AsNoTracking()
                .Where(h => h.LiftedDate == null)
                .Select(h => new { h.CampaignId, h.ReferenceId })
                .ToListAsync(cancellationToken);

            // A hold that names both a campaign and a person covers only that person's records in that campaign;
            // treating it as covering the whole campaign AND the whole person would be wider than asked.
            // It is applied as the campaign (the safer, wider reading) so nothing a hold meant to keep is deleted.
            return new Holds(
                active.Where(h => h.CampaignId != null).Select(h => h.CampaignId!.Value).Distinct().ToList(),
                active.Where(h => h.ReferenceId != null).Select(h => h.ReferenceId!).Distinct(StringComparer.OrdinalIgnoreCase).ToList());
        }

        /// <summary>A one-way fingerprint of a reference ID: enough to show an erasure happened, not to recover the ID.</summary>
        public static string SubjectHash(string referenceId)
        {
            byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(referenceId.Trim().ToLowerInvariant()));
            return Convert.ToHexString(hash)[..16].ToLowerInvariant();
        }

        private static LegalHoldResponse ToResponse(LegalHold h) => new()
        {
            HoldId = h.HoldId,
            CampaignId = h.CampaignId,
            ReferenceId = h.ReferenceId,
            Reference = h.Reference,
            Note = h.Note,
            CreatedDate = h.CreatedDate,
            LiftedDate = h.LiftedDate,
        };

        private static string? Clip(string? value, int max)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return null;
            }

            string trimmed = value.Trim();
            return trimmed.Length > max ? trimmed[..max] : trimmed;
        }
    }
}
