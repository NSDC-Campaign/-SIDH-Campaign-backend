using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using SIDH_Api.DTOs;
using SIDH_Api.DTOs.Sms;
using SIDH_Api.Entities;
using SIDH_Api.Helpers;
using SIDH_Api.Integrations.Sidh;
using SIDH_Api.Interfaces;

namespace SIDH_Api.Services
{
    /// <summary>What a campaign's SMS needs that is the same for every candidate: read once per send, not per message.</summary>
    /// <param name="OwnTemplates">The campaign has a template per language, so there is no fallback to English.</param>
    public sealed record SmsSendPlan(
        int CampaignId,
        IReadOnlyDictionary<string, string> TemplateLanguages,
        IReadOnlyDictionary<string, string?> StateLanguages,
        string BaseUrl,
        string? ShortLinkBase = null,
        bool OwnTemplates = false);

    public enum SmsSendOutcomeKind
    {
        /// <summary>Accepted by the gateway.</summary>
        Sent,

        /// <summary>Tried and refused or failed at the gateway (logged).</summary>
        Failed,

        /// <summary>Not tried: no valid number, no template variant in their language or English, or blocked at send time.</summary>
        NotSent,

        /// <summary>The gateway refused for a reason every following message would hit too: stop sending.</summary>
        Halted,
    }

    /// <param name="Skip">For a message not sent or failed: the Helpers.SkipReason for the campaign's Skipped list.</param>
    public sealed record SmsSendOutcome(SmsSendOutcomeKind Kind, string? Reason = null, string? Skip = null);

    /// <summary>
    /// Sends one campaign SMS to one candidate: their state's language (English when the template has no variant in
    /// it), a recipient row with its secure token, the approved {{variables}} filled in, and the send itself. Shared by
    /// the request-time execute and the background run, so both send exactly the same message.
    /// </summary>
    public interface ISmsCampaignSender
    {
        /// <summary>Null when the campaign has no SMS template or the template has no active language.</summary>
        Task<SmsSendPlan?> PlanAsync(Campaign campaign, CancellationToken cancellationToken = default);

        Task<SmsSendOutcome> SendAsync(
            SmsSendPlan plan, SidhCandidate candidate, int? providerId, int userId, CancellationToken cancellationToken = default);
    }

    public sealed class SmsCampaignSender : ISmsCampaignSender
    {
        private readonly SidhContext _db;
        private readonly ISmsService _sms;
        private readonly ISmsTemplateService _templates;
        private readonly IStateService _states;
        private readonly ITemplateRenderer _renderer;
        private readonly ICampaignRecipientService _recipients;
        private readonly AppSettings _app;

        public SmsCampaignSender(
            SidhContext db,
            ISmsService sms,
            ISmsTemplateService templates,
            IStateService states,
            ITemplateRenderer renderer,
            ICampaignRecipientService recipients,
            IOptions<AppSettings> app)
        {
            _db = db;
            _sms = sms;
            _templates = templates;
            _states = states;
            _renderer = renderer;
            _recipients = recipients;
            _app = app.Value;
        }

        public async Task<SmsSendPlan?> PlanAsync(Campaign campaign, CancellationToken cancellationToken = default)
        {
            if (campaign.SmsTemplateId is not int templateId)
            {
                return null;
            }

            IReadOnlyDictionary<string, string> languages = await _templates.GetActiveLanguageMapAsync(templateId, cancellationToken);

            // A template per language: each person gets the one of their language (see SmsLanguage).
            List<CampaignSmsText> chosen = await CampaignSmsText.LoadAsync(_db, campaign.CampaignId, cancellationToken);
            if (chosen.Any(c => c.Text is null))
            {
                return null;
            }

            if (chosen.Count > 0)
            {
                languages = chosen.ToDictionary(c => c.Language, c => c.Text!.TemplateContent, StringComparer.OrdinalIgnoreCase);
            }

            if (languages.Count == 0)
            {
                return null;
            }

            IReadOnlyDictionary<string, string?> stateLanguages = await _states.GetStateLanguageMapAsync(cancellationToken);
            return new SmsSendPlan(
                campaign.CampaignId, languages, stateLanguages, (_app.PublicBaseUrl ?? string.Empty).TrimEnd('/'), _app.ShortLinkBase, chosen.Count > 0);
        }

        public async Task<SmsSendOutcome> SendAsync(
            SmsSendPlan plan, SidhCandidate candidate, int? providerId, int userId, CancellationToken cancellationToken = default)
        {
            // Their language: preferred, else their state's (see CandidateLanguage).
            // The language the message is really sent in (falling back to English) is recorded on the recipient, so the
            // candidate's form opens in the same one.
            string language = (plan.OwnTemplates ? SmsLanguage.For(candidate, plan.TemplateLanguages.Keys.ToList(), plan.StateLanguages) : null)
                ?? CandidateLanguage.Resolve(candidate, plan.StateLanguages);
            string actualLanguage;
            if (plan.TemplateLanguages.TryGetValue(language, out string? content))
            {
                actualLanguage = language;
            }
            else if (!plan.OwnTemplates && plan.TemplateLanguages.TryGetValue("en", out content))
            {
                actualLanguage = "en";
            }
            else
            {
                // No variant for them: the recipient is still recorded (with the language they needed).
                await _recipients.EnsureRecipientAsync(plan.CampaignId, candidate.ReferenceId, userId, language, cancellationToken);
                return new SmsSendOutcome(SmsSendOutcomeKind.NotSent, plan.OwnTemplates
                    ? "This campaign has no SMS in their language."
                    : $"The SMS template has no '{language}' or English version.", SkipReason.NotSent);
            }

            // Create/reuse the recipient (secure token) BEFORE rendering {{FormLink}}.
            RecipientHandle handle = await _recipients.EnsureRecipientAsync(
                plan.CampaignId, candidate.ReferenceId, userId, actualLanguage, cancellationToken);

            Dictionary<string, string?> variables = TemplateVariables.ForCandidate(candidate, plan.BaseUrl, handle.Token, plan.ShortLinkBase);
            string message = _renderer.Render(content, variables);

            ServiceResult<SmsLogResponse> send = await _sms.SendAsync(
                new SendSmsRequest
                {
                    CampaignId = plan.CampaignId,
                    ReferenceId = candidate.ReferenceId,
                    Message = message,
                    ProviderId = providerId,
                },
                userId, cancellationToken);

            if (send.StatusCode == SmsService.ProviderHaltedStatus)
            {
                return new SmsSendOutcome(SmsSendOutcomeKind.Halted, send.Message, SkipReason.SendFailed);
            }

            if (!send.Success || send.Data is null)
            {
                return new SmsSendOutcome(SmsSendOutcomeKind.NotSent, send.Message, NotSentReason(candidate, send.Message));
            }

            return SmsStatus.IsFailed(send.Data.DeliveryStatus)
                ? new SmsSendOutcome(SmsSendOutcomeKind.Failed, send.Message, SkipReason.SendFailed)
                : new SmsSendOutcome(SmsSendOutcomeKind.Sent);
        }

        /// <summary>Why a message was refused before it reached the gateway, in the Skipped list's terms.</summary>
        public static string NotSentReason(SidhCandidate candidate, string? message)
        {
            if (string.IsNullOrWhiteSpace(candidate.MobileNumber))
            {
                return SkipReason.NoMobile;
            }

            if (string.Equals(message, NumberFlagMessages.Blocked, StringComparison.Ordinal))
            {
                return SkipReason.WrongNumber;
            }

            return message?.Contains("asked not to be contacted", StringComparison.OrdinalIgnoreCase) == true
                ? SkipReason.OptedOut
                : SkipReason.NotSent;
        }
    }
}
