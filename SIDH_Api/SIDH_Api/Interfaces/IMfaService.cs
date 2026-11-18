using SIDH_Api.DTOs.Auth;
using SIDH_Api.Entities;

namespace SIDH_Api.Interfaces
{
    /// <summary>How a second-step credential was accepted.</summary>
    public enum MfaVerifyOutcome
    {
        Invalid = 0,
        AuthenticatorCode = 1,
        RecoveryCode = 2,
    }

    /// <summary>
    /// Two-step verification (TOTP). Stateless apart from the user's own row; the caller
    /// decides what a successful or failed check means for the session.
    /// </summary>
    public interface IMfaService
    {
        /// <summary>True when enforcement is on and the user holds a role that must use it. Roles must be loaded.</summary>
        bool IsRequiredFor(User user);

        string CreateChallenge(int userId, string purpose);

        bool TryReadChallenge(string? token, string purpose, out int userId);

        /// <summary>
        /// Begins (or restarts) enrolment: generates a secret, stores it encrypted but not
        /// yet active, and returns what the authenticator app needs. Null if the user is
        /// already enrolled, because replacing a live secret must go through disabling first.
        /// </summary>
        Task<MfaSetupStartResponse?> StartSetupAsync(User user, CancellationToken cancellationToken = default);

        /// <summary>
        /// Confirms enrolment with a first code from the app. Returns the recovery codes
        /// (once) on success, or null when the code is wrong or no enrolment was started.
        /// </summary>
        Task<IReadOnlyList<string>?> ConfirmSetupAsync(User user, string code, CancellationToken cancellationToken = default);

        /// <summary>Checks an authenticator code or a recovery code for an enrolled user. Single-use either way.</summary>
        Task<MfaVerifyOutcome> VerifyAsync(User user, string code, CancellationToken cancellationToken = default);

        Task DisableAsync(User user, CancellationToken cancellationToken = default);

        int RecoveryCodesRemaining(User user);
    }
}
