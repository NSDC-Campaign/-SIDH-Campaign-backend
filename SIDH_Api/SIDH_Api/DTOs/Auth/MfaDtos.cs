using System.ComponentModel.DataAnnotations;

namespace SIDH_Api.DTOs.Auth
{
    /// <summary>Second step of sign-in: the challenge token from the password step plus a code.</summary>
    public class MfaVerifyRequest
    {
        [Required]
        [StringLength(2000, MinimumLength = 1)]
        public string MfaToken { get; set; } = null!;

        /// <summary>A 6-digit authenticator code, or a 16-character recovery code (dashes and spaces ignored).</summary>
        [Required]
        [StringLength(64, MinimumLength = 1)]
        public string Code { get; set; } = null!;
    }

    /// <summary>Starts enrolment during sign-in, authorised by the challenge token.</summary>
    public class MfaChallengeRequest
    {
        [Required]
        [StringLength(2000, MinimumLength = 1)]
        public string MfaToken { get; set; } = null!;
    }

    /// <summary>First authenticator code, confirming an enrolment begun with a challenge token.</summary>
    public class MfaChallengeConfirmRequest
    {
        [Required]
        [StringLength(2000, MinimumLength = 1)]
        public string MfaToken { get; set; } = null!;

        [Required]
        [StringLength(16, MinimumLength = 6)]
        public string Code { get; set; } = null!;
    }

    /// <summary>First authenticator code, confirming an enrolment begun by a signed-in user.</summary>
    public class MfaConfirmRequest
    {
        [Required]
        [StringLength(16, MinimumLength = 6)]
        public string Code { get; set; } = null!;
    }

    /// <summary>Turning two-step verification off needs both the password and a current code.</summary>
    public class MfaDisableRequest
    {
        [Required]
        [StringLength(128, MinimumLength = 1)]
        public string Password { get; set; } = null!;

        [Required]
        [StringLength(64, MinimumLength = 1)]
        public string Code { get; set; } = null!;
    }

    /// <summary>What the user needs to add the account to an authenticator app.</summary>
    public class MfaSetupStartResponse
    {
        /// <summary>The secret as Base32, for typing into an authenticator app.</summary>
        public string Secret { get; set; } = null!;

        /// <summary>An otpauth:// URI; the SPA renders it as a QR code.</summary>
        public string OtpAuthUri { get; set; } = null!;

        public string Issuer { get; set; } = null!;
    }

    public class MfaSetupConfirmResponse
    {
        /// <summary>Shown once. Only hashes are kept, so they cannot be shown again.</summary>
        public List<string> RecoveryCodes { get; set; } = new();

        /// <summary>Set when enrolment happened during sign-in: the session the user was waiting for.</summary>
        public LoginResponse? Login { get; set; }
    }

    public class MfaStatusResponse
    {
        public bool Enabled { get; set; }

        /// <summary>True when the user's role must use two-step verification (so it cannot be turned off).</summary>
        public bool Required { get; set; }

        public int RecoveryCodesRemaining { get; set; }
    }
}
