namespace SIDH_Api.DTOs.Auth
{
    public class LoginResponse
    {
        public string AccessToken { get; set; } = null!;

        public string RefreshToken { get; set; } = null!;

        public string TokenType { get; set; } = "Bearer";

        public DateTime AccessTokenExpiresAt { get; set; }

        /// <summary>
        /// Minutes without any call to the API after which the session ends (Jwt:IdleTimeoutMinutes), so the front end
        /// can send an idle user to sign in without first waiting on a refresh the server would refuse.
        /// </summary>
        public int IdleTimeoutMinutes { get; set; }

        public int UserId { get; set; }

        public string UserName { get; set; } = null!;

        public string? FullName { get; set; }

        public string? Email { get; set; }

        public List<string> Roles { get; set; } = new();

        /// <summary>
        /// True when the password was right but a second step is still needed: no
        /// session has been issued (the tokens above are empty) and the client must
        /// send a code with <see cref="MfaToken"/> to /api/auth/mfa/challenge/verify.
        /// </summary>
        public bool MfaRequired { get; set; }

        /// <summary>
        /// True when the user's role requires two-step verification and they have not
        /// enrolled: no session has been issued, and the client must walk them through
        /// enrolment using <see cref="MfaToken"/>.
        /// </summary>
        public bool MfaSetupRequired { get; set; }

        /// <summary>Short-lived token authorising only the next MFA step. Null on a normal sign-in.</summary>
        public string? MfaToken { get; set; }
    }
}
