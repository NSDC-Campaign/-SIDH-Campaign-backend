using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using SIDH_Api.DTOs;
using SIDH_Api.DTOs.Consent;
using SIDH_Api.Entities;
using SIDH_Api.Helpers;
using SIDH_Api.Interfaces;

namespace SIDH_Api.Services
{
    public class ConsentService : IConsentService
    {
        private readonly SidhContext _db;
        private readonly ILogger<ConsentService> _logger;

        public ConsentService(SidhContext db, ILogger<ConsentService> logger)
        {
            _db = db;
            _logger = logger;
        }

        // ------------------------------------------------------------------ record

        public async Task RecordAsync(ConsentEntry entry, CancellationToken cancellationToken = default)
        {
            string referenceId = entry.ReferenceId.Trim();
            string @event = entry.Event == ConsentChain.Withdrawn ? ConsentChain.Withdrawn : ConsentChain.Given;

            // Chain to this person's previous event. Two events recorded at the same instant for one person can both
            // point at the same predecessor; verification accepts that (each still verifies on its own).
            string? prev = await _db.ConsentRecords.AsNoTracking()
                .Where(c => c.ReferenceId == referenceId)
                .OrderByDescending(c => c.ConsentId)
                .Select(c => c.RowHash)
                .FirstOrDefaultAsync(cancellationToken);

            var row = new ConsentRecord
            {
                ReferenceId = referenceId,
                CampaignId = entry.CampaignId,
                FormId = entry.FormId,
                ResponseId = entry.ResponseId,
                Event = @event,
                Purpose = Clip(entry.Purpose, 300) ?? "(not stated)",
                NoticeVersion = Clip(entry.NoticeVersion, 30),
                Method = Clip(entry.Method, 30) ?? "FormCheckbox",
                Channel = Clip(entry.Channel, 30),
                // The database stores 100-nanosecond precision, so the value hashed here is the value read back.
                RecordedAt = DateTime.UtcNow,
                PrevHash = prev,
            };
            row.RowHash = ConsentChain.ComputeHash(row);

            _db.ConsentRecords.Add(row);
            await _db.SaveChangesAsync(cancellationToken);
        }

        // ------------------------------------------------------------------ read

        public async Task<ServiceResult<ConsentHistory>> GetHistoryAsync(string referenceId, CancellationToken cancellationToken = default)
        {
            string id = referenceId?.Trim() ?? string.Empty;
            if (id.Length == 0 || id.Length > 100)
            {
                return ServiceResult<ConsentHistory>.Fail("A reference ID of up to 100 characters is required.");
            }

            List<ConsentRecord> rows = await _db.ConsentRecords.AsNoTracking()
                .Where(c => c.ReferenceId == id)
                .OrderBy(c => c.ConsentId)
                .ToListAsync(cancellationToken);

            ConsentChain.Verification check = ConsentChain.Verify(rows);
            return ServiceResult<ConsentHistory>.Ok(new ConsentHistory
            {
                EventCount = rows.Count,
                ChainValid = check.Valid,
                Problems = check.Problems.ToList(),
                Events = rows.Select(r => new ConsentEventResponse
                {
                    ConsentId = r.ConsentId,
                    CampaignId = r.CampaignId,
                    FormId = r.FormId,
                    ResponseId = r.ResponseId,
                    Event = r.Event,
                    Purpose = r.Purpose,
                    NoticeVersion = r.NoticeVersion,
                    Method = r.Method,
                    Channel = r.Channel,
                    RecordedAt = r.RecordedAt,
                }).ToList(),
            });
        }

        public async Task<bool> HasConsentAsync(string referenceId, int campaignId, CancellationToken cancellationToken = default)
        {
            string id = referenceId.Trim();

            // A withdrawal with no campaign (a general "do not contact me") ends consent for every campaign.
            string? latest = await _db.ConsentRecords.AsNoTracking()
                .Where(c => c.ReferenceId == id && (c.CampaignId == campaignId || c.CampaignId == null))
                .OrderByDescending(c => c.ConsentId)
                .Select(c => c.Event)
                .FirstOrDefaultAsync(cancellationToken);

            return latest == ConsentChain.Given;
        }

        // ---------------------------------------------------------- retention and erasure only

        public async Task<int> EraseForPersonAsync(
            string referenceId, IReadOnlyCollection<int> heldCampaigns, bool apply, CancellationToken cancellationToken = default)
        {
            string id = referenceId.Trim();
            List<int> held = heldCampaigns.ToList();

            IQueryable<ConsentRecord> free = _db.ConsentRecords
                .Where(c => c.ReferenceId == id && (c.CampaignId == null || !held.Contains(c.CampaignId.Value)));

            if (!apply)
            {
                return await free.CountAsync(cancellationToken);
            }

            List<long> ids = await free.Select(c => c.ConsentId).ToListAsync(cancellationToken);
            return await DeleteFlaggedAsync(ids, cancellationToken);
        }

        public async Task<(int Eligible, int Held, DateTime? Oldest, int Deleted)> PurgeBeforeAsync(
            DateTime cutoff, IReadOnlyCollection<int> heldCampaigns, IReadOnlyCollection<string> heldReferences, int max, bool apply,
            CancellationToken cancellationToken = default)
        {
            List<int> campaigns = heldCampaigns.ToList();
            List<string> references = heldReferences.ToList();

            IQueryable<ConsentRecord> past = _db.ConsentRecords.Where(c => c.RecordedAt < cutoff);
            IQueryable<ConsentRecord> free = past.Where(c =>
                (c.CampaignId == null || !campaigns.Contains(c.CampaignId.Value)) && !references.Contains(c.ReferenceId));

            int pastCount = await past.CountAsync(cancellationToken);
            int eligible = await free.CountAsync(cancellationToken);
            DateTime? oldest = pastCount > 0 ? await past.MinAsync(c => (DateTime?)c.RecordedAt, cancellationToken) : null;

            int deleted = 0;
            if (apply && eligible > 0)
            {
                List<long> ids = await free.OrderBy(c => c.RecordedAt).Select(c => c.ConsentId).Take(max).ToListAsync(cancellationToken);
                deleted = await DeleteFlaggedAsync(ids, cancellationToken);
            }

            return (eligible, pastCount - eligible, oldest, deleted);
        }

        /// <summary>
        /// The only way a consent record is ever deleted. The table's trigger refuses a delete unless the session
        /// flag is set, so the flag is set for this one statement, inside a transaction, and always cleared again
        /// (the connection goes back to a pool, so a flag left on would leak to the next caller).
        /// </summary>
        private async Task<int> DeleteFlaggedAsync(List<long> ids, CancellationToken cancellationToken)
        {
            if (ids.Count == 0)
            {
                return 0;
            }

            // Run as one unit through the retry strategy: a brief database fault retries the whole transaction. Nothing
            // here is tracked by EF, so a retry starts clean.
            IExecutionStrategy strategy = _db.Database.CreateExecutionStrategy();
            return await strategy.ExecuteAsync(async () =>
            {
                await using var tx = await _db.Database.BeginTransactionAsync(cancellationToken);
                try
                {
                    await _db.Database.ExecuteSqlRawAsync("EXEC sp_set_session_context N'consent_delete', 1", cancellationToken);
                    int deleted = await _db.ConsentRecords.Where(c => ids.Contains(c.ConsentId)).ExecuteDeleteAsync(cancellationToken);
                    await tx.CommitAsync(cancellationToken);
                    return deleted;
                }
                finally
                {
                    try
                    {
                        await _db.Database.ExecuteSqlRawAsync("EXEC sp_set_session_context N'consent_delete', 0", CancellationToken.None);
                    }
                    catch (Exception ex)
                    {
                        _logger.LogWarning(ex, "Could not clear the consent_delete session flag; the connection will be reset when it is returned to the pool.");
                    }
                }
            });
        }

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
