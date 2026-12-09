using Microsoft.EntityFrameworkCore;
using SIDH_Api.DTOs;
using SIDH_Api.DTOs.Common;
using SIDH_Api.DTOs.Suppressions;
using SIDH_Api.Entities;
using SIDH_Api.Helpers;
using SIDH_Api.Interfaces;

namespace SIDH_Api.Services
{
    public class SuppressionService : ISuppressionService
    {
        private const string EntityName = "ContactSuppression";

        private readonly SidhContext _db;
        private readonly IAuditService _audit;
        private readonly IConsentService _consent;
        private readonly ILogger<SuppressionService> _logger;

        public SuppressionService(SidhContext db, IAuditService audit, IConsentService consent, ILogger<SuppressionService> logger)
        {
            _db = db;
            _audit = audit;
            _consent = consent;
            _logger = logger;
        }

        // ------------------------------------------------------------------ checks

        public async Task<HashSet<string>> GetSuppressedAsync(string channel, CancellationToken cancellationToken = default)
        {
            // An unknown channel is checked against "All" only; it can never silently skip the check.
            string wanted = SuppressionChannel.Normalise(channel) ?? SuppressionChannel.All;

            List<string> ids = await _db.ContactSuppressions.AsNoTracking()
                .Where(s => s.RemovedDate == null && (s.Channel == SuppressionChannel.All || s.Channel == wanted))
                .Select(s => s.ReferenceId)
                .ToListAsync(cancellationToken);

            return new HashSet<string>(ids, StringComparer.OrdinalIgnoreCase);
        }

        public async Task<bool> IsSuppressedAsync(string? referenceId, string channel, CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(referenceId))
            {
                return false;
            }

            string wanted = SuppressionChannel.Normalise(channel) ?? SuppressionChannel.All;
            string id = referenceId.Trim();

            return await _db.ContactSuppressions.AsNoTracking()
                .AnyAsync(s => s.RemovedDate == null
                               && s.ReferenceId == id
                               && (s.Channel == SuppressionChannel.All || s.Channel == wanted), cancellationToken);
        }

        // ------------------------------------------------------------------ changes

        public async Task<ServiceResult<SuppressionResponse>> AddAsync(
            AddSuppressionRequest request, int userId, CancellationToken cancellationToken = default)
        {
            string referenceId = request.ReferenceId?.Trim() ?? string.Empty;
            if (referenceId.Length == 0 || referenceId.Length > 100)
            {
                return ServiceResult<SuppressionResponse>.Fail("A reference ID of up to 100 characters is required.");
            }

            string? channel = string.IsNullOrWhiteSpace(request.Channel)
                ? SuppressionChannel.All
                : SuppressionChannel.Normalise(request.Channel);
            if (channel is null)
            {
                return ServiceResult<SuppressionResponse>.Fail(
                    $"Channel must be one of: {string.Join(", ", SuppressionChannel.Values)}.");
            }

            string? reason = string.IsNullOrWhiteSpace(request.Reason)
                ? SuppressionReason.StaffRecorded
                : SuppressionReason.Normalise(request.Reason);
            // A person cannot be recorded as having used their own link by a staff member.
            if (reason is null || reason == SuppressionReason.CandidateRequest)
            {
                return ServiceResult<SuppressionResponse>.Fail(
                    $"Reason must be one of: {SuppressionReason.StaffRecorded}, {SuppressionReason.ClientInstruction}, {SuppressionReason.Other}.");
            }

            return await InsertAsync(referenceId, channel, reason, request.Note, userId, cancellationToken);
        }

        public Task<ServiceResult<SuppressionResponse>> AddFromCandidateAsync(string referenceId, CancellationToken cancellationToken = default) =>
            InsertAsync(referenceId.Trim(), SuppressionChannel.All, SuppressionReason.CandidateRequest, null, null, cancellationToken);

        // A STOP on WhatsApp is about WhatsApp, so only that channel; their other channels and their consent stay as they are.
        public Task<ServiceResult<SuppressionResponse>> AddFromWhatsAppReplyAsync(string referenceId, CancellationToken cancellationToken = default) =>
            InsertAsync(referenceId.Trim(), SuppressionChannel.WhatsApp, SuppressionReason.CandidateRequest,
                "Replied STOP on WhatsApp", null, cancellationToken);

        private async Task<ServiceResult<SuppressionResponse>> InsertAsync(
            string referenceId, string channel, string reason, string? note, int? userId, CancellationToken cancellationToken)
        {
            ContactSuppression? existing = await _db.ContactSuppressions
                .FirstOrDefaultAsync(s => s.RemovedDate == null && s.ReferenceId == referenceId && s.Channel == channel, cancellationToken);
            if (existing is not null)
            {
                return ServiceResult<SuppressionResponse>.Ok(ToResponse(existing), "Already on the do-not-contact list.");
            }

            var row = new ContactSuppression
            {
                ReferenceId = referenceId,
                Channel = channel,
                Reason = reason,
                Note = Clip(note, 200),
                CreatedBy = userId,
                CreatedDate = DateTime.UtcNow,
            };
            _db.ContactSuppressions.Add(row);

            try
            {
                await _db.SaveChangesAsync(cancellationToken);
            }
            catch (DbUpdateException ex)
            {
                // Two requests racing to add the same person: the unique index lets one win. Return what is there.
                _logger.LogInformation(ex, "Suppression insert collided; returning the existing row.");
                _db.Entry(row).State = EntityState.Detached;
                ContactSuppression? winner = await _db.ContactSuppressions.AsNoTracking()
                    .FirstOrDefaultAsync(s => s.RemovedDate == null && s.ReferenceId == referenceId && s.Channel == channel, cancellationToken);
                if (winner is null)
                {
                    throw;
                }

                return ServiceResult<SuppressionResponse>.Ok(ToResponse(winner), "Already on the do-not-contact list.");
            }

            // The audit detail carries the channel and reason, never the reference ID or note.
            await _audit.LogAsync(userId, userId is null ? "OptOutRequested" : "AddSuppression", EntityName,
                row.SuppressionId.ToString(), CancellationToken.None, $"channel {channel}; reason {reason}");

            // A request not to be contacted on any channel is the withdrawal of consent, so the evidence records it too
            // (CON-02). Best effort: the suppression above is what stops the contact, and it is already saved.
            if (channel == SuppressionChannel.All)
            {
                try
                {
                    await _consent.RecordAsync(new DTOs.Consent.ConsentEntry
                    {
                        ReferenceId = referenceId,
                        Event = ConsentChain.Withdrawn,
                        Purpose = "All contact and use of answers for this programme",
                        Method = reason == SuppressionReason.CandidateRequest ? "FormLink" : "Staff",
                    }, CancellationToken.None);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "The withdrawal was applied but could not be written to the consent record.");
                }
            }

            return ServiceResult<SuppressionResponse>.Ok(ToResponse(row), "Added to the do-not-contact list.");
        }

        public async Task<ServiceResult<string>> RemoveAsync(
            long suppressionId, RemoveSuppressionRequest request, int userId, CancellationToken cancellationToken = default)
        {
            ContactSuppression? row = await _db.ContactSuppressions
                .FirstOrDefaultAsync(s => s.SuppressionId == suppressionId, cancellationToken);
            if (row is null)
            {
                return ServiceResult<string>.Fail("That entry was not found.", StatusCodes.Status404NotFound);
            }

            if (row.RemovedDate is not null)
            {
                return ServiceResult<string>.Ok("Already removed.", "Already removed.");
            }

            row.RemovedDate = DateTime.UtcNow;
            row.RemovedBy = userId;
            row.RemovedNote = Clip(request?.Note, 200);
            await _db.SaveChangesAsync(cancellationToken);

            await _audit.LogAsync(userId, "RemoveSuppression", EntityName, row.SuppressionId.ToString(), CancellationToken.None,
                $"channel {row.Channel}");

            return ServiceResult<string>.Ok("Removed.", "Removed from the do-not-contact list.");
        }

        // --------------------------------------------------------------------- list

        public async Task<ServiceResult<PagedResult<SuppressionResponse>>> ListAsync(
            SuppressionQueryParameters query, CancellationToken cancellationToken = default)
        {
            IQueryable<ContactSuppression> q = _db.ContactSuppressions.AsNoTracking();

            if (!query.IncludeRemoved)
            {
                q = q.Where(s => s.RemovedDate == null);
            }

            if (SuppressionChannel.Normalise(query.Channel) is { } channel)
            {
                q = q.Where(s => s.Channel == channel);
            }

            if (!string.IsNullOrWhiteSpace(query.Search))
            {
                string term = query.Search.Trim();
                q = q.Where(s => s.ReferenceId.Contains(term));
            }

            int total = await q.CountAsync(cancellationToken);
            List<ContactSuppression> rows = await q
                .OrderByDescending(s => s.CreatedDate)
                .Skip((query.Page - 1) * query.PageSize)
                .Take(query.PageSize)
                .ToListAsync(cancellationToken);

            var page = new PagedResult<SuppressionResponse>(rows.Select(ToResponse).ToList(), query.Page, query.PageSize, total);
            return ServiceResult<PagedResult<SuppressionResponse>>.Ok(page);
        }

        // ------------------------------------------------------------------ helpers

        private static SuppressionResponse ToResponse(ContactSuppression s) => new()
        {
            SuppressionId = s.SuppressionId,
            ReferenceId = s.ReferenceId,
            Channel = s.Channel,
            Reason = s.Reason,
            Note = s.Note,
            CreatedDate = s.CreatedDate,
            RecordedByStaff = s.CreatedBy is not null,
            RemovedDate = s.RemovedDate,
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
