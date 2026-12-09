using System.Globalization;

namespace SIDH_Api.Services.Providers.WhatsApp
{
    /// <summary>
    /// Our tracking value for one WhatsApp send attempt: "wl:{WhatsAppLogId}:{unix seconds of the attempt}". It is sent
    /// with the message and comes back on every status callback, so a callback finds its log row directly. The attempt
    /// time lets a late callback from an earlier attempt be ignored once the message has been sent again. It carries no
    /// personal data.
    /// </summary>
    public static class WhatsAppCallbackData
    {
        private const string Prefix = "wl:";

        public static string Format(long whatsAppLogId, DateTime attemptUtc) =>
            string.Create(CultureInfo.InvariantCulture, $"{Prefix}{whatsAppLogId}:{ToUnixSeconds(attemptUtc)}");

        public static bool TryParse(string? value, out long whatsAppLogId, out long attemptStamp)
        {
            whatsAppLogId = 0;
            attemptStamp = 0;
            if (string.IsNullOrWhiteSpace(value) || !value.StartsWith(Prefix, StringComparison.Ordinal))
            {
                return false;
            }

            string[] parts = value[Prefix.Length..].Split(':');
            return parts.Length == 2
                   && long.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out whatsAppLogId)
                   && whatsAppLogId > 0
                   && long.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out attemptStamp);
        }

        public static long ToUnixSeconds(DateTime utc) =>
            new DateTimeOffset(DateTime.SpecifyKind(utc, DateTimeKind.Utc)).ToUnixTimeSeconds();

        /// <summary>Now, cut to whole seconds, so the value stored as SentDate and the one sent match exactly.</summary>
        public static DateTime AttemptTime() =>
            DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds()).UtcDateTime;
    }
}
