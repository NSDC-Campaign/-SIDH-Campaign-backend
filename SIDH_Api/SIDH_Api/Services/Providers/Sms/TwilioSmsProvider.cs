using Microsoft.Extensions.Options;
using SIDH_Api.Entities;
using SIDH_Api.Helpers;
using SIDH_Api.Interfaces;
using Twilio;
using Twilio.Exceptions;
using Twilio.Rest.Api.V2010.Account;
using Twilio.Types;

namespace SIDH_Api.Services.Providers.Sms
{
    /// <summary>
    /// Real SMS gateway backed by Twilio (Programmable Messaging), using the Twilio
    /// .NET SDK. Credentials come from the active CommunicationProvider row (ApiKey =
    /// AccountSid, ApiSecret = AuthToken, BaseUrl = From number) when present, else
    /// from the "Twilio" config section. Selected when the active provider name (or
    /// Sms:Provider) is "Twilio". Unlike MSG91, Twilio has no India-DLT flow/template
    /// step — the fully rendered message body is sent directly.
    /// </summary>
    public class TwilioSmsProvider : ISmsProvider
    {
        public const string ProviderName = "Twilio";

        private readonly TwilioSettings _settings;
        private readonly ILogger<TwilioSmsProvider> _logger;

        public TwilioSmsProvider(IOptions<TwilioSettings> settings, ILogger<TwilioSmsProvider> logger)
        {
            _settings = settings.Value;
            _logger = logger;
        }

        public string Name => ProviderName;

        public async Task<SmsProviderResult> SendAsync(
            SmsProviderMessage message,
            CommunicationProvider? configuration,
            CancellationToken cancellationToken = default)
        {
            string? accountSid = FirstNonEmpty(configuration?.ApiKey, _settings.AccountSid);
            string? authToken = FirstNonEmpty(configuration?.ApiSecret, _settings.AuthToken);
            // MessagingServiceSid (config) takes precedence over a From number; the DB
            // row's BaseUrl is reused as the From number when set.
            string? messagingServiceSid = _settings.MessagingServiceSid;
            string? fromNumber = FirstNonEmpty(configuration?.BaseUrl, _settings.FromNumber);

            if (string.IsNullOrWhiteSpace(accountSid) || string.IsNullOrWhiteSpace(authToken))
            {
                return SmsProviderResult.Rejected("Twilio AccountSid/AuthToken is not configured.");
            }

            if (string.IsNullOrWhiteSpace(messagingServiceSid) && string.IsNullOrWhiteSpace(fromNumber))
            {
                return SmsProviderResult.Rejected("Twilio FromNumber or MessagingServiceSid must be configured.");
            }

            try
            {
                TwilioClient.Init(accountSid, authToken);

                var options = new CreateMessageOptions(new PhoneNumber(ToE164(message.MobileNumber)))
                {
                    Body = message.Message,
                };

                if (!string.IsNullOrWhiteSpace(messagingServiceSid))
                {
                    options.MessagingServiceSid = messagingServiceSid;
                }
                else
                {
                    options.From = new PhoneNumber(fromNumber);
                }

                MessageResource result = await MessageResource.CreateAsync(options);

                string mapped = MapStatus(result.Status);
                if (SmsStatus.IsFailed(mapped))
                {
                    _logger.LogError(
                        "Twilio rejected SMS for ref {ReferenceId}; sid {Sid}, status {Status}: {Error}\n  Body: {Body}",
                        message.ReferenceId, result.Sid, result.Status, result.ErrorMessage, message.Message);
                    return SmsProviderResult.Rejected($"Twilio error: {result.ErrorMessage ?? result.Status?.ToString()}");
                }

                // Message text is logged (transient Serilog output only, never the
                // Smslog table) so an auditor can verify exactly what was sent — the
                // rendered body carries candidate PII, which the DB never persists.
                _logger.LogInformation(
                    "Twilio SMS accepted (ref {ReferenceId}); sid {Sid}, status {Status}.\n  Body: {Body}",
                    message.ReferenceId, result.Sid, result.Status, message.Message);

                return new SmsProviderResult
                {
                    Success = true,
                    ProviderMessageId = result.Sid,
                    Status = SmsStatus.Sent,
                };
            }
            catch (ApiException ex)
            {
                _logger.LogError(ex, "Twilio rejected SMS for ref {ReferenceId}: {Error}", message.ReferenceId, ex.Message);
                return SmsProviderResult.Rejected($"Twilio error: {ex.Message}");
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Twilio send failed for ref {ReferenceId}.", message.ReferenceId);
                return SmsProviderResult.Rejected("Twilio send failed.");
            }
        }

        public async Task<SmsProviderStatusResult> GetStatusAsync(
            string providerMessageId,
            CommunicationProvider? configuration,
            CancellationToken cancellationToken = default)
        {
            string? accountSid = FirstNonEmpty(configuration?.ApiKey, _settings.AccountSid);
            string? authToken = FirstNonEmpty(configuration?.ApiSecret, _settings.AuthToken);

            if (string.IsNullOrWhiteSpace(accountSid)
                || string.IsNullOrWhiteSpace(authToken)
                || string.IsNullOrWhiteSpace(providerMessageId))
            {
                return new SmsProviderStatusResult { Status = SmsStatus.Pending };
            }

            try
            {
                TwilioClient.Init(accountSid, authToken);
                MessageResource result = await MessageResource.FetchAsync(pathSid: providerMessageId);

                string mapped = MapStatus(result.Status);
                return new SmsProviderStatusResult
                {
                    Status = mapped,
                    DeliveredDate = SmsStatus.IsDelivered(mapped) ? DateTime.UtcNow : null,
                    ErrorMessage = result.ErrorMessage,
                };
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Twilio status fetch failed for sid {Sid}.", providerMessageId);
                return new SmsProviderStatusResult { Status = SmsStatus.Pending };
            }
        }

        public Task<SmsProviderTemplateResult> CreateTemplateAsync(
            SmsProviderTemplateDraft draft,
            CommunicationProvider? configuration,
            CancellationToken cancellationToken = default)
        {
            // Twilio has no India-DLT template-registration step; the fully rendered
            // message body is sent inline in SendAsync. Return an accepted result so
            // the app-side template flow works unchanged when Twilio is the provider.
            _logger.LogInformation(
                "Twilio provider: template '{Template}' needs no gateway registration (bodies sent inline).",
                draft.Name);

            return Task.FromResult(SmsProviderTemplateResult.Accepted(
                FirstNonEmpty(draft.DltTemplateId, draft.Name)!, "APPROVED"));
        }

        // --------------------------------------------------------------- Helpers

        /// <summary>Maps a Twilio message status to the canonical SmsStatus vocabulary.</summary>
        private static string MapStatus(MessageResource.StatusEnum? status)
        {
            if (status is null)
            {
                return SmsStatus.Pending;
            }

            return (status.ToString() ?? string.Empty).ToLowerInvariant() switch
            {
                "delivered" => SmsStatus.Delivered,
                "sent" => SmsStatus.Sent,
                "undelivered" or "failed" or "canceled" => SmsStatus.Failed,
                // queued / accepted / sending / scheduled / receiving / …
                _ => SmsStatus.Pending,
            };
        }

        private static string? FirstNonEmpty(params string?[] values) =>
            values.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v));

        /// <summary>Normalises a number to E.164 (leading '+', country code, digits only).</summary>
        private string ToE164(string number)
        {
            string trimmed = (number ?? string.Empty).Trim();
            if (trimmed.StartsWith('+'))
            {
                return "+" + new string(trimmed[1..].Where(char.IsDigit).ToArray());
            }

            string digits = new string(trimmed.Where(char.IsDigit).ToArray());
            string cc = new string((_settings.DefaultCountryCode ?? string.Empty).Where(char.IsDigit).ToArray());

            if (string.IsNullOrEmpty(cc))
            {
                return "+" + digits;
            }

            string national = digits.TrimStart('0');
            return national.StartsWith(cc, StringComparison.Ordinal) ? "+" + national : "+" + cc + national;
        }
    }
}
