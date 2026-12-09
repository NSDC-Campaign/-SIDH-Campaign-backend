using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using SIDH_Api.DTOs;
using SIDH_Api.DTOs.Corrections;
using SIDH_Api.Entities;
using SIDH_Api.Helpers;
using SIDH_Api.Interfaces;

namespace SIDH_Api.Services
{
    public class CorrectionService : ICorrectionService
    {
        public const string CorrectAction = "CorrectFormResponse";

        private readonly SidhContext _db;
        private readonly IAuditService _audit;

        public CorrectionService(SidhContext db, IAuditService audit)
        {
            _db = db;
            _audit = audit;
        }

        public async Task<ServiceResult<PersonAnswers>> GetPersonAsync(string referenceId, CancellationToken cancellationToken = default)
        {
            string reference = (referenceId ?? string.Empty).Trim();
            if (reference.Length == 0 || reference.Length > 100)
            {
                return ServiceResult<PersonAnswers>.Fail("A reference ID is required.");
            }

            var responses = await _db.FormResponses.AsNoTracking()
                .Where(r => r.ReferenceId == reference)
                .OrderByDescending(r => r.SubmittedDate)
                .Select(r => new { r.ResponseId, r.CampaignId, r.FormId, r.SubmittedDate, r.Disposition })
                .ToListAsync(cancellationToken);

            List<long> ids = responses.Select(r => r.ResponseId).ToList();
            var details = await _db.FormResponseDetails.AsNoTracking()
                .Where(d => ids.Contains(d.ResponseId))
                .Select(d => new { d.ResponseId, d.FieldName, d.FieldValue })
                .ToListAsync(cancellationToken);
            var corrections = await _db.ResponseCorrections.AsNoTracking()
                .Where(c => ids.Contains(c.ResponseId))
                .OrderBy(c => c.CorrectionId)
                .ToListAsync(cancellationToken);

            var result = new PersonAnswers
            {
                ReferenceId = reference,
                Responses = responses.Select(r => new PersonResponse
                {
                    ResponseId = r.ResponseId,
                    CampaignId = r.CampaignId,
                    FormId = r.FormId,
                    SubmittedDate = r.SubmittedDate,
                    Disposition = r.Disposition,
                    Values = details.Where(d => d.ResponseId == r.ResponseId)
                        .GroupBy(d => d.FieldName)
                        .ToDictionary(g => g.Key, g => g.Last().FieldValue),
                    Corrections = corrections.Where(c => c.ResponseId == r.ResponseId).Select(c => new CorrectionEntry
                    {
                        CorrectionId = c.CorrectionId,
                        FieldName = c.FieldName,
                        OldValue = c.OldValue,
                        NewValue = c.NewValue,
                        Reason = c.Reason,
                        RequestReference = c.RequestReference,
                        CorrectedBy = c.CorrectedBy,
                        CorrectedDate = c.CorrectedDate,
                    }).ToList(),
                }).ToList(),
            };

            return ServiceResult<PersonAnswers>.Ok(result);
        }

        public async Task<ServiceResult<CorrectionResult>> CorrectAsync(
            CorrectResponseRequest request, int userId, CancellationToken cancellationToken = default)
        {
            string? reasonError = CorrectionRules.CheckReason(request.Reason);
            if (reasonError is not null)
            {
                return ServiceResult<CorrectionResult>.Fail(reasonError);
            }

            string requestReference = (request.RequestReference ?? string.Empty).Trim();
            if (requestReference.Length == 0)
            {
                return ServiceResult<CorrectionResult>.Fail("The Client's request number is required, so the change can be tied to a verified request.");
            }

            FormResponse? response = await _db.FormResponses
                .Include(r => r.FormResponseDetails)
                .FirstOrDefaultAsync(r => r.ResponseId == request.ResponseId, cancellationToken);
            if (response is null)
            {
                return ServiceResult<CorrectionResult>.Fail("That response was not found.", StatusCodes.Status404NotFound);
            }

            // A legal hold means the record must stay as it is, so it cannot be changed either.
            bool held = await _db.LegalHolds.AnyAsync(h => h.LiftedDate == null
                && (h.CampaignId == response.CampaignId || h.ReferenceId == response.ReferenceId), cancellationToken);
            if (held)
            {
                return ServiceResult<CorrectionResult>.Fail(
                    "A legal hold covers this response, so it cannot be changed. Lift the hold first if that is permitted.",
                    StatusCodes.Status409Conflict);
            }

            Dictionary<string, string?> current = response.FormResponseDetails
                .GroupBy(d => d.FieldName)
                .ToDictionary(g => g.Key, g => g.Last().FieldValue);

            List<string> knownFields = response.FormId is int formId
                ? await _db.FormResponseDetails.AsNoTracking()
                    .Where(d => d.Response.FormId == formId)
                    .Select(d => d.FieldName).Distinct().ToListAsync(cancellationToken)
                : new List<string>();

            CorrectionRules.Plan plan = CorrectionRules.Build(
                request.Changes?.Select(c => new CorrectionRules.Requested(c.Field, c.NewValue)).ToList(),
                current, knownFields);
            if (plan.Error is not null)
            {
                return ServiceResult<CorrectionResult>.Fail(plan.Error);
            }

            string reason = request.Reason.Trim();
            DateTime now = DateTime.UtcNow;

            // The changes are made to the tracked entities first, once. Then the save and commit run through the retry
            // strategy, saving without accepting the changes until the commit succeeds, so a retry saves the same
            // changes again instead of finding them already marked as saved.
            foreach (CorrectionRules.Planned change in plan.Changes)
            {
                List<FormResponseDetail> rows = response.FormResponseDetails
                    .Where(d => d.FieldName == change.Field).ToList();
                if (rows.Count == 0)
                {
                    response.FormResponseDetails.Add(new FormResponseDetail { FieldName = change.Field, FieldValue = change.NewValue });
                }
                else
                {
                    foreach (FormResponseDetail row in rows)
                    {
                        row.FieldValue = change.NewValue;
                    }
                }

                _db.ResponseCorrections.Add(new ResponseCorrection
                {
                    ResponseId = response.ResponseId,
                    FieldName = change.Field,
                    OldValue = change.OldValue,
                    NewValue = change.NewValue,
                    Reason = reason,
                    RequestReference = requestReference.Length > 100 ? requestReference[..100] : requestReference,
                    CorrectedBy = userId > 0 ? userId : null,
                    CorrectedDate = now,
                });
            }

            IExecutionStrategy strategy = _db.Database.CreateExecutionStrategy();
            await strategy.ExecuteAsync(async () =>
            {
                await using var tx = await _db.Database.BeginTransactionAsync(cancellationToken);
                await _db.SaveChangesAsync(acceptAllChangesOnSuccess: false, cancellationToken);
                await tx.CommitAsync(cancellationToken);
            });
            _db.ChangeTracker.AcceptAllChanges();

            // Counts and the Client's request number only: never the answers, which are personal data.
            await _audit.LogAsync(userId > 0 ? userId : null, CorrectAction, "FormResponse",
                response.ResponseId.ToString(), CancellationToken.None,
                $"{plan.Changes.Count} answer(s) corrected; request {requestReference}");

            return ServiceResult<CorrectionResult>.Ok(new CorrectionResult
            {
                ResponseId = response.ResponseId,
                Changed = plan.Changes.Select(c => c.Field).ToList(),
                Unchanged = plan.Unchanged.ToList(),
            }, $"{plan.Changes.Count} answer(s) corrected.");
        }
    }
}
