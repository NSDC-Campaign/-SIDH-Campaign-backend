using System.Text.Json;
using Microsoft.Extensions.Options;
using SIDH_Api.Integrations.Dialer;

namespace SIDH_Api.Integrations.Smartflo
{
    /// <summary>
    /// Feeds a SIDH campaign's candidates to Smartflo's outbound dialer. For each SIDH campaign it keeps one lead list
    /// (found by name, created when missing), adds the candidates to it in batches, and, if asked, attaches the list to
    /// the dialer campaign that the operator created in the Smartflo portal.
    ///
    /// Lead columns: field_0 is the phone number; the reference ID, the two form link codes and the SIDH campaign number
    /// travel in the custom fields field_5 to field_8 (see <see cref="SmartfloSettings.ListFields"/>). No name, e-mail or address is sent.
    /// </summary>
    public class SmartfloDialerClient : IDialerClient
    {
        private readonly SmartfloApi _api;
        private readonly SmartfloSettings _settings;
        private readonly ILogger<SmartfloDialerClient> _logger;

        // For the life of this client, which is one request (one push call): the lead list of each SIDH campaign, and
        // what attaching it to the dialer campaign came to. See EnsureListAsync and UploadBatchAsync.
        private readonly Dictionary<int, string> _listIds = new();
        private readonly Dictionary<string, AttachState> _attachNotes = new(StringComparer.Ordinal);

        /// <summary>How many batches of one push call may try to attach the list after it failed for a passing reason.</summary>
        private const int MaxAttachAttempts = 3;

        /// <summary>What attaching came to: the note for the operator, whether it is settled (no point trying again), and how many tries it took.</summary>
        private sealed record AttachState(string Note, bool Settled, int Attempts);

        public SmartfloDialerClient(SmartfloApi api, IOptions<SmartfloSettings> settings, ILogger<SmartfloDialerClient> logger)
        {
            _api = api;
            _settings = settings.Value;
            _logger = logger;
        }

        public string ProviderName => DialerSettings.Smartflo;

        public bool IsConfigured => _api.IsConfigured;

        public int BatchSize => _settings.BatchSize > 0 ? _settings.BatchSize : 200;

        public TimeSpan MinimumGap => TimeSpan.FromSeconds(1d / (_settings.RequestsPerSecond > 0 ? _settings.RequestsPerSecond : 2));

        public string CampaignReferenceHelp => "the ID of the dialer campaign created in the Smartflo portal";

        public async Task<DialerUploadResult> UploadBatchAsync(DialerBatch batch, CancellationToken cancellationToken = default)
        {
            if (!IsConfigured)
            {
                return DialerUploadResult.Rejected("Smartflo credentials are not configured (Smartflo__ApiToken, or Smartflo__Email and Smartflo__Password).", batch.Leads.Count);
            }

            if (batch.Leads.Count == 0)
            {
                return DialerUploadResult.Rejected("No rows to upload.", 0);
            }

            // By default only the link codes are sent: the dialer campaign's Screen Pop-Up URL in the portal puts the
            // site address in front (https://<site>/form/ + the AgentForm field). SendFullFormLinks sends whole links
            // instead, which needs the site address here.
            string prefix = string.Empty;
            if (_settings.SendFullFormLinks)
            {
                if (string.IsNullOrWhiteSpace(batch.FormLinkBase))
                {
                    return DialerUploadResult.Rejected("The form links cannot be built: App:PublicBaseUrl is not configured.", batch.Leads.Count);
                }

                prefix = batch.FormLinkBase;
            }

            try
            {
                (string? listId, string? listError) = await EnsureListAsync(batch, cancellationToken);
                if (listId is null)
                {
                    return DialerUploadResult.Rejected(listError ?? "Could not find or create the Smartflo lead list.", batch.Leads.Count);
                }

                var rows = batch.Leads.Select(l =>
                {
                    var row = new Dictionary<string, string>
                    {
                        [_settings.PhoneField] = l.PhoneNumber,
                        [_settings.ReferenceField] = l.ReferenceId,
                        [_settings.AgentUrlField] = prefix + l.AgentUrl,
                    };

                    // The candidate's own link code; nothing in Smartflo uses it yet, so it can be switched off by
                    // emptying CandidateUrlField (the list keeps the column, so it can be switched on again later).
                    if (!string.IsNullOrWhiteSpace(_settings.CandidateUrlField))
                    {
                        row[_settings.CandidateUrlField] = prefix + l.CandidateUrl;
                    }

                    // The SIDH campaign number, read back from call events to tie each call to the right SIDH campaign.
                    if (!string.IsNullOrWhiteSpace(_settings.CampaignField))
                    {
                        row[_settings.CampaignField] = batch.CampaignId.ToString(System.Globalization.CultureInfo.InvariantCulture);
                    }

                    return row;
                }).ToList();

                SmartfloResponse upload = await _api.SendAsync(
                    HttpMethod.Post,
                    string.Format(_settings.BulkLeadsPath, Uri.EscapeDataString(listId)),
                    new { data = rows, duplicate_option = _settings.DuplicateOption },
                    cancellationToken);

                if (!upload.Succeeded)
                {
                    // The response is described, never echoed: it could contain a number from the request.
                    _logger.LogError("Smartflo rejected a bulk upload of {Rows} lead(s) to list {List}: {Reason}", batch.Leads.Count, listId, upload.Describe());
                    return DialerUploadResult.Rejected("Smartflo rejected the upload (" + upload.Describe() + ").", batch.Leads.Count);
                }

                string? batchId = null;
                using (JsonDocument? doc = SmartfloJson.TryParse(upload.Body))
                {
                    if (doc is not null)
                    {
                        batchId = SmartfloJson.FirstString(doc.RootElement, "batch_id", "batchId", "id");
                    }
                }

                // The list is attached (or the reason it is not explained) once per push call, not once per batch: each
                // check is two or three more requests to Smartflo, at its limit of a couple per second.
                // Only a settled outcome is kept: after a passing failure (a 429, a 5xx, a timeout) the next batch tries
                // again, up to MaxAttachAttempts times in one push call.
                string attachKey = batch.ProviderCampaign + "|" + listId;
                _attachNotes.TryGetValue(attachKey, out AttachState? state);
                string note;
                if (state is not null && (state.Settled || state.Attempts >= MaxAttachAttempts))
                {
                    note = state.Note;
                }
                else
                {
                    (note, bool settled) = await TryAttachOrExplainAsync(batch, listId, cancellationToken);
                    _attachNotes[attachKey] = new AttachState(note, settled, (state?.Attempts ?? 0) + 1);
                }

                _logger.LogInformation("Smartflo accepted {Rows} lead(s) for list {List} (SIDH campaign {CampaignId}).", batch.Leads.Count, listId, batch.CampaignId);

                // Smartflo has taken the rows once it answers success. It may return a batch id, kept for reference, but it
                // never reports back on it (no callback, and no documented status endpoint), so the upload is complete now:
                // waiting for a report would leave it "Queued" for ever.
                return DialerUploadResult.Accepted(batchId, batch.Leads.Count, completesLater: false, note);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogError(ex, "Smartflo upload failed for SIDH campaign {CampaignId} ({Rows} row(s)).", batch.CampaignId, batch.Leads.Count);
                return DialerUploadResult.Rejected(ex is InvalidOperationException ? ex.Message : "Could not reach Smartflo.", batch.Leads.Count);
            }
        }

        /// <summary>
        /// "SIDHC" + the campaign number. Smartflo refuses names with special characters (it rejected "SIDH-C1153"), so a
        /// configured prefix keeps only its letters and digits.
        /// </summary>
        public string ListNameFor(int campaignId) =>
            new string((_settings.ListNamePrefix ?? string.Empty).Where(char.IsAsciiLetterOrDigit).ToArray()) + campaignId;

        private async Task<(string? Id, string? Error)> EnsureListAsync(DialerBatch batch, CancellationToken cancellationToken)
        {
            // Found once per push call: a call uploads many batches to the same list. The client lives for one request,
            // so a list deleted in the portal is looked up afresh by the next push.
            if (_listIds.TryGetValue(batch.CampaignId, out string? known))
            {
                return (known, null);
            }

            (string? Id, string? Error) found = await FindOrCreateListAsync(batch, cancellationToken);
            if (found.Id is not null)
            {
                _listIds[batch.CampaignId] = found.Id;
            }

            return found;
        }

        private async Task<(string? Id, string? Error)> FindOrCreateListAsync(DialerBatch batch, CancellationToken cancellationToken)
        {
            string name = ListNameFor(batch.CampaignId);

            string? id = await FindListIdAsync(name, cancellationToken);
            if (id is not null)
            {
                return (id, null);
            }

            SmartfloResponse created = await _api.SendAsync(HttpMethod.Post, _settings.ListPath, new
            {
                name,
                description = $"SIDH campaign {batch.CampaignId}: {Clip(batch.CampaignName, 100)}",
                field = _settings.ListFields,
                enable_outbound_based_skill = "0",
            }, cancellationToken);

            if (!created.Succeeded)
            {
                _logger.LogError("Smartflo refused to create lead list {Name}: {Reason}", name, created.Describe());
                return (null, "Smartflo refused to create the lead list (" + created.Describe() + ").");
            }

            // The create call is documented to answer only success and a message, so the id is read from it if present
            // and otherwise found by listing the lists again.
            using (JsonDocument? doc = SmartfloJson.TryParse(created.Body))
            {
                string? fromResponse = doc is null ? null : SmartfloJson.FirstString(doc.RootElement, "list_id", "id", "_id");
                if (fromResponse is not null)
                {
                    return (fromResponse, null);
                }
            }

            id = await FindListIdAsync(name, cancellationToken);
            return id is not null
                ? (id, null)
                : (null, $"The lead list {name} was created in Smartflo but its id could not be found. Check the list in the Smartflo portal.");
        }

        private async Task<string?> FindListIdAsync(string name, CancellationToken cancellationToken)
        {
            SmartfloResponse lists = await _api.SendAsync(HttpMethod.Get, _settings.ListsPath, null, cancellationToken);
            if (!lists.Succeeded)
            {
                throw new InvalidOperationException("Smartflo could not list the lead lists (" + lists.Describe() + ").");
            }

            using JsonDocument? doc = SmartfloJson.TryParse(lists.Body);
            if (doc is null)
            {
                return null;
            }

            foreach (JsonElement item in SmartfloJson.Items(doc.RootElement))
            {
                string? itemName = SmartfloJson.FirstString(item, "name", "list_name");
                if (string.Equals(itemName, name, StringComparison.OrdinalIgnoreCase))
                {
                    return SmartfloJson.FirstString(item, "id", "list_id", "_id", "unique_id");
                }
            }

            return null;
        }

        /// <summary>
        /// Runs <see cref="AttachOrExplainAsync"/> after Smartflo has already taken the rows, so an error here must not
        /// turn the batch into a failure (it would be pushed again and the leads duplicated): it becomes a note instead.
        /// </summary>
        private async Task<(string Note, bool Settled)> TryAttachOrExplainAsync(DialerBatch batch, string listId, CancellationToken cancellationToken)
        {
            try
            {
                return await AttachOrExplainAsync(batch, listId, cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning(ex, "Attaching list {List} to Smartflo dialer campaign {Campaign} failed after the leads were uploaded.", listId, batch.ProviderCampaign);
                return ($"The leads were uploaded, but the list could not be attached to dialer campaign {batch.ProviderCampaign} (Smartflo could not be reached). " + ManualAttachNote(batch), false);
            }
        }

        private string ManualAttachNote(DialerBatch batch) =>
            $"In the Smartflo portal, make sure the lead list {ListNameFor(batch.CampaignId)} is attached to dialer campaign {batch.ProviderCampaign}, then start the campaign.";

        /// <summary>
        /// Attaches the list to the dialer campaign when that is switched on; otherwise says what the operator does in the portal.
        /// Settled is false only for passing failures (a refused or unanswered request), which are worth trying again.
        /// </summary>
        private async Task<(string Note, bool Settled)> AttachOrExplainAsync(DialerBatch batch, string listId, CancellationToken cancellationToken)
        {
            string manual = ManualAttachNote(batch);

            if (!_settings.AutoAttachList)
            {
                return (manual, true);
            }

            string listName = ListNameFor(batch.CampaignId);
            string campaignPath = string.Format(_settings.DialerCampaignPath, Uri.EscapeDataString(batch.ProviderCampaign));

            // 1. Read the campaign as it is now: its name (the update needs it) and the lead lists already attached, which
            //    must be sent back, since Smartflo's update takes the whole list of lists.
            SmartfloResponse before = await _api.SendAsync(HttpMethod.Get, campaignPath, null, cancellationToken);
            if (!before.Succeeded)
            {
                _logger.LogWarning("Could not read Smartflo dialer campaign {Campaign} before attaching list {List}: {Reason}", batch.ProviderCampaign, listId, before.Describe());
                return ($"Could not read dialer campaign {batch.ProviderCampaign} ({before.Describe()}), so the list was not attached. " + manual, false);
            }

            string? name;
            List<AttachedList>? lists;
            Dictionary<string, string> settingsBefore;
            using (JsonDocument? doc = SmartfloJson.TryParse(before.Body))
            {
                JsonElement? campaign = doc is null ? null : SmartfloCampaignLists.Campaign(doc.RootElement);
                name = campaign is null ? null : SmartfloCampaignLists.Name(campaign.Value);
                lists = campaign is null ? null : SmartfloCampaignLists.Lists(campaign.Value);
                settingsBefore = campaign is null ? new() : SmartfloCampaignLists.Settings(campaign.Value);
            }

            if (name is null || lists is null)
            {
                // Without the current lists, an update could drop the campaign's other lists: change nothing.
                _logger.LogWarning("Smartflo dialer campaign {Campaign}: name or lead lists not found in its details; list {List} not attached.", batch.ProviderCampaign, listId);
                return ($"The current lead lists of dialer campaign {batch.ProviderCampaign} could not be read, so nothing was changed. " + manual, true);
            }

            AttachedList? ours = lists.FirstOrDefault(l => l.ListId == listId);
            if (ours is { Status: 1 })
            {
                return ($"The lead list {listName} is attached to dialer campaign {batch.ProviderCampaign}. Start the campaign in the Smartflo portal if it is not running.", true);
            }

            int otherActive = lists.Count(l => l.Status == 1 && l.ListId != listId);
            if (otherActive >= SmartfloCampaignLists.MaxActiveLists)
            {
                return ($"Dialer campaign {batch.ProviderCampaign} already has {otherActive} active lead lists (Smartflo's maximum is {SmartfloCampaignLists.MaxActiveLists}), so {listName} was not attached. Deactivate one, then attach {listName} in the Smartflo portal.", true);
            }

            // 2. Send the same lists back with ours added (or switched on), and the campaign's own name. Nothing else.
            var map = lists.Where(l => l.ListId != listId).Append(new AttachedList(listId, 1))
                .Select(l => new { list_id = long.TryParse(l.ListId, out long n) ? (object)n : l.ListId, list_status = l.Status })
                .ToList();

            SmartfloResponse attach = await _api.SendAsync(HttpMethod.Put, campaignPath, new { name, lead_list_map = map }, cancellationToken);
            if (!attach.Succeeded)
            {
                _logger.LogWarning("Smartflo would not attach list {List} to dialer campaign {Campaign}: {Reason}", listId, batch.ProviderCampaign, attach.Describe());
                return ("Smartflo would not attach the list automatically (" + attach.Describe() + "). " + manual, false);
            }

            // 3. Read it again: is the list on, and did anything other than the lead lists change? Smartflo does not say
            //    whether its update keeps the settings it is not sent, so this is checked rather than assumed.
            SmartfloResponse after = await _api.SendAsync(HttpMethod.Get, campaignPath, null, cancellationToken);
            using (JsonDocument? doc = after.Succeeded ? SmartfloJson.TryParse(after.Body) : null)
            {
                JsonElement? campaign = doc is null ? null : SmartfloCampaignLists.Campaign(doc.RootElement);
                if (campaign is null)
                {
                    // The update went through; the next batch's read will find the list on (settled) or not.
                    return ($"The lead list {listName} was sent to dialer campaign {batch.ProviderCampaign}, but the campaign could not be read back to confirm. Check it in the Smartflo portal.", false);
                }

                List<string> changed = SmartfloCampaignLists.Changed(settingsBefore, SmartfloCampaignLists.Settings(campaign.Value));
                if (changed.Count > 0)
                {
                    _logger.LogWarning("Attaching list {List} changed other settings of Smartflo dialer campaign {Campaign}: {Settings}", listId, batch.ProviderCampaign, string.Join(", ", changed));
                    return ($"The lead list {listName} was attached to dialer campaign {batch.ProviderCampaign}, but Smartflo also changed these campaign settings: {string.Join(", ", changed.Take(10))}. Check the campaign in the Smartflo portal before starting it.", true);
                }

                bool on = SmartfloCampaignLists.Lists(campaign.Value)?.Any(l => l.ListId == listId && l.Status == 1) == true;
                return on
                    ? ($"The lead list {listName} was attached to dialer campaign {batch.ProviderCampaign}. Start the campaign in the Smartflo portal if it is not running.", true)
                    : ($"Smartflo accepted the update, but {listName} does not show as active on dialer campaign {batch.ProviderCampaign}. " + manual, true);
            }
        }

        private static string Clip(string value, int max) => value.Length <= max ? value : value[..max];
    }
}
