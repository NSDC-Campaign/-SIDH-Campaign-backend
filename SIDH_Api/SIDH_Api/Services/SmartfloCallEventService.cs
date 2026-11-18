using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using SIDH_Api.DTOs.NumberFlags;
using SIDH_Api.Entities;
using SIDH_Api.Helpers;
using SIDH_Api.Integrations.Smartflo;
using SIDH_Api.Interfaces;

namespace SIDH_Api.Services
{
    /// <summary>
    /// Records Smartflo's call events in the dialer call log (DialerCalls, not the IVRS log, which is for automated calls)
    /// and passes the agent's disposition to the wrong-number rules.
    /// </summary>
    public class SmartfloCallEventService : ISmartfloCallEventService
    {
        private readonly SidhContext _db;
        private readonly INumberFlagService _flags;
        private readonly SmartfloSettings _settings;
        private readonly ILogger<SmartfloCallEventService> _logger;

        public SmartfloCallEventService(
            SidhContext db, INumberFlagService flags, IOptions<SmartfloSettings> settings, ILogger<SmartfloCallEventService> logger)
        {
            _db = db;
            _flags = flags;
            _settings = settings.Value;
            _logger = logger;
        }

        public async Task<bool> ApplyAsync(SmartfloCallEvent e, CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(e.CallId) || string.IsNullOrWhiteSpace(e.ReferenceId))
            {
                _logger.LogWarning("Smartflo call event {CallId} has no reference ID, so it cannot be tied to a person.", e.CallId);
                return false;
            }

            string reference = e.ReferenceId.Trim();
            string callId = e.CallId.Trim();

            int? campaignId = await FindCampaignAsync(reference, e, cancellationToken);
            if (campaignId is null)
            {
                _logger.LogWarning("Smartflo call event {CallId}: no SIDH campaign found for the person and dialer campaign.", callId);
                return false;
            }

            // One row per call: the hangup and the disposition arrive as separate events, in either order.
            DialerCall? call = await _db.DialerCalls.FirstOrDefaultAsync(c => c.CallId == callId, cancellationToken);
            DateTime now = DateTime.UtcNow;
            if (call is null)
            {
                call = new DialerCall
                {
                    CampaignId = campaignId.Value,
                    ReferenceId = reference,
                    CallId = callId,
                    CreatedDate = now,
                };
                _db.DialerCalls.Add(call);
            }
            else
            {
                call.UpdatedDate = now;
            }

            if (e.Disposition is not null)
            {
                call.Disposition = e.Disposition;
                call.SubDisposition = e.SubDisposition ?? call.SubDisposition;

                // An agent who spoke to the candidate settles that the call was answered, whatever a lost or late hangup
                // event said.
                if (DispositionRules.Classify(e.Disposition, _settings.WrongNumberDispositions, _settings.InvalidNumberDispositions,
                        _settings.NumberWorksDispositions) == DispositionMeaning.NumberWorks)
                {
                    call.Answered = true;
                    if (SmartfloCallStatus.ShouldReplace(call.CallStatus, IvrsCallStatus.Completed))
                    {
                        call.CallStatus = IvrsCallStatus.Completed;
                    }
                }
            }

            // A disposition-only event may carry no outcome; its default status must not overwrite the hangup's.
            if (e.HasOutcome && SmartfloCallStatus.ShouldReplace(call.CallStatus, e.Status))
            {
                call.CallStatus = e.Status;
            }

            call.Answered = call.Answered || e.Answered;
            call.ProviderCampaignId = Short(e.CampaignId, 100) ?? call.ProviderCampaignId;
            call.HangupCause = e.HangupCause ?? call.HangupCause;
            call.Agent = e.Agent ?? call.Agent;
            call.DurationSeconds = e.DurationSeconds ?? call.DurationSeconds;
            call.StartedOn = e.StartedOn ?? call.StartedOn;
            call.EndedOn = e.EndedOn ?? call.EndedOn;

            try
            {
                await _db.SaveChangesAsync(cancellationToken);
            }
            catch (DbUpdateException ex) when (_db.Entry(call).State == EntityState.Added)
            {
                // The call's other event was saved first (the unique CallId index): apply this one on top of it.
                _logger.LogInformation(ex, "Smartflo call {CallId} was recorded by a concurrent event; retrying as an update.", callId);
                _db.Entry(call).State = EntityState.Detached;
                return await ApplyAsync(e, cancellationToken);
            }

            NumberFlagChange change = NumberFlagChange.None;
            if (e.Disposition is not null)
            {
                change = await _flags.ApplyDispositionAsync(reference, call.CampaignId, callId, call.Agent, e.Disposition, cancellationToken);
            }

            // The disposition is a label chosen by the agent (not personal data); the number is never logged.
            _logger.LogInformation("Smartflo call {CallId} for campaign {CampaignId}: {Status}{Disposition}{Flag}.",
                callId, call.CampaignId, call.CallStatus ?? "no outcome yet",
                e.Disposition is null ? string.Empty : $", disposition {e.Disposition}",
                change == NumberFlagChange.None ? string.Empty : $", number flag {change}");
            return true;
        }

        /// <summary>
        /// The SIDH campaign the call belongs to. Exact when the lead carries the SIDH campaign number (and the person
        /// was pushed by that campaign); otherwise the newest campaign that pushed the person to the event's dialer
        /// campaign.
        /// </summary>
        private async Task<int?> FindCampaignAsync(string reference, SmartfloCallEvent e, CancellationToken cancellationToken)
        {
            if (e.SidhCampaignId is int named
                && await _db.CampaignRecipients.AsNoTracking().AnyAsync(r => r.CampaignId == named && r.ReferenceId == reference, cancellationToken))
            {
                return named;
            }

            // The person's rows in campaigns that were pushed to a dialer, newest push first.
            var rows = await _db.CampaignRecipients.AsNoTracking()
                .Where(r => r.ReferenceId == reference && r.SentDate != null)
                .Join(_db.Campaigns.AsNoTracking(), r => r.CampaignId, c => c.CampaignId,
                    (r, c) => new { r.CampaignId, r.SentDate, c.OzonetelCampaignName })
                .OrderByDescending(x => x.SentDate)
                .ToListAsync(cancellationToken);

            // When the event names its dialer campaign (id or name), only a SIDH campaign fed to that one qualifies.
            var chosen = rows.FirstOrDefault(x => MatchesCampaign(x.OzonetelCampaignName, e))
                ?? (HasCampaign(e) ? null : rows.FirstOrDefault());
            return chosen?.CampaignId;
        }

        private static bool HasCampaign(SmartfloCallEvent e) =>
            !string.IsNullOrWhiteSpace(e.CampaignId) || !string.IsNullOrWhiteSpace(e.CampaignName);

        private static bool MatchesCampaign(string? stored, SmartfloCallEvent e)
        {
            if (string.IsNullOrWhiteSpace(stored))
            {
                return false;
            }

            string value = stored.Trim();
            return string.Equals(value, e.CampaignId?.Trim(), StringComparison.OrdinalIgnoreCase)
                || string.Equals(value, e.CampaignName?.Trim(), StringComparison.OrdinalIgnoreCase);
        }

        private static string? Short(string? value, int max)
        {
            string? v = value?.Trim();
            return string.IsNullOrEmpty(v) ? null : v.Length > max ? v[..max] : v;
        }
    }
}
