namespace SIDH_Api.Helpers
{
    /// <summary>
    /// Decides what an audit row records about the request that caused it.
    ///
    /// The rule balances two duties:
    ///  - accountability: for a signed-in staff member, or a security event (a failed sign-in, a
    ///    lockout, an MFA step, a password change), the full address is the evidence. Without it
    ///    "who tried to get into this account, from where" cannot be answered;
    ///  - minimisation: for an anonymous candidate action (opening or submitting a form) the person
    ///    is a Data Principal, so only the network part of the address is kept.
    /// The User-Agent is always reduced to "browser/OS/device".
    /// </summary>
    public static class AuditRequestContext
    {
        /// <summary>Action-name prefixes that mark a security event, whoever the actor is.</summary>
        private static readonly string[] SecurityPrefixes = { "Login", "Mfa", "Account", "Password", "Token", "Access", "Logout" };

        public static (string? IpAddress, string? UserAgent) Capture(HttpContext? http, int? userId, string action)
        {
            if (http is null)
            {
                return (null, null);
            }

            string? raw = http.Connection.RemoteIpAddress?.ToString();
            string? ip = IsFullAddressJustified(userId, action)
                ? ClientPrivacy.NormaliseIp(raw)
                : ClientPrivacy.TruncateIp(raw);

            string? userAgent = ClientPrivacy.SummariseUserAgent(http.Request.Headers.UserAgent.ToString());
            return (ip, userAgent);
        }

        public static bool IsFullAddressJustified(int? userId, string? action) =>
            userId.HasValue || IsSecurityEvent(action);

        public static bool IsSecurityEvent(string? action) =>
            !string.IsNullOrEmpty(action)
            && SecurityPrefixes.Any(p => action.StartsWith(p, StringComparison.OrdinalIgnoreCase));
    }
}
