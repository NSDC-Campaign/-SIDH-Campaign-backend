using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using SIDH_Api.Helpers;
using SIDH_Api.DTOs;
using SIDH_Api.DTOs.Auth;
using SIDH_Api.Interfaces;

namespace SIDH_Api.Controllers
{
    [ApiController]
    [Route("api/auth")]
    public class AuthController : ControllerBase
    {
        private readonly IAuthService _authService;
        private readonly IConfiguration _configuration;

        public AuthController(IAuthService authService, IConfiguration configuration)
        {
            _authService = authService;
            _configuration = configuration;
        }

        /// <summary>
        /// Which access policies the signed-in user passes, so the front end can hide what the API
        /// would refuse. Cosmetic only: the API enforces every policy itself on every call, and this
        /// answers with the very same rule (<see cref="ConfiguredRolesHandler.IsPermitted"/>).
        /// </summary>
        [HttpGet("access")]
        [Authorize]
        public IActionResult Access()
        {
            Dictionary<string, bool> policies = AccessPolicies.All.ToDictionary(
                name => name,
                name => ConfiguredRolesHandler.IsPermitted(_configuration, User, name));

            return Ok(new { success = true, message = string.Empty, data = new { policies } });
        }

        [HttpGet("test")]
        [AllowAnonymous]
        public async Task<IActionResult> Test()
        {
            return Ok("Auth service is working.");
        }

        [HttpPost("login")]
        [EnableRateLimiting(RateLimitPolicies.Authentication)]
        [AllowAnonymous]
        public async Task<IActionResult> Login([FromBody] LoginRequest request)
        {
            ServiceResult<LoginResponse> result = await _authService.LoginAsync(request);
            return ToActionResult(result);
        }

        [HttpPost("refresh-token")]
        [EnableRateLimiting(RateLimitPolicies.Authentication)]
        [AllowAnonymous]
        public async Task<IActionResult> RefreshToken([FromBody] RefreshTokenRequest request)
        {
            ServiceResult<LoginResponse> result = await _authService.RefreshTokenAsync(request);
            return ToActionResult(result);
        }

        /// <summary>
        /// Open to a caller whose access token has run out: the refresh token in the body is what identifies the session
        /// to end (see AuthService.LogoutAsync). A valid access token, when sent, still identifies the user as before.
        /// Not on the 5-a-minute sign-in limit, which an office sharing one address would use up by signing out; the
        /// general limit still applies, and the answer is the same whether or not the token matched anything.
        /// </summary>
        [HttpPost("logout")]
        [AllowAnonymous]
        public async Task<IActionResult> Logout([FromBody] RefreshTokenRequest? request)
        {
            ServiceResult<string> result = await _authService.LogoutAsync(GetUserId(), request?.RefreshToken);
            return ToActionResult(result);
        }

        [HttpPost("change-password")]
        [EnableRateLimiting(RateLimitPolicies.Authentication)]
        [Authorize]
        public async Task<IActionResult> ChangePassword([FromBody] ChangePasswordRequest request)
        {
            ServiceResult<string> result = await _authService.ChangePasswordAsync(GetUserId(), request);
            return ToActionResult(result);
        }

        [HttpPost("forgot-password")]
        [EnableRateLimiting(RateLimitPolicies.Authentication)]
        [AllowAnonymous]
        public async Task<IActionResult> ForgotPassword([FromBody] ForgotPasswordRequest request)
        {
            ServiceResult<string> result = await _authService.ForgotPasswordAsync(request);
            return ToActionResult(result);
        }

        [HttpPost("reset-password")]
        [EnableRateLimiting(RateLimitPolicies.Authentication)]
        [AllowAnonymous]
        public async Task<IActionResult> ResetPassword([FromBody] ResetPasswordRequest request)
        {
            ServiceResult<string> result = await _authService.ResetPasswordAsync(request);
            return ToActionResult(result);
        }

        // ------------------------------------------------ Two-step verification
        // Anonymous because the caller has no session yet: each is authorised by the
        // short-lived challenge token the password step returned, and rate limited
        // like the sign-in itself.

        [HttpPost("mfa/challenge/verify")]
        [EnableRateLimiting(RateLimitPolicies.Authentication)]
        [AllowAnonymous]
        public async Task<IActionResult> MfaVerify([FromBody] MfaVerifyRequest request) =>
            ToActionResult(await _authService.VerifyMfaAsync(request));

        [HttpPost("mfa/challenge/setup/start")]
        [EnableRateLimiting(RateLimitPolicies.Authentication)]
        [AllowAnonymous]
        public async Task<IActionResult> MfaChallengeSetupStart([FromBody] MfaChallengeRequest request) =>
            ToActionResult(await _authService.ChallengeSetupStartAsync(request));

        [HttpPost("mfa/challenge/setup/confirm")]
        [EnableRateLimiting(RateLimitPolicies.Authentication)]
        [AllowAnonymous]
        public async Task<IActionResult> MfaChallengeSetupConfirm([FromBody] MfaChallengeConfirmRequest request) =>
            ToActionResult(await _authService.ChallengeSetupConfirmAsync(request));

        // For a signed-in user managing their own second factor.

        [HttpGet("mfa/status")]
        [Authorize]
        public async Task<IActionResult> MfaStatus() =>
            ToActionResult(await _authService.MfaStatusAsync(GetUserId()));

        [HttpPost("mfa/setup/start")]
        [EnableRateLimiting(RateLimitPolicies.Authentication)]
        [Authorize]
        public async Task<IActionResult> MfaSetupStart() =>
            ToActionResult(await _authService.MfaSetupStartAsync(GetUserId()));

        [HttpPost("mfa/setup/confirm")]
        [EnableRateLimiting(RateLimitPolicies.Authentication)]
        [Authorize]
        public async Task<IActionResult> MfaSetupConfirm([FromBody] MfaConfirmRequest request) =>
            ToActionResult(await _authService.MfaSetupConfirmAsync(GetUserId(), request));

        [HttpPost("mfa/disable")]
        [EnableRateLimiting(RateLimitPolicies.Authentication)]
        [Authorize]
        public async Task<IActionResult> MfaDisable([FromBody] MfaDisableRequest request) =>
            ToActionResult(await _authService.MfaDisableAsync(GetUserId(), request));

        // ------------------------------------------------------------- Helpers
        private int GetUserId()
        {
            string? value = User.FindFirstValue(ClaimTypes.NameIdentifier)
                             ?? User.FindFirstValue("sub");
            return int.TryParse(value, out int userId) ? userId : 0;
        }

        private IActionResult ToActionResult<T>(ServiceResult<T> result) =>
            StatusCode(result.StatusCode, new
            {
                success = result.Success,
                message = result.Message,
                data = result.Data
            });
    }
}
