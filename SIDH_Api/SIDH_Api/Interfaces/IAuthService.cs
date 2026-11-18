using SIDH_Api.DTOs;
using SIDH_Api.DTOs.Auth;

namespace SIDH_Api.Interfaces
{
    public interface IAuthService
    {
        Task<ServiceResult<LoginResponse>> LoginAsync(LoginRequest request);

        Task<ServiceResult<LoginResponse>> RefreshTokenAsync(RefreshTokenRequest request);

        /// <summary>Revokes the supplied refresh token (or all of the user's tokens if none is supplied).</summary>
        Task<ServiceResult<string>> LogoutAsync(int userId, string? refreshToken);

        Task<ServiceResult<string>> ChangePasswordAsync(int userId, ChangePasswordRequest request);

        /// <summary>
        /// Issues a password-reset token. The token is returned in the result data for
        /// development/testing; in production it should be delivered by email only.
        /// </summary>
        Task<ServiceResult<string>> ForgotPasswordAsync(ForgotPasswordRequest request);

        Task<ServiceResult<string>> ResetPasswordAsync(ResetPasswordRequest request);

        // ---- Two-step verification -------------------------------------------------

        /// <summary>Second step of sign-in: exchanges a challenge token and a code for a session.</summary>
        Task<ServiceResult<LoginResponse>> VerifyMfaAsync(MfaVerifyRequest request);

        /// <summary>Starts enrolment for a user who has just passed the password step and must enrol.</summary>
        Task<ServiceResult<MfaSetupStartResponse>> ChallengeSetupStartAsync(MfaChallengeRequest request);

        /// <summary>Confirms that enrolment with a first code and, on success, issues the session.</summary>
        Task<ServiceResult<MfaSetupConfirmResponse>> ChallengeSetupConfirmAsync(MfaChallengeConfirmRequest request);

        Task<ServiceResult<MfaStatusResponse>> MfaStatusAsync(int userId);

        Task<ServiceResult<MfaSetupStartResponse>> MfaSetupStartAsync(int userId);

        Task<ServiceResult<MfaSetupConfirmResponse>> MfaSetupConfirmAsync(int userId, MfaConfirmRequest request);

        Task<ServiceResult<string>> MfaDisableAsync(int userId, MfaDisableRequest request);
    }
}
