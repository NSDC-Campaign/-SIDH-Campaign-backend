namespace SIDH_Api.Helpers
{
    /// <summary>
    /// Strongly-typed JWT configuration bound from the "Jwt" section of appsettings.json.
    /// </summary>
    public class JwtSettings
    {
        public string Key { get; set; } = null!;

        public string Issuer { get; set; } = null!;

        public string Audience { get; set; } = null!;

        /// <summary>Lifetime of the access (bearer) token in minutes.</summary>
        public int AccessTokenMinutes { get; set; } = 15;

        /// <summary>Lifetime of the refresh token in days.</summary>
        public int RefreshTokenDays { get; set; } = 7;

        /// <summary>
        /// Minutes a session may sit unused before it is closed server-side, even
        /// though the JWT itself has not expired. The security assessment asked for
        /// 60 minutes or less. Measured from last use, so an active user is never
        /// interrupted; only an abandoned session ages out.
        /// </summary>
        public int IdleTimeoutMinutes { get; set; } = 60;

        /// <summary>
        /// How many sessions one account may hold at once. When a login would
        /// exceed this, the oldest sessions are closed. 1 means a new sign-in ends
        /// the previous one; 0 or below disables the limit entirely.
        /// </summary>
        public int MaxConcurrentSessions { get; set; } = 3;
    }
}
