using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Options;
using SIDH_Api.DTOs;
using SIDH_Api.DTOs.Forms;
using SIDH_Api.Entities;
using SIDH_Api.Helpers;
using SIDH_Api.Integrations.Sidh;
using SIDH_Api.Interfaces;

namespace SIDH_Api.Services
{
    /// <summary>
    /// Server-side HTML form templates: upload/validate/store under wwwroot/forms,
    /// manage metadata, resolve token → form, and persist candidate submissions as
    /// a header + detail (no schema change per form). HTML is never stored in SQL.
    /// </summary>
    public partial class FormService : IFormService
    {
        private const string FormsFolder = "forms";
        private const int FieldNameMaxLength = 100;

        private readonly SidhContext _db;
        private readonly IWebHostEnvironment _env;
        private readonly FormStorageSettings _storage;
        private readonly ISidhCandidateService _sidh;
        private readonly IFormLinkProtector _links;
        private readonly IAuditService _audit;
        private readonly ISuppressionService _suppressions;
        private readonly IConsentService _consent;
        private readonly IConfiguration _configuration;
        private readonly ILogger<FormService> _logger;

        public FormService(
            SidhContext db,
            IWebHostEnvironment env,
            IOptions<FormStorageSettings> storage,
            ISidhCandidateService sidh,
            IFormLinkProtector links,
            IAuditService audit,
            ISuppressionService suppressions,
            IConsentService consent,
            IConfiguration configuration,
            ILogger<FormService> logger)
        {
            _db = db;
            _env = env;
            _storage = storage.Value;
            _sidh = sidh;
            _links = links;
            _audit = audit;
            _suppressions = suppressions;
            _consent = consent;
            _configuration = configuration;
            _logger = logger;
        }

        /// <summary>
        /// Resolves the URL identifier to a recipient. Accepts BOTH link formats:
        /// the encrypted encoded value (campaignId + referenceId + channel, from
        /// generate-links) and the classic random recipient token (from SMS/WhatsApp
        /// sends) — so every previously issued link keeps working.
        /// <para>
        /// LinkChannel is the delivery channel sealed into the encrypted link, or
        /// null for classic tokens and links minted before it was carried.
        /// </para>
        /// </summary>
        private async Task<(CampaignRecipient? Recipient, string? LinkChannel, bool? LinkIsAgent)> ResolveRecipientAsync(
            string tokenOrEncoded, bool track, CancellationToken cancellationToken)
        {
            var resolved = await ResolveRecipientCoreAsync(tokenOrEncoded, track, cancellationToken);

            // Optional link expiry. A form link is a bearer credential for one
            // candidate's pre-filled details and was valid forever. When
            // Forms:LinkValidityDays is set to a positive number, a link stops working
            // that many days after the message carrying it was sent. 0 or unset keeps
            // the previous behaviour, so enabling this is a deliberate configuration
            // decision and does not change links already in circulation by itself.
            // A recipient with no recorded send date is never treated as expired.
            int validityDays = _configuration.GetValue("Forms:LinkValidityDays", 0);
            if (validityDays > 0
                && resolved.Recipient?.SentDate is DateTime sent
                && sent.AddDays(validityDays) < DateTime.UtcNow)
            {
                _logger.LogInformation(
                    "Form link for recipient {RecipientId} refused: sent {SentDate:u}, valid for {Days} day(s).",
                    resolved.Recipient.CampaignRecipientId, sent, validityDays);
                return (null, null, null);
            }

            return resolved;
        }

        private async Task<(CampaignRecipient? Recipient, string? LinkChannel, bool? LinkIsAgent)> ResolveRecipientCoreAsync(
            string tokenOrEncoded, bool track, CancellationToken cancellationToken)
        {
            // Without the filter that hides the test SMS's stand-in recipient: its link must open the form too.
            IQueryable<CampaignRecipient> query = track
                ? _db.CampaignRecipients.IgnoreQueryFilters()
                : _db.CampaignRecipients.IgnoreQueryFilters().AsNoTracking();

            // A short code (nsdcpmkvy4.in/f/k7m2xq9bh4tw) is only looked up. Phones sometimes change the letter case, so it
            // is read in lower case, as stored. A short code is always the candidate's own link (agents get the encrypted
            // agent link), so "?src=agent" typed onto it cannot make a candidate's answers count as an agent's.
            if (ShortLinkCode.IsShortCode(tokenOrEncoded))
            {
                string code = ShortLinkCode.Normalize(tokenOrEncoded);
                return (await query.FirstOrDefaultAsync(r => r.Token == code, cancellationToken), null, false);
            }

            if (_links.TryUnprotect(
                    tokenOrEncoded, out int campaignId, out string referenceId, out string? channel, out bool linkIsAgent))
            {
                CampaignRecipient? encodedMatch = await query.FirstOrDefaultAsync(
                    r => r.CampaignId == campaignId && r.ReferenceId == referenceId, cancellationToken);

                if (encodedMatch is null)
                {
                    // The link itself is genuine and untampered — it decrypted with our
                    // own key — so a miss here means the recipient it names is gone:
                    // the campaign was deleted, or its recipients were cleared. Worth
                    // saying plainly, because it is indistinguishable from a bad URL
                    // at the endpoint.
                    _logger.LogWarning(
                        "Form link decoded to campaign {CampaignId} / reference {ReferenceId}, but no such recipient exists. "
                        + "The campaign or its recipients were most likely deleted after the link was issued.",
                        campaignId, referenceId);
                }

                return (encodedMatch, channel, linkIsAgent);
            }

            // A classic recipient token carries no channel and no agent marker.
            return (await query.FirstOrDefaultAsync(r => r.Token == tokenOrEncoded, cancellationToken), null, null);
        }

        public async Task<ServiceResult<FormMetadataResponse>> UploadAsync(
            UploadFormRequest request, int userId, CancellationToken cancellationToken = default)
        {
            if (request.File.Length == 0)
            {
                return ServiceResult<FormMetadataResponse>.Fail("The uploaded file is empty.", StatusCodes.Status400BadRequest);
            }

            if (request.File.Length > HtmlFormValidator.MaxBytes)
            {
                return ServiceResult<FormMetadataResponse>.Fail("The form template exceeds the 2 MB limit.", StatusCodes.Status400BadRequest);
            }

            // --- Filename: strip any path, allow a safe charset, require .html.
            string? safeName = SanitizeFileName(request.File.FileName);
            if (safeName is null)
            {
                return ServiceResult<FormMetadataResponse>.Fail("Invalid file name.", StatusCodes.Status400BadRequest);
            }
            if (!safeName.EndsWith(".html", StringComparison.OrdinalIgnoreCase))
            {
                return ServiceResult<FormMetadataResponse>.Fail("Only .html files are allowed.", StatusCodes.Status400BadRequest);
            }

            // --- Read + validate the HTML body-only content.
            string html;
            using (var reader = new StreamReader(request.File.OpenReadStream()))
            {
                html = await reader.ReadToEndAsync(cancellationToken);
            }

            // Restricted identifiers (Aadhaar, PAN, date of birth, bank/card details …)
            // may not be collected. The list comes from Forms:DisallowedFields when set,
            // otherwise the built-in default.
            string[]? disallowed = _configuration.GetSection("Forms:DisallowedFields").Get<string[]>();
            (bool ok, string? error) = HtmlFormValidator.Validate(html, disallowed is { Length: > 0 } ? disallowed : null);
            if (!ok)
            {
                return ServiceResult<FormMetadataResponse>.Fail(error!, StatusCodes.Status400BadRequest);
            }

            // --- Resolve target path under wwwroot/forms and guard against traversal.
            string formsDir = GetFormsDirectory();
            Directory.CreateDirectory(formsDir);
            string fullPath = Path.GetFullPath(Path.Combine(formsDir, safeName));
            if (!fullPath.StartsWith(formsDir + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            {
                return ServiceResult<FormMetadataResponse>.Fail("Invalid file path.", StatusCodes.Status400BadRequest);
            }

            // --- Never overwrite a version that a form uses. A file on disk with no form
            // (left by a delete before files were removed with their form) is replaced.
            if (await _db.Forms.AnyAsync(f => f.HtmlFile == safeName, cancellationToken))
            {
                return ServiceResult<FormMetadataResponse>.Fail(
                    $"A form template named '{safeName}' already exists. Upload a new version (e.g. -v2).",
                    StatusCodes.Status409Conflict);
            }
            if (System.IO.File.Exists(fullPath))
            {
                _logger.LogInformation("Replacing unused form template file {File}.", safeName);
            }

            await System.IO.File.WriteAllTextAsync(fullPath, html, cancellationToken);

            var form = new Form
            {
                FormName = request.FormName.Trim(),
                Description = request.Description?.Trim(),
                Version = request.Version?.Trim(),
                HtmlFile = safeName,
                IsActive = true,
                CreatedDate = DateTime.UtcNow,
                CreatedBy = userId > 0 ? userId : null,
            };

            _db.Forms.Add(form);
            await _db.SaveChangesAsync(cancellationToken);

            await _audit.LogAsync(userId, "UploadForm", nameof(Form), form.FormId.ToString(), cancellationToken);

            return ServiceResult<FormMetadataResponse>.Ok(Map(form), "Form uploaded.");
        }

        public async Task<ServiceResult<IReadOnlyList<FormMetadataResponse>>> GetFormsAsync(CancellationToken cancellationToken = default)
        {
            List<FormMetadataResponse> forms = await _db.Forms.AsNoTracking()
                .OrderByDescending(f => f.FormId)
                .Select(f => new FormMetadataResponse
                {
                    FormId = f.FormId,
                    FormName = f.FormName,
                    Description = f.Description,
                    Version = f.Version,
                    HtmlFile = f.HtmlFile,
                    IsActive = f.IsActive,
                    CreatedDate = f.CreatedDate,
                    CreatedBy = f.CreatedBy,
                })
                .ToListAsync(cancellationToken);

            return ServiceResult<IReadOnlyList<FormMetadataResponse>>.Ok(forms);
        }

        public async Task<ServiceResult<FormMetadataResponse>> GetFormAsync(int formId, CancellationToken cancellationToken = default)
        {
            Form? form = await _db.Forms.AsNoTracking().FirstOrDefaultAsync(f => f.FormId == formId, cancellationToken);
            return form is null
                ? ServiceResult<FormMetadataResponse>.Fail("Form not found.", StatusCodes.Status404NotFound)
                : ServiceResult<FormMetadataResponse>.Ok(Map(form));
        }

        public async Task<ServiceResult<FormMetadataResponse>> UpdateAsync(
            int formId, UpdateFormRequest request, int userId, CancellationToken cancellationToken = default)
        {
            Form? form = await _db.Forms.FirstOrDefaultAsync(f => f.FormId == formId, cancellationToken);
            if (form is null)
            {
                return ServiceResult<FormMetadataResponse>.Fail("Form not found.", StatusCodes.Status404NotFound);
            }

            form.FormName = request.FormName.Trim();
            form.Description = request.Description?.Trim();
            form.IsActive = request.IsActive;
            await _db.SaveChangesAsync(cancellationToken);

            await _audit.LogAsync(userId, "UpdateForm", nameof(Form), formId.ToString(), cancellationToken);
            return ServiceResult<FormMetadataResponse>.Ok(Map(form), "Form updated.");
        }

        public async Task<ServiceResult<string>> DeleteAsync(int formId, int userId, CancellationToken cancellationToken = default)
        {
            Form? form = await _db.Forms.FirstOrDefaultAsync(f => f.FormId == formId, cancellationToken);
            if (form is null)
            {
                return ServiceResult<string>.Fail("Form not found.", StatusCodes.Status404NotFound);
            }

            // A form referenced by a campaign must remain so old campaigns keep working.
            if (await _db.Campaigns.AnyAsync(c => c.FormId == formId, cancellationToken))
            {
                return ServiceResult<string>.Fail(
                    "This form is used by one or more campaigns and cannot be deleted.", StatusCodes.Status409Conflict);
            }

            _db.Forms.Remove(form);
            await _db.SaveChangesAsync(cancellationToken);

            // Remove the HTML file too, so the same file name can be uploaded again.
            // No campaign uses this form (checked above), so no link can need the file.
            if (!await _db.Forms.AnyAsync(f => f.HtmlFile == form.HtmlFile, cancellationToken))
            {
                DeleteTemplateFile(form.HtmlFile);
            }

            await _audit.LogAsync(userId, "DeleteForm", nameof(Form), formId.ToString(), cancellationToken);
            return ServiceResult<string>.Ok("Form deleted.", "Form deleted.");
        }

        public async Task RecordOpenAsync(string token, string? userAgent, int? screenWidth, int? screenHeight, bool? touch,
            CancellationToken cancellationToken = default)
        {
            // A link value is at most a few hundred characters; anything longer is not one of ours.
            if (string.IsNullOrWhiteSpace(token) || token.Length > 400)
            {
                return;
            }

            try
            {
                // The core lookup: an expired link still shows that the candidate tried to open it.
                (CampaignRecipient? recipient, _, bool? linkIsAgent) =
                    await ResolveRecipientCoreAsync(token, track: false, cancellationToken);

                // The agent's copy is opened on the agent's own computer, which says nothing about the candidate.
                if (recipient is null || linkIsAgent == true || TestRecipient.Is(recipient.ReferenceId))
                {
                    return;
                }

                string? summary = ClientPrivacy.SummariseUserAgent(userAgent);
                if (summary == "Bot")
                {
                    return;
                }

                string group = DeviceGroup.Classify(summary, screenWidth, screenHeight, touch);
                DateTime now = DateTime.UtcNow;

                int updated = await _db.FormOpens
                    .Where(o => o.CampaignId == recipient.CampaignId
                                && o.ReferenceId == recipient.ReferenceId
                                && o.DeviceGroup == group)
                    .ExecuteUpdateAsync(s => s
                        .SetProperty(o => o.OpenCount, o => o.OpenCount + 1)
                        .SetProperty(o => o.LastOpenedDate, now)
                        .SetProperty(o => o.UserAgent, summary), cancellationToken);

                if (updated == 0)
                {
                    _db.FormOpens.Add(new FormOpen
                    {
                        CampaignId = recipient.CampaignId,
                        ReferenceId = recipient.ReferenceId,
                        DeviceGroup = group,
                        UserAgent = summary,
                        OpenCount = 1,
                        FirstOpenedDate = now,
                        LastOpenedDate = now,
                    });

                    try
                    {
                        await _db.SaveChangesAsync(cancellationToken);
                    }
                    catch (DbUpdateException)
                    {
                        // The same open arrived twice at once and the other request wrote the row first: nothing lost.
                        _db.ChangeTracker.Clear();
                    }
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Counting opens must never get in the way of the form itself.
                _logger.LogWarning(ex, "Could not record a form link open.");
            }
        }

        public async Task<ServiceResult<string>> OptOutAsync(string token, CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(token))
            {
                return ServiceResult<string>.Fail("A link is required.", StatusCodes.Status400BadRequest);
            }

            // The core lookup, not the wrapper: link expiry must never stop someone withdrawing.
            (CampaignRecipient? recipient, _, _) = await ResolveRecipientCoreAsync(token, track: false, cancellationToken);
            if (recipient is null)
            {
                return ServiceResult<string>.Fail("Invalid link.", StatusCodes.Status404NotFound);
            }

            // The link of a test SMS stands for no candidate, so there is nobody to put on the list.
            if (TestRecipient.Is(recipient.ReferenceId))
            {
                return ServiceResult<string>.Ok("done", "This was a test link, so nothing was recorded.");
            }

            ServiceResult<DTOs.Suppressions.SuppressionResponse> added =
                await _suppressions.AddFromCandidateAsync(recipient.ReferenceId, cancellationToken);
            if (!added.Success)
            {
                _logger.LogWarning("Opt-out could not be recorded for recipient {RecipientId}: {Message}",
                    recipient.CampaignRecipientId, added.Message);
                return ServiceResult<string>.Fail("We could not record your request. Please try again.", StatusCodes.Status500InternalServerError);
            }

            // The answer is the same whether or not they were already on the list.
            return ServiceResult<string>.Ok("done", "You will not be contacted again by this programme.");
        }

        public async Task<ServiceResult<FormTokenResponse>> GetByTokenAsync(string token, CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(token))
            {
                return ServiceResult<FormTokenResponse>.Fail("A token is required.", StatusCodes.Status400BadRequest);
            }

            (CampaignRecipient? recipient, _, bool? tokenLinkIsAgent) = await ResolveRecipientAsync(token, track: false, cancellationToken);
            if (recipient is null)
            {
                return ServiceResult<FormTokenResponse>.Fail("Invalid or expired link.", StatusCodes.Status404NotFound);
            }

            var info = await _db.Campaigns.AsNoTracking()
                .Where(c => c.CampaignId == recipient.CampaignId)
                .Select(c => new
                {
                    c.CampaignId,
                    c.CampaignName,
                    c.FormId,
                    FormName = c.Form != null ? c.Form.FormName : null,
                    HtmlFile = c.Form != null ? c.Form.HtmlFile : null,
                    FormActive = c.Form != null && c.Form.IsActive,
                })
                .FirstOrDefaultAsync(cancellationToken);

            if (info is null || info.FormId is null || string.IsNullOrWhiteSpace(info.HtmlFile) || !info.FormActive)
            {
                return ServiceResult<FormTokenResponse>.Fail(
                    "No active form is assigned to this campaign.", StatusCodes.Status404NotFound);
            }

            // Pre-fill: resolve the candidate's known fields from SIDH (never stored,
            // phone excluded) so the app can populate matching form inputs. Best-effort.
            var prefill = new Dictionary<string, string>();
            if (!recipient.FormSubmitted)
            {
                try
                {
                    SidhCandidate? candidate = await _sidh.GetCandidateByReferenceIdAsync(recipient.ReferenceId, cancellationToken);
                    if (candidate is not null)
                    {
                        AddIfPresent(prefill, "CandidateName", candidate.FullName);
                        AddIfPresent(prefill, "State", candidate.State);
                        AddIfPresent(prefill, "Gender", candidate.Gender);
                        AddIfPresent(prefill, "ReferenceId", candidate.ReferenceId);

                        // Named in the clause 7 instrument's question text via
                        // {{TrainingPartner}} / {{JobRole}}. Only the tokens a form
                        // actually uses are sent — this dictionary crosses the wire,
                        // so it stays the minimum the templates need.
                        AddIfPresent(prefill, "TrainingPartner", candidate.TrainingPartner);
                        AddIfPresent(prefill, "JobRole", candidate.Course);

                        // {{ProgrammeName}} has no source: SIDH does not carry it and
                        // clause 7.2 does not list it. Supplied as a visible placeholder
                        // rather than left unresolved, because an unresolved token is
                        // rendered as nothing — which turns Q2 into "training under at
                        // <partner>" and reads as a bug instead of an open question.
                        // Replace with the real value once the Client confirms it.
                        prefill["ProgrammeName"] = "[Programme Name — pending Client input]";
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Prefill lookup from SIDH failed for reference {ReferenceId}.", recipient.ReferenceId);
                }
            }

            return ServiceResult<FormTokenResponse>.Ok(new FormTokenResponse
            {
                CampaignId = info.CampaignId,
                CampaignName = info.CampaignName,
                FormId = info.FormId.Value,
                FormName = info.FormName ?? string.Empty,
                HtmlFile = info.HtmlFile!,
                Language = recipient.Language,
                AlreadySubmitted = recipient.FormSubmitted,
                IsAgentLink = tokenLinkIsAgent == true,
                Prefill = prefill,
            });
        }

        public async Task<ServiceResult<long>> SubmitAsync(
            SubmitFormRequest request, string? ipAddress, string? userAgent, CancellationToken cancellationToken = default)
        {
            (CampaignRecipient? recipient, string? linkChannel, bool? linkIsAgent) =
                await ResolveRecipientAsync(request.Token, track: true, cancellationToken);
            if (recipient is null)
            {
                return ServiceResult<long>.Fail("Invalid or expired link.", StatusCodes.Status404NotFound);
            }

            // Consent must be given to submit (CON-01). Off until the web application that shows the consent line is
            // live (Consent:Enforce), otherwise the old page, which cannot send it, would be refused.
            // An interaction that ends early (a wrong number, training not confirmed) is not an agreement to anything, so it
            // is never held up for consent: the person must be able to close it.
            bool endsEarly = ResponseDisposition.IsTerminal(ResponseDisposition.Normalize(request.Disposition) ?? ResponseDisposition.Completed);
            if (!request.ConsentGiven && !endsEarly && _configuration.GetValue("Consent:Enforce", false))
            {
                return ServiceResult<long>.Fail(
                    "Please confirm that you agree to your answers being used for this programme before you submit.",
                    StatusCodes.Status400BadRequest);
            }

            // The link of a test SMS: the operator is trying the form. Nothing is saved, so it never counts as a response.
            if (TestRecipient.Is(recipient.ReferenceId))
            {
                return ServiceResult<long>.Ok(0, "Thank you. This was a test link, so the answers were not saved.");
            }

            var campaignInfo = await _db.Campaigns.AsNoTracking()
                .Where(c => c.CampaignId == recipient.CampaignId)
                .Select(c => new { c.FormId, c.Channel, c.CampaignName, FormName = c.Form != null ? c.Form.FormName : null })
                .FirstOrDefaultAsync(cancellationToken);

            int? formId = campaignInfo?.FormId;

            // Channel detection: the encrypted link carries the channel it was minted
            // for, so it stays accurate even if the campaign is edited afterwards.
            // Classic tokens and pre-channel links fall back to the campaign's own.
            string? channel = CampaignChannel.Normalize(linkChannel)
                ?? linkChannel?.Trim()
                ?? campaignInfo?.Channel;

            // Source identification. The agent marker is SEALED INSIDE the link, so
            // the server decides who submitted — a candidate and an agent are given
            // two different codes for the same campaign and reference.
            //
            // request.Source ("agent", from a "?src=agent" query string) is honoured
            // only as a fallback, for links minted before the marker existed — those
            // carry none, so linkIsAgent is null. It is deliberately NOT trusted for
            // current links: a value the caller can type is a value the caller can
            // forge, and anyone holding a candidate link could otherwise have their
            // own submission recorded as agent-assisted.
            //
            // agentId / callId still come from the request: they are the dialer's
            // screen-pop placeholders, and only reach us that way.
            bool isAgent = linkIsAgent
                ?? string.Equals(request.Source?.Trim(), "agent", StringComparison.OrdinalIgnoreCase);

            // How the interaction ended (agreement clause 7). An unrecognised code is
            // recorded as Completed rather than rejected — the candidate's answers are
            // worth more than the label on them, and only a known code may ever reduce
            // a response count.
            string disposition = ResponseDisposition.Normalize(request.Disposition)
                ?? ResponseDisposition.Completed;

            // Region for reporting: resolve the candidate's state from SIDH (live)
            // and store its States.StateId — the id, never the name, is the key.
            // Best-effort: a SIDH outage or unknown state must not block submission.
            int? stateId = null;
            try
            {
                SidhCandidate? candidate = await _sidh.GetCandidateByReferenceIdAsync(recipient.ReferenceId, cancellationToken);

                // SIDH now reports the id directly — prefer it, but verify it exists in
                // our States table so an unknown id can't break the FK. Fall back to
                // resolving the state name for older SIDH payloads without a stateId.
                if (candidate?.StateId is int sidhStateId
                    && await _db.States.AnyAsync(s => s.StateId == sidhStateId, cancellationToken))
                {
                    stateId = sidhStateId;
                }
                else if (!string.IsNullOrWhiteSpace(candidate?.State))
                {
                    string stateName = candidate.State.Trim();
                    stateId = await _db.States
                        .Where(s => s.StateName == stateName)
                        .Select(s => (int?)s.StateId)
                        .FirstOrDefaultAsync(cancellationToken);
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "State resolution failed during form submission for reference {ReferenceId}.", recipient.ReferenceId);
            }

            var header = new FormResponse
            {
                CampaignId = recipient.CampaignId,
                FormId = formId,
                ReferenceId = recipient.ReferenceId,
                Token = recipient.Token,
                SubmittedDate = DateTime.UtcNow,
                // Data minimisation: keep the network, not the device. The address is cut to its
                // network part and the User-Agent to "browser/OS/device"; that is enough to spot
                // abuse from one place and to debug a form that fails on one kind of phone.
                IpAddress = ClientPrivacy.TruncateIp(ipAddress),
                UserAgent = ClientPrivacy.SummariseUserAgent(userAgent),
                SubmittedBy = isAgent ? "Agent" : "Candidate",
                Disposition = disposition,
                Channel = channel,
                AgentId = isAgent ? request.AgentId?.Trim() : null,
                CallId = isAgent ? request.CallId?.Trim() : null,
                // What the form was actually filled in. Falls back to the language the
                // message was sent in when the client didn't report a selection.
                Language = string.IsNullOrWhiteSpace(request.Language)
                    ? recipient.Language
                    : request.Language.Trim(),
                StateId = stateId,
                NoticeVersion = string.IsNullOrWhiteSpace(request.NoticeVersion) ? null : request.NoticeVersion.Trim(),
            };

            foreach (KeyValuePair<string, string?> pair in request.Values)
            {
                if (string.IsNullOrWhiteSpace(pair.Key))
                {
                    continue;
                }

                string name = pair.Key.Trim();
                header.FormResponseDetails.Add(new FormResponseDetail
                {
                    FieldName = name.Length > FieldNameMaxLength ? name[..FieldNameMaxLength] : name,
                    FieldValue = pair.Value,
                });
            }

            _db.FormResponses.Add(header);

            // Close the recipient lifecycle. This flag means "interaction closed — do
            // not contact again", which is correct for a wrong number too, so it is
            // set for terminal dispositions as well. It is deliberately NOT the same
            // question as "did we get a response": reporting asks that of Disposition.
            recipient.FormSubmitted = true;
            recipient.SubmittedDate = DateTime.UtcNow;

            // The answers and the consent that goes with them are saved together or not at all: a submission must never
            // exist without the evidence of what the person agreed to.
            //
            // The block runs through the retry strategy, so a brief database fault (most often while connecting, before
            // anything is written) retries it. Once the answers have been saved, EF marks them as saved; a fault after that
            // rolls the transaction back, and running the block again would skip the answers and keep only the consent.
            // So a retry is allowed only while nothing has been saved, and otherwise the submission fails and is sent again.
            bool answersSaved = false;
            IExecutionStrategy strategy = _db.Database.CreateExecutionStrategy();
            await strategy.ExecuteAsync(async () =>
            {
                if (answersSaved)
                {
                    throw new InvalidOperationException("The database connection was lost while saving a form submission; it was not saved.");
                }

                await using var tx = await _db.Database.BeginTransactionAsync(cancellationToken);
                await _db.SaveChangesAsync(cancellationToken);
                answersSaved = true;

                if (request.ConsentGiven)
                {
                    await _consent.RecordAsync(new DTOs.Consent.ConsentEntry
                    {
                        ReferenceId = recipient.ReferenceId,
                        CampaignId = recipient.CampaignId,
                        FormId = formId,
                        ResponseId = header.ResponseId,
                        Event = Helpers.ConsentChain.Given,
                        // Worded from the database, not from anything the caller sent.
                        Purpose = $"Use of the answers to the form \"{campaignInfo?.FormName ?? "(form)"}\" for the programme \"{campaignInfo?.CampaignName ?? "(campaign)"}\"",
                        NoticeVersion = header.NoticeVersion,
                        Method = isAgent ? "AgentOnCall" : "FormCheckbox",
                        Channel = channel,
                    }, cancellationToken);
                }

                await tx.CommitAsync(cancellationToken);
            });

            await _audit.LogAsync(
                null,
                ResponseDisposition.IsTerminal(disposition) ? "FormClosed" : "FormSubmitted",
                nameof(FormResponse), header.ResponseId.ToString(), cancellationToken);
            return ServiceResult<long>.Ok(header.ResponseId, "Form submitted successfully.");
        }

        public async Task<ServiceResult<string>> GetTemplateHtmlAsync(string fileName, CancellationToken cancellationToken = default)
        {
            string? safeName = SanitizeFileName(fileName);
            if (safeName is null || !safeName.EndsWith(".html", StringComparison.OrdinalIgnoreCase))
            {
                return ServiceResult<string>.Fail("Invalid file name.", StatusCodes.Status400BadRequest);
            }

            string formsDir = GetFormsDirectory();
            string fullPath = Path.GetFullPath(Path.Combine(formsDir, safeName));
            if (!fullPath.StartsWith(formsDir + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
                || !System.IO.File.Exists(fullPath))
            {
                // Diagnostic: surfaces the exact directory searched, so a path/config
                // mismatch (e.g. a stale DevelopmentPath) is obvious in the logs.
                _logger.LogWarning("Form template '{File}' not found. Looked in: {Directory}", safeName, formsDir);
                return ServiceResult<string>.Fail("Form template not found.", StatusCodes.Status404NotFound);
            }

            string html = await System.IO.File.ReadAllTextAsync(fullPath, cancellationToken);
            return ServiceResult<string>.Ok(html);
        }

        // --------------------------------------------------------------- Helpers

        /// <summary>Adds a trimmed value to the prefill map when it isn't null/blank.</summary>
        private static void AddIfPresent(Dictionary<string, string> map, string key, string? value)
        {
            if (!string.IsNullOrWhiteSpace(value))
            {
                map[key] = value.Trim();
            }
        }

        /// <summary>
        /// Deletes a template file from the forms folder. Ignores names that leave the folder.
        /// A failure is logged and does not fail the form delete.
        /// </summary>
        private void DeleteTemplateFile(string? fileName)
        {
            if (string.IsNullOrWhiteSpace(fileName))
            {
                return;
            }

            try
            {
                string formsDir = GetFormsDirectory();
                string fullPath = Path.GetFullPath(Path.Combine(formsDir, fileName));
                if (fullPath.StartsWith(formsDir + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
                    && System.IO.File.Exists(fullPath))
                {
                    System.IO.File.Delete(fullPath);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _logger.LogWarning(ex, "Could not delete form template file {File}.", fileName);
            }
        }

        private string GetFormsDirectory()
        {
            // Development (running on localhost): use the configured local directory
            // if one is set. Production always uses wwwroot/forms.
            //
            // An absolute path is used as-is; a relative path (e.g. "..\\form-templates")
            // resolves against the project root, so it reliably points at the parent
            // directory regardless of the process's current working directory.
            if (_env.IsDevelopment() && !string.IsNullOrWhiteSpace(_storage.DevelopmentPath))
            {
                string configured = _storage.DevelopmentPath;
                string resolved = Path.IsPathRooted(configured)
                    ? configured
                    : Path.Combine(_env.ContentRootPath, configured);
                return Path.GetFullPath(resolved);
            }

            string webRoot = string.IsNullOrWhiteSpace(_env.WebRootPath)
                ? Path.Combine(_env.ContentRootPath, "wwwroot")
                : _env.WebRootPath;
            return Path.GetFullPath(Path.Combine(webRoot, FormsFolder));
        }

        /// <summary>Strips any directory component and rejects anything outside a safe charset.</summary>
        private static string? SanitizeFileName(string? fileName)
        {
            if (string.IsNullOrWhiteSpace(fileName))
            {
                return null;
            }

            string bare = Path.GetFileName(fileName.Trim());
            if (string.IsNullOrWhiteSpace(bare) || bare.Contains("..") || !SafeFileName().IsMatch(bare))
            {
                return null;
            }

            return bare;
        }

        private static FormMetadataResponse Map(Form form) => new()
        {
            FormId = form.FormId,
            FormName = form.FormName,
            Description = form.Description,
            Version = form.Version,
            HtmlFile = form.HtmlFile,
            IsActive = form.IsActive,
            CreatedDate = form.CreatedDate,
            CreatedBy = form.CreatedBy,
        };

        [GeneratedRegex(@"^[A-Za-z0-9._-]+$")]
        private static partial Regex SafeFileName();
    }
}
