namespace SIDH_Api.Helpers
{
    /// <summary>Two-step verification settings, bound from the "Mfa" configuration section.</summary>
    public class MfaSettings
    {
        /// <summary>
        /// When true, a user whose role is listed in <see cref="RequiredRoles"/> cannot
        /// obtain a session without two-step verification: one who has enrolled is asked
        /// for a code, one who has not is taken through enrolment first. When false
        /// (the default) enrolment is optional, and a user who HAS enrolled is still
        /// asked for a code.
        ///
        /// Off by default so that deploying the API ahead of the SPA cannot lock an
        /// administrator out: turn it on (App Service setting Mfa__Enforce=true) only
        /// once the SPA that understands the challenge is live.
        /// </summary>
        public bool Enforce { get; set; }

        /// <summary>Role names that must use two-step verification when <see cref="Enforce"/> is on.</summary>
        public string[] RequiredRoles { get; set; } = { "Super Admin", "Admin" };

        /// <summary>The name an authenticator app shows beside the account.</summary>
        public string Issuer { get; set; } = "SIDH Campaign";

        /// <summary>
        /// Base64-encoded 32-byte key that encrypts TOTP secrets at rest. Generate one
        /// with: <c>[Convert]::ToBase64String((1..32 | % { Get-Random -Max 256 }) -as [byte[]])</c>
        /// (or any cryptographically random 32 bytes) and set it as the App Service
        /// setting <c>Mfa__EncryptionKey</c>. Keep it DIFFERENT from every other key and
        /// do not rotate it casually: secrets encrypted under an old key cannot be read
        /// under a new one, and every enrolled user would have to enrol again.
        /// In Development only, a key derived from Jwt:Key is used when this is blank.
        /// </summary>
        public string? EncryptionKey { get; set; }

        /// <summary>How long the short-lived token that carries a sign-in between the password step and the code step stays valid.</summary>
        public int ChallengeMinutes { get; set; } = 5;

        /// <summary>How many single-use recovery codes are issued at enrolment.</summary>
        public int RecoveryCodeCount { get; set; } = 10;
    }
}
