using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using SIDH_Api.DTOs;
using SIDH_Api.DTOs.Auth;
using SIDH_Api.Entities;
using SIDH_Api.Helpers;
using SIDH_Api.Integrations.Email;
using SIDH_Api.Interfaces;

namespace SIDH_Api.Services
{
    public class AuthService : IAuthService
    {
        private const string ResetCacheKeyPrefix = "pwreset:";

        private readonly SidhContext _db;
        private readonly JwtSettings _jwt;
        private readonly IMemoryCache _cache;
        private readonly ISessionValidator _sessions;
        private readonly IAuditService _audit;
        private readonly IEmailSender _email;
        private readonly AppSettings _app;
        private readonly IMfaService _mfa;
        private readonly ILogger<AuthService> _logger;

        public AuthService(
            SidhContext db,
            IOptions<JwtSettings> jwt,
            IMemoryCache cache,
            ISessionValidator sessions,
            IAuditService audit,
            IEmailSender email,
            IOptions<AppSettings> app,
            IMfaService mfa,
            ILogger<AuthService> logger)
        {
            _db = db;
            _jwt = jwt.Value;
            _cache = cache;
            _sessions = sessions;
            _audit = audit;
            _email = email;
            _app = app.Value;
            _mfa = mfa;
            _logger = logger;
        }

        // ---------------------------------------------------------------- Login
        public async Task<ServiceResult<LoginResponse>> LoginAsync(LoginRequest request)
        {
            try
            {
                // Account lockout. The per-address rate limit slows one source; this
                // bounds guessing against one ACCOUNT from many sources. It is keyed on
                // the typed username (not on whether the account exists), so a lock
                // reveals nothing about which usernames are real.
                if (TryGetLockRemaining(request.UserName, out TimeSpan lockRemaining))
                {
                    _logger.LogWarning("Login refused for {UserName}: account is temporarily locked.", request.UserName);
                    await _audit.LogAsync(null, "LoginLocked", nameof(User), request.UserName);
                    int minutes = Math.Max(1, (int)Math.Ceiling(lockRemaining.TotalMinutes));
                    return ServiceResult<LoginResponse>.Fail(
                        $"Too many failed sign-in attempts. Try again in {minutes} minute(s), or reset your password.",
                        StatusCodes.Status429TooManyRequests);
                }

                User? user = await _db.Users
                    .Include(u => u.Roles)
                    .FirstOrDefaultAsync(u => u.UserName == request.UserName);

                // Same generic message whether the user is missing or the password is
                // wrong, so we don't leak which usernames exist.
                if (user is null || !PasswordHasher.Verify(request.Password, user.PasswordHash))
                {
                    _logger.LogWarning("Failed login attempt for {UserName}", request.UserName);
                    await _audit.LogAsync(user?.UserId, "LoginFailed", nameof(User), request.UserName);
                    if (RegisterLoginFailure(request.UserName))
                    {
                        await _audit.LogAsync(user?.UserId, "AccountLocked", nameof(User), request.UserName);
                    }
                    return ServiceResult<LoginResponse>.Fail("Invalid username or password.", StatusCodes.Status401Unauthorized);
                }

                if (!user.IsActive)
                {
                    _logger.LogWarning("Login attempt for disabled account {UserName}", request.UserName);
                    await _audit.LogAsync(user.UserId, "LoginBlocked", nameof(User), user.UserId.ToString());
                    return ServiceResult<LoginResponse>.Fail("Account is disabled.", StatusCodes.Status403Forbidden);
                }

                // Second step. A correct password alone is not enough when the user has
                // enrolled in two-step verification, or when their role must. NO session
                // is issued here, and the failure counter is deliberately NOT cleared:
                // clearing it on the password alone would let someone who knows the
                // password reset the counter between code guesses and never be locked.
                if (user.MfaEnabled)
                {
                    await _audit.LogAsync(user.UserId, "MfaChallenge", nameof(User), user.UserId.ToString());
                    return ServiceResult<LoginResponse>.Ok(
                        MfaChallengeResponse(user, mfaRequired: true), "Verification code required.");
                }

                if (_mfa.IsRequiredFor(user))
                {
                    await _audit.LogAsync(user.UserId, "MfaSetupRequired", nameof(User), user.UserId.ToString());
                    return ServiceResult<LoginResponse>.Ok(
                        MfaChallengeResponse(user, mfaRequired: false), "Two-step verification setup required.");
                }

                ClearLoginFailures(request.UserName);
                LoginResponse response = await IssueTokensAsync(user);
                await _audit.LogAsync(user.UserId, "Login", nameof(User), user.UserId.ToString());
                return ServiceResult<LoginResponse>.Ok(response, "Login successful.");
            }
            catch (Exception ex) when (SqlRetryStrategy.IsUnavailable(ex))
            {
                // The database did not answer in time, even after the retries. Not the user's credentials: say so, so
                // nobody resets a correct password, and answer 503 so the app reads it as "try again".
                _logger.LogError(ex, "Login for {UserName} failed: the database could not be reached.", request.UserName);
                return ServiceResult<LoginResponse>.Fail(
                    "The service is busy right now. Please try again in a moment.", StatusCodes.Status503ServiceUnavailable);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error during login for {UserName}", request.UserName);
                return ServiceResult<LoginResponse>.Fail("An error occurred during login.", StatusCodes.Status500InternalServerError);
            }
        }

        // ------------------------------------------------- Two-step verification
        private LoginResponse MfaChallengeResponse(User user, bool mfaRequired) => new()
        {
            // No session yet: the token fields are empty on purpose.
            AccessToken = string.Empty,
            RefreshToken = string.Empty,
            UserName = user.UserName,
            MfaRequired = mfaRequired,
            MfaSetupRequired = !mfaRequired,
            MfaToken = _mfa.CreateChallenge(user.UserId, mfaRequired ? MfaPurposes.Login : MfaPurposes.Setup),
        };

        private const string GenericMfaFailure = "The verification step could not be completed. Sign in again.";

        /// <summary>Loads a user with roles for an MFA step, or null.</summary>
        private Task<User?> LoadForMfaAsync(int userId) =>
            _db.Users.Include(u => u.Roles).FirstOrDefaultAsync(u => u.UserId == userId);

        /// <summary>Counts a wrong code against the same lockout as a wrong password.</summary>
        private async Task<ServiceResult<T>> MfaCodeRejectedAsync<T>(User user, string audit)
        {
            await _audit.LogAsync(user.UserId, audit, nameof(User), user.UserId.ToString());
            if (RegisterLoginFailure(user.UserName))
            {
                await _audit.LogAsync(user.UserId, "AccountLocked", nameof(User), user.UserName);
            }

            return ServiceResult<T>.Fail("Invalid verification code.", StatusCodes.Status401Unauthorized);
        }

        public async Task<ServiceResult<LoginResponse>> VerifyMfaAsync(MfaVerifyRequest request)
        {
            if (!_mfa.TryReadChallenge(request.MfaToken, MfaPurposes.Login, out int userId))
            {
                return ServiceResult<LoginResponse>.Fail(GenericMfaFailure, StatusCodes.Status401Unauthorized);
            }

            User? user = await LoadForMfaAsync(userId);
            if (user is null || !user.IsActive)
            {
                return ServiceResult<LoginResponse>.Fail(GenericMfaFailure, StatusCodes.Status401Unauthorized);
            }

            if (TryGetLockRemaining(user.UserName, out TimeSpan lockRemaining))
            {
                await _audit.LogAsync(user.UserId, "LoginLocked", nameof(User), user.UserName);
                int minutes = Math.Max(1, (int)Math.Ceiling(lockRemaining.TotalMinutes));
                return ServiceResult<LoginResponse>.Fail(
                    $"Too many failed sign-in attempts. Try again in {minutes} minute(s), or reset your password.",
                    StatusCodes.Status429TooManyRequests);
            }

            MfaVerifyOutcome outcome = await _mfa.VerifyAsync(user, request.Code);
            if (outcome == MfaVerifyOutcome.Invalid)
            {
                return await MfaCodeRejectedAsync<LoginResponse>(user, "MfaFailed");
            }

            ClearLoginFailures(user.UserName);
            LoginResponse response = await IssueTokensAsync(user);
            await _audit.LogAsync(user.UserId, outcome == MfaVerifyOutcome.RecoveryCode ? "MfaRecoveryCodeUsed" : "MfaVerified",
                nameof(User), user.UserId.ToString(),
                detail: outcome == MfaVerifyOutcome.RecoveryCode
                    ? $"{_mfa.RecoveryCodesRemaining(user)} recovery code(s) left"
                    : null);
            await _audit.LogAsync(user.UserId, "Login", nameof(User), user.UserId.ToString());

            string message = outcome == MfaVerifyOutcome.RecoveryCode
                ? $"Login successful. You have {_mfa.RecoveryCodesRemaining(user)} recovery code(s) left."
                : "Login successful.";
            return ServiceResult<LoginResponse>.Ok(response, message);
        }

        // Enrolment during sign-in, authorised by the challenge token ----------
        public async Task<ServiceResult<MfaSetupStartResponse>> ChallengeSetupStartAsync(MfaChallengeRequest request)
        {
            if (!_mfa.TryReadChallenge(request.MfaToken, MfaPurposes.Setup, out int userId))
            {
                return ServiceResult<MfaSetupStartResponse>.Fail(GenericMfaFailure, StatusCodes.Status401Unauthorized);
            }

            User? user = await LoadForMfaAsync(userId);
            return user is null || !user.IsActive
                ? ServiceResult<MfaSetupStartResponse>.Fail(GenericMfaFailure, StatusCodes.Status401Unauthorized)
                : await StartSetupCoreAsync(user);
        }

        public async Task<ServiceResult<MfaSetupConfirmResponse>> ChallengeSetupConfirmAsync(MfaChallengeConfirmRequest request)
        {
            if (!_mfa.TryReadChallenge(request.MfaToken, MfaPurposes.Setup, out int userId))
            {
                return ServiceResult<MfaSetupConfirmResponse>.Fail(GenericMfaFailure, StatusCodes.Status401Unauthorized);
            }

            User? user = await LoadForMfaAsync(userId);
            if (user is null || !user.IsActive)
            {
                return ServiceResult<MfaSetupConfirmResponse>.Fail(GenericMfaFailure, StatusCodes.Status401Unauthorized);
            }

            ServiceResult<MfaSetupConfirmResponse> confirmed = await ConfirmSetupCoreAsync(user, request.Code);
            if (!confirmed.Success)
            {
                return confirmed;
            }

            // Enrolment was the last thing standing between the password and a session.
            ClearLoginFailures(user.UserName);
            confirmed.Data!.Login = await IssueTokensAsync(user);
            await _audit.LogAsync(user.UserId, "Login", nameof(User), user.UserId.ToString());
            return confirmed;
        }

        // Enrolment by a signed-in user ----------------------------------------
        public async Task<ServiceResult<MfaStatusResponse>> MfaStatusAsync(int userId)
        {
            User? user = await LoadForMfaAsync(userId);
            if (user is null)
            {
                return ServiceResult<MfaStatusResponse>.Fail("User not found.", StatusCodes.Status404NotFound);
            }

            return ServiceResult<MfaStatusResponse>.Ok(new MfaStatusResponse
            {
                Enabled = user.MfaEnabled,
                Required = _mfa.IsRequiredFor(user),
                RecoveryCodesRemaining = user.MfaEnabled ? _mfa.RecoveryCodesRemaining(user) : 0,
            }, "Success");
        }

        public async Task<ServiceResult<MfaSetupStartResponse>> MfaSetupStartAsync(int userId)
        {
            User? user = await LoadForMfaAsync(userId);
            return user is null
                ? ServiceResult<MfaSetupStartResponse>.Fail("User not found.", StatusCodes.Status404NotFound)
                : await StartSetupCoreAsync(user);
        }

        public async Task<ServiceResult<MfaSetupConfirmResponse>> MfaSetupConfirmAsync(int userId, MfaConfirmRequest request)
        {
            User? user = await LoadForMfaAsync(userId);
            return user is null
                ? ServiceResult<MfaSetupConfirmResponse>.Fail("User not found.", StatusCodes.Status404NotFound)
                : await ConfirmSetupCoreAsync(user, request.Code);
        }

        public async Task<ServiceResult<string>> MfaDisableAsync(int userId, MfaDisableRequest request)
        {
            User? user = await LoadForMfaAsync(userId);
            if (user is null)
            {
                return ServiceResult<string>.Fail("User not found.", StatusCodes.Status404NotFound);
            }

            if (!user.MfaEnabled)
            {
                return ServiceResult<string>.Fail("Two-step verification is not turned on.", StatusCodes.Status409Conflict);
            }

            // Turning off a second factor is exactly what someone with a stolen session
            // would do first, so it needs the password AND a current code, and is refused
            // outright for roles that must use it.
            if (_mfa.IsRequiredFor(user))
            {
                return ServiceResult<string>.Fail(
                    "Two-step verification is required for your role and cannot be turned off.",
                    StatusCodes.Status403Forbidden);
            }

            if (!PasswordHasher.Verify(request.Password, user.PasswordHash))
            {
                return await MfaCodeRejectedAsync<string>(user, "MfaDisableFailed");
            }

            if (await _mfa.VerifyAsync(user, request.Code) == MfaVerifyOutcome.Invalid)
            {
                return await MfaCodeRejectedAsync<string>(user, "MfaDisableFailed");
            }

            await _mfa.DisableAsync(user);
            await RevokeAllUserTokensAsync(user.UserId);
            await _db.SaveChangesAsync();
            await _audit.LogAsync(user.UserId, "MfaDisabled", nameof(User), user.UserId.ToString());
            return ServiceResult<string>.Ok("Two-step verification turned off.", "Two-step verification turned off. Please sign in again.");
        }

        private async Task<ServiceResult<MfaSetupStartResponse>> StartSetupCoreAsync(User user)
        {
            try
            {
                MfaSetupStartResponse? started = await _mfa.StartSetupAsync(user);
                if (started is null)
                {
                    return ServiceResult<MfaSetupStartResponse>.Fail(
                        "Two-step verification is already turned on. Turn it off first to enrol a different device.",
                        StatusCodes.Status409Conflict);
                }

                await _audit.LogAsync(user.UserId, "MfaSetupStarted", nameof(User), user.UserId.ToString());
                return ServiceResult<MfaSetupStartResponse>.Ok(started, "Scan the code with your authenticator app, then enter the code it shows.");
            }
            catch (InvalidOperationException ex)
            {
                // Mfa:EncryptionKey missing. The detail is for the log, not the caller.
                _logger.LogError(ex, "Two-step verification enrolment could not start.");
                return ServiceResult<MfaSetupStartResponse>.Fail(
                    "Two-step verification is not available right now. Contact an administrator.",
                    StatusCodes.Status503ServiceUnavailable);
            }
        }

        private async Task<ServiceResult<MfaSetupConfirmResponse>> ConfirmSetupCoreAsync(User user, string code)
        {
            if (TryGetLockRemaining(user.UserName, out _))
            {
                return ServiceResult<MfaSetupConfirmResponse>.Fail(
                    "Too many failed attempts. Try again later.", StatusCodes.Status429TooManyRequests);
            }

            IReadOnlyList<string>? recoveryCodes = await _mfa.ConfirmSetupAsync(user, code);
            if (recoveryCodes is null)
            {
                return await MfaCodeRejectedAsync<MfaSetupConfirmResponse>(user, "MfaSetupFailed");
            }

            await _audit.LogAsync(user.UserId, "MfaEnrolled", nameof(User), user.UserId.ToString());
            return ServiceResult<MfaSetupConfirmResponse>.Ok(
                new MfaSetupConfirmResponse { RecoveryCodes = recoveryCodes.ToList() },
                "Two-step verification is on. Save your recovery codes now: they are shown only once.");
        }

        // -------------------------------------------------------- Refresh token
        public async Task<ServiceResult<LoginResponse>> RefreshTokenAsync(RefreshTokenRequest request)
        {
            // Stored as a hash. A row written before hashing was introduced still holds
            // the bare token, so that form is accepted too — but never when the caller
            // presents something already shaped like a stored hash, which would
            // otherwise match a leaked database value directly.
            string presented = request.RefreshToken;
            string presentedHash = RefreshTokenHasher.Hash(presented);
            bool allowLegacy = !RefreshTokenHasher.LooksHashed(presented);

            Refreshtoken? stored = await _db.Refreshtokens
                .FirstOrDefaultAsync(t => t.RefreshToken == presentedHash
                                          || (allowLegacy && t.RefreshToken == presented));

            if (stored is null || stored.IsActive != true)
            {
                // A miss or reuse of an already-revoked token is a meaningful signal —
                // reuse in particular can indicate a stolen refresh token.
                _logger.LogWarning("Refresh token rejected: unknown or already-revoked token presented.");
                return ServiceResult<LoginResponse>.Fail("Invalid refresh token.", StatusCodes.Status401Unauthorized);
            }

            if (stored.ExpiresAt is not null && stored.ExpiresAt <= DateTime.UtcNow)
            {
                stored.IsActive = false;
                await _db.SaveChangesAsync();
                _logger.LogInformation("Refresh token expired for user {UserId}.", stored.UserId);
                return ServiceResult<LoginResponse>.Fail("Refresh token has expired.", StatusCodes.Status401Unauthorized);
            }

            // Idle timeout. The request filter (SessionValidator) only sees a session while its 15-minute access token
            // is still valid; after that the next step is always this refresh, so without the same check here a session
            // left alone for a day would simply be renewed. Activity is any call to the API (a push in progress keeps
            // the session alive), recorded on the row at most once a minute.
            DateTime lastSeen = stored.LastActivityAt ?? stored.CreatedAt ?? DateTime.UtcNow;
            if (DateTime.UtcNow - lastSeen > TimeSpan.FromMinutes(IdleMinutes))
            {
                stored.IsActive = false;
                stored.RevokedReason = "IdleTimeout";
                _sessions.RevokeToken(stored.TokenId);
                await _db.SaveChangesAsync();
                _logger.LogInformation("Refresh refused for user {UserId}: session idle for {Minutes} minute(s).",
                    stored.UserId, (int)(DateTime.UtcNow - lastSeen).TotalMinutes);
                return ServiceResult<LoginResponse>.Fail("Your session expired. Please sign in again.", StatusCodes.Status401Unauthorized);
            }

            User? user = await _db.Users
                .Include(u => u.Roles)
                .FirstOrDefaultAsync(u => u.UserId == stored.UserId);

            if (user is null || !user.IsActive)
            {
                _logger.LogWarning("Refresh token presented for inactive/missing user {UserId}.", stored.UserId);
                return ServiceResult<LoginResponse>.Fail("User no longer active.", StatusCodes.Status401Unauthorized);
            }

            // A session opened before two-step verification became mandatory for this role must not
            // be renewed forever past it: refreshing never asks for a code, so without this check an
            // administrator who signed in the day before enforcement is switched on would stay in
            // without ever enrolling. The refusal ends the session; signing in again goes through
            // enrolment (MfaSetupRequired). It cannot affect anyone while Mfa:Enforce is off.
            if (!user.MfaEnabled && _mfa.IsRequiredFor(user))
            {
                stored.IsActive = false;
                stored.RevokedReason = "MfaEnrolmentRequired";
                _sessions.RevokeToken(stored.TokenId);
                await _db.SaveChangesAsync();
                await _audit.LogAsync(user.UserId, "TokenRefreshBlocked", nameof(User), user.UserId.ToString(),
                    detail: "Two-step verification is required for the role and not yet enrolled");
                return ServiceResult<LoginResponse>.Fail(
                    "Two-step verification setup is required. Please sign in again.", StatusCodes.Status401Unauthorized);
            }

            // Rotate: revoke the used token and issue a brand-new pair. The access
            // token issued with the old refresh token dies with it, so a captured
            // pair cannot outlive the rotation that replaced it.
            stored.IsActive = false;
            stored.RevokedReason = "Refreshed";
            _sessions.RevokeToken(stored.TokenId);

            LoginResponse response = await IssueTokensAsync(user);
            await _audit.LogAsync(user.UserId, "TokenRefresh", nameof(User), user.UserId.ToString());
            return ServiceResult<LoginResponse>.Ok(response, "Token refreshed.");
        }

        // --------------------------------------------------------------- Logout
        /// <summary>
        /// Ends the session. Works without a valid access token: the refresh token alone may end its own session (whoever
        /// holds it could use it, so letting them close it gives nothing away), which means signing out still works, and
        /// at once, after the 15-minute access token has run out. With neither, there is nothing to end.
        /// </summary>
        public async Task<ServiceResult<string>> LogoutAsync(int userId, string? refreshToken)
        {
            if (userId <= 0 && string.IsNullOrWhiteSpace(refreshToken))
            {
                return ServiceResult<string>.Ok("Logged out.", "Logged out.");
            }

            IQueryable<Refreshtoken> query = _db.Refreshtokens.Where(t => t.IsActive == true);
            if (userId > 0)
            {
                query = query.Where(t => t.UserId == userId);
            }

            if (!string.IsNullOrWhiteSpace(refreshToken))
            {
                string hash = RefreshTokenHasher.Hash(refreshToken);
                bool allowLegacy = !RefreshTokenHasher.LooksHashed(refreshToken);
                query = query.Where(t => t.RefreshToken == hash
                                         || (allowLegacy && t.RefreshToken == refreshToken));
            }

            List<Refreshtoken> tokens = await query.ToListAsync();
            foreach (Refreshtoken token in tokens)
            {
                token.IsActive = false;
                token.RevokedReason = "Logout";

                // Deactivating the row is what makes logout stick across restarts and
                // instances; this also drops the access token's JTI into the in-process
                // deny list so a replay is refused without even a database read
                // (security assessment finding 5).
                _sessions.RevokeToken(token.TokenId);
            }

            if (tokens.Count == 0 && userId <= 0)
            {
                // An unknown or already-closed token: nothing changed, nothing to record.
                return ServiceResult<string>.Ok("Logged out.", "Logged out.");
            }

            await _db.SaveChangesAsync();
            int auditUserId = userId > 0 ? userId : tokens[0].UserId;
            await _audit.LogAsync(auditUserId, "Logout", nameof(User), auditUserId.ToString());
            return ServiceResult<string>.Ok("Logged out.", "Logged out.");
        }

        /// <summary>Minutes without any call to the API after which a session ends (Jwt:IdleTimeoutMinutes, 60 if unset).</summary>
        private int IdleMinutes => _jwt.IdleTimeoutMinutes > 0 ? _jwt.IdleTimeoutMinutes : 60;

        // ------------------------------------------------------- Change password
        public async Task<ServiceResult<string>> ChangePasswordAsync(int userId, ChangePasswordRequest request)
        {
            User? user = await _db.Users.FirstOrDefaultAsync(u => u.UserId == userId);
            if (user is null)
                return ServiceResult<string>.Fail("User not found.", StatusCodes.Status404NotFound);

            if (!PasswordHasher.Verify(request.CurrentPassword, user.PasswordHash))
            {
                _logger.LogWarning("Change-password rejected for user {UserId}: current password did not match.", userId);
                await _audit.LogAsync(userId, "PasswordChangeFailed", nameof(User), userId.ToString());
                return ServiceResult<string>.Fail("Current password is incorrect.", StatusCodes.Status400BadRequest);
            }

            user.PasswordHash = PasswordHasher.Hash(request.NewPassword);
            await RevokeAllUserTokensAsync(userId);
            await _db.SaveChangesAsync();
            await _audit.LogAsync(userId, "PasswordChanged", nameof(User), userId.ToString());

            return ServiceResult<string>.Ok("Password changed.", "Password changed successfully.");
        }

        // ------------------------------------------------------- Forgot password
        public async Task<ServiceResult<string>> ForgotPasswordAsync(ForgotPasswordRequest request)
        {
            // Identical response whether or not the email is registered, so the endpoint
            // cannot be used to discover accounts.
            const string genericMessage = "If the email exists, a reset link has been sent.";

            User? user = await _db.Users
                .FirstOrDefaultAsync(u => u.Email == request.Email && u.IsActive);

            if (user is null)
                return ServiceResult<string>.Ok(string.Empty, genericMessage);

            string resetToken = GenerateSecureToken();
            _cache.Set(
                ResetCacheKeyPrefix + resetToken,
                user.UserId,
                new MemoryCacheEntryOptions().SetAbsoluteExpiration(TimeSpan.FromMinutes(15)));

            _logger.LogInformation("Password reset token generated for user {UserId}", user.UserId);
            await _audit.LogAsync(user.UserId, "PasswordResetRequested", nameof(User), user.UserId.ToString());

            // The token reaches the account owner only through the e-mailed link. It is
            // never returned or logged: returning it let anyone who knew an operator's
            // email reset their password. A delivery failure is logged and audited but
            // still answered with the generic message, so the response never reveals
            // whether the email is registered.
            bool sent = await SendResetEmailAsync(user, resetToken);
            if (!sent)
                await _audit.LogAsync(user.UserId, "PasswordResetEmailFailed", nameof(User), user.UserId.ToString());

            return ServiceResult<string>.Ok(string.Empty, genericMessage);
        }

        private async Task<bool> SendResetEmailAsync(User user, string resetToken)
        {
            if (string.IsNullOrWhiteSpace(_app.PublicBaseUrl))
            {
                _logger.LogError("Password reset e-mail not sent for user {UserId}: App:PublicBaseUrl is not configured.", user.UserId);
                return false;
            }

            string link = $"{_app.PublicBaseUrl.TrimEnd('/')}/reset-password?token={Uri.EscapeDataString(resetToken)}";
            string name = WebUtility.HtmlEncode(string.IsNullOrWhiteSpace(user.FullName) ? user.UserName : user.FullName);
            string href = WebUtility.HtmlEncode(link);

            string body =
                $"<p>Hello {name},</p>" +
                "<p>We received a request to reset the password for your SIDH Campaign account.</p>" +
                $"<p><a href=\"{href}\">Reset your password</a></p>" +
                "<p>This link expires in 15 minutes and can be used once. " +
                "If you did not request a password reset, ignore this e-mail; your password will not change.</p>";

            bool sent = await _email.SendAsync(user.Email!, "Reset your SIDH Campaign password", body);
            if (!sent)
                _logger.LogWarning("Password reset e-mail could not be sent for user {UserId}.", user.UserId);

            return sent;
        }

        // -------------------------------------------------------- Reset password
        public async Task<ServiceResult<string>> ResetPasswordAsync(ResetPasswordRequest request)
        {
            if (UserInvites.LooksLikeInvite(request.Token))
            {
                return await AcceptInviteAsync(request);
            }

            string cacheKey = ResetCacheKeyPrefix + request.Token;
            if (!_cache.TryGetValue(cacheKey, out int userId))
            {
                _logger.LogWarning("Password reset rejected: invalid or expired token presented.");
                return ServiceResult<string>.Fail("Invalid or expired reset token.", StatusCodes.Status400BadRequest);
            }

            User? user = await _db.Users.FirstOrDefaultAsync(u => u.UserId == userId);
            if (user is null)
                return ServiceResult<string>.Fail("User not found.", StatusCodes.Status404NotFound);

            user.PasswordHash = PasswordHasher.Hash(request.NewPassword);
            await RevokeAllUserTokensAsync(userId);
            await _db.SaveChangesAsync();

            _cache.Remove(cacheKey);

            // A successful reset proves control of the mailbox, so it also lifts any
            // lockout: an account cannot be locked out of its own recovery.
            User? resetUser = await _db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.UserId == userId);
            if (resetUser is not null)
            {
                ClearLoginFailures(resetUser.UserName);
            }

            await _audit.LogAsync(userId, "PasswordReset", nameof(User), userId.ToString());
            return ServiceResult<string>.Ok("Password reset.", "Password has been reset successfully.");
        }

        /// <summary>A new user choosing their first password from the e-mailed link (see <see cref="UserInvites"/>).</summary>
        private async Task<ServiceResult<string>> AcceptInviteAsync(ResetPasswordRequest request)
        {
            User? user = UserInvites.TryReadUserId(request.Token, out int userId)
                ? await _db.Users.FirstOrDefaultAsync(u => u.UserId == userId)
                : null;

            if (user is null || !user.IsActive
                || !UserInvites.IsValid(request.Token, user.UserId, user.PasswordHash, _jwt.Key, DateTimeOffset.UtcNow))
            {
                _logger.LogWarning("Set-password rejected: invalid, used or expired invitation presented.");
                return ServiceResult<string>.Fail(
                    "This link has expired or was already used. Ask your administrator to send it again.",
                    StatusCodes.Status400BadRequest);
            }

            // From here the link is dead: it was signed over the placeholder that this replaces.
            user.PasswordHash = PasswordHasher.Hash(request.NewPassword);
            await _db.SaveChangesAsync();
            ClearLoginFailures(user.UserName);
            await _audit.LogAsync(user.UserId, "PasswordSetFromInvite", nameof(User), user.UserId.ToString());
            return ServiceResult<string>.Ok("Password set.", "Your password is set. You can sign in now.");
        }

        // ------------------------------------------------------------- Lockout
        // Held in the in-process cache, so no schema change is needed. It is per
        // application instance: with several instances behind a load balancer the
        // effective limit is the threshold times the instance count, which still
        // bounds guessing. Entries expire on their own, so a flood of made-up
        // usernames cannot grow memory without limit.
        private const int MaxFailedLogins = 10;
        private static readonly TimeSpan LockoutDuration = TimeSpan.FromMinutes(15);
        private const string LoginFailurePrefix = "loginfail:";

        private sealed class LoginFailureState
        {
            public int Count;
            public DateTime? LockedUntilUtc;
        }

        private static string FailureKey(string userName) =>
            LoginFailurePrefix + (userName ?? string.Empty).Trim().ToLowerInvariant();

        private bool TryGetLockRemaining(string userName, out TimeSpan remaining)
        {
            remaining = TimeSpan.Zero;
            if (_cache.TryGetValue(FailureKey(userName), out LoginFailureState? state)
                && state is not null)
            {
                lock (state)
                {
                    if (state.LockedUntilUtc is DateTime until && until > DateTime.UtcNow)
                    {
                        remaining = until - DateTime.UtcNow;
                        return true;
                    }
                }
            }

            return false;
        }

        /// <summary>Counts a failed attempt. Returns true when this one triggered the lock.</summary>
        private bool RegisterLoginFailure(string userName)
        {
            string key = FailureKey(userName);
            LoginFailureState state = _cache.GetOrCreate(key, entry =>
            {
                entry.AbsoluteExpirationRelativeToNow = LockoutDuration;
                return new LoginFailureState();
            })!;

            lock (state)
            {
                state.Count++;
                if (state.Count >= MaxFailedLogins && state.LockedUntilUtc is null)
                {
                    state.LockedUntilUtc = DateTime.UtcNow.Add(LockoutDuration);

                    // Re-store so the entry outlives the lock rather than expiring
                    // with the failure window that started at the first attempt.
                    _cache.Set(key, state, LockoutDuration);
                    return true;
                }
            }

            return false;
        }

        private void ClearLoginFailures(string userName) => _cache.Remove(FailureKey(userName));

        // ------------------------------------------------------------- Helpers
        private async Task<LoginResponse> IssueTokensAsync(User user)
        {
            (string accessToken, string jti, DateTime accessExpires) = GenerateAccessToken(user);
            string refreshToken = GenerateSecureToken();
            DateTime now = DateTime.UtcNow;

            await EnforceSessionLimitAsync(user.UserId);

            _db.Refreshtokens.Add(new Refreshtoken
            {
                UserId = user.UserId,
                TokenId = jti,
                // Only the hash is stored; the raw value goes to the client below.
                RefreshToken = RefreshTokenHasher.Hash(refreshToken),
                IsActive = true,
                ExpiresAt = now.AddDays(_jwt.RefreshTokenDays),
                CreatedAt = now,
                // Seeded now so the idle clock starts at issue, not at first use.
                LastActivityAt = now,
            });
            await _db.SaveChangesAsync();

            return new LoginResponse
            {
                AccessToken = accessToken,
                RefreshToken = refreshToken,
                AccessTokenExpiresAt = accessExpires,
                IdleTimeoutMinutes = IdleMinutes,
                UserId = user.UserId,
                UserName = user.UserName,
                FullName = user.FullName,
                Email = user.Email,
                Roles = user.Roles.Select(r => r.RoleName).ToList()
            };
        }

        /// <summary>
        /// Caps how many sessions one account may hold at once (security assessment
        /// finding 6, "Concurrent Session Vulnerability"), closing the oldest first
        /// so the sign-in that is happening now always succeeds.
        ///
        /// Called BEFORE the new row is added, so the limit counts sessions that
        /// already exist and the incoming one takes the freed slot. Configure with
        /// Jwt:MaxConcurrentSessions — 1 makes a new sign-in end the previous one,
        /// 0 or below disables the cap.
        /// </summary>
        private async Task EnforceSessionLimitAsync(int userId)
        {
            int limit = _jwt.MaxConcurrentSessions;
            if (limit <= 0)
            {
                return;
            }

            List<Refreshtoken> active = (await _db.Refreshtokens
                    .Where(t => t.UserId == userId && t.IsActive == true)
                    .OrderByDescending(t => t.LastActivityAt ?? t.CreatedAt)
                    .ToListAsync())
                // Re-filter in memory. On the refresh path the caller has already
                // set the outgoing row's IsActive to false but has not saved yet,
                // so the database still reports it active and SQL still returns it.
                // EF then hands back the tracked instance — already false — and
                // counting it would retire one more live session than intended.
                .Where(t => t.IsActive == true)
                .ToList();

            // Keep the (limit - 1) most recently used; the new session is the last slot.
            foreach (Refreshtoken stale in active.Skip(Math.Max(0, limit - 1)))
            {
                stale.IsActive = false;
                stale.RevokedReason = "Superseded";
                _sessions.RevokeToken(stale.TokenId);
            }

            if (active.Count >= limit)
            {
                _logger.LogInformation(
                    "Closed {Count} older session(s) for user {UserId} on sign-in (limit {Limit}).",
                    active.Count - Math.Max(0, limit - 1), userId, limit);
            }
        }

        private (string token, string jti, DateTime expires) GenerateAccessToken(User user)
        {
            string jti = Guid.NewGuid().ToString();

            var claims = new List<Claim>
            {
                new(JwtRegisteredClaimNames.Sub, user.UserId.ToString()),
                new(JwtRegisteredClaimNames.Jti, jti),
                new(ClaimTypes.NameIdentifier, user.UserId.ToString()),
                new(ClaimTypes.Name, user.UserName)
            };

            if (!string.IsNullOrEmpty(user.Email))
                claims.Add(new Claim(JwtRegisteredClaimNames.Email, user.Email));

            foreach (Role role in user.Roles)
                claims.Add(new Claim(ClaimTypes.Role, role.RoleName));

            var key = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(_jwt.Key));
            var credentials = new SigningCredentials(key, SecurityAlgorithms.HmacSha256);
            DateTime expires = DateTime.UtcNow.AddMinutes(_jwt.AccessTokenMinutes);

            var token = new JwtSecurityToken(
                issuer: _jwt.Issuer,
                audience: _jwt.Audience,
                claims: claims,
                notBefore: DateTime.UtcNow,
                expires: expires,
                signingCredentials: credentials);

            return (new JwtSecurityTokenHandler().WriteToken(token), jti, expires);
        }

        private async Task RevokeAllUserTokensAsync(int userId)
        {
            List<Refreshtoken> tokens = await _db.Refreshtokens
                .Where(t => t.UserId == userId && t.IsActive == true)
                .ToListAsync();

            foreach (Refreshtoken token in tokens)
            {
                token.IsActive = false;
                token.RevokedReason = "PasswordChanged";

                // A password change must end every session immediately, including
                // the access tokens already in circulation — otherwise a stolen
                // token keeps working after the user has changed the credential
                // precisely to stop it.
                _sessions.RevokeToken(token.TokenId);
            }
        }

        private static string GenerateSecureToken() =>
            Convert.ToBase64String(RandomNumberGenerator.GetBytes(64));
    }
}
