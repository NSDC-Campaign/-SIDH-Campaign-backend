using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using SIDH_Api.DTOs.Auth;
using SIDH_Api.Entities;
using SIDH_Api.Helpers;
using SIDH_Api.Interfaces;

namespace SIDH_Api.Services
{
    public class MfaService : IMfaService
    {
        private readonly SidhContext _db;
        private readonly IMfaSecretProtector _protector;
        private readonly MfaSettings _settings;
        private readonly MfaChallengeTokens _challenges;
        private readonly ILogger<MfaService> _logger;

        public MfaService(
            SidhContext db,
            IMfaSecretProtector protector,
            IOptions<MfaSettings> settings,
            IOptions<JwtSettings> jwt,
            ILogger<MfaService> logger)
        {
            _db = db;
            _protector = protector;
            _settings = settings.Value;
            _challenges = new MfaChallengeTokens(jwt.Value, settings.Value);
            _logger = logger;
        }

        public bool IsRequiredFor(User user) =>
            _settings.Enforce
            && user.Roles.Any(role => _settings.RequiredRoles
                .Contains(role.RoleName, StringComparer.OrdinalIgnoreCase));

        public string CreateChallenge(int userId, string purpose) => _challenges.Create(userId, purpose);

        public bool TryReadChallenge(string? token, string purpose, out int userId) =>
            _challenges.TryRead(token, purpose, out userId);

        public int RecoveryCodesRemaining(User user) => RecoveryCodes.Count(user.MfaRecoveryCodes);

        // ----------------------------------------------------------- Enrolment
        public async Task<MfaSetupStartResponse?> StartSetupAsync(User user, CancellationToken cancellationToken = default)
        {
            if (user.MfaEnabled)
            {
                return null;
            }

            byte[] secret = Totp.GenerateSecret();
            string protectedSecret = _protector.Protect(secret);

            // Written directly rather than through the tracked entity: nothing else
            // about the user should be saved as a side effect of this call.
            await _db.Users.Where(u => u.UserId == user.UserId && !u.MfaEnabled)
                .ExecuteUpdateAsync(set => set
                    .SetProperty(u => u.MfaSecret, protectedSecret)
                    .SetProperty(u => u.MfaLastStep, (long?)null), cancellationToken);
            user.MfaSecret = protectedSecret;
            user.MfaLastStep = null;

            string base32 = Totp.ToBase32(secret);
            string label = Uri.EscapeDataString($"{_settings.Issuer}:{user.UserName}");
            string issuer = Uri.EscapeDataString(_settings.Issuer);
            string uri = $"otpauth://totp/{label}?secret={base32}&issuer={issuer}&algorithm=SHA1&digits={Totp.Digits}&period={Totp.PeriodSeconds}";

            return new MfaSetupStartResponse { Secret = base32, OtpAuthUri = uri, Issuer = _settings.Issuer };
        }

        public async Task<IReadOnlyList<string>?> ConfirmSetupAsync(
            User user, string code, CancellationToken cancellationToken = default)
        {
            if (user.MfaEnabled || string.IsNullOrEmpty(user.MfaSecret)
                || !_protector.TryUnprotect(user.MfaSecret, out byte[] secret))
            {
                return null;
            }

            if (!Totp.Verify(secret, code, DateTimeOffset.UtcNow, -1, out long step))
            {
                return null;
            }

            (IReadOnlyList<string> codes, string storedJson) = RecoveryCodes.Generate(Math.Max(1, _settings.RecoveryCodeCount));
            DateTime now = DateTime.UtcNow;

            // Conditional on the secret being the one just verified and enrolment not
            // already confirmed, so two overlapping confirmations cannot both succeed.
            string expectedSecret = user.MfaSecret;
            int updated = await _db.Users
                .Where(u => u.UserId == user.UserId && !u.MfaEnabled && u.MfaSecret == expectedSecret)
                .ExecuteUpdateAsync(set => set
                    .SetProperty(u => u.MfaEnabled, true)
                    .SetProperty(u => u.MfaRecoveryCodes, storedJson)
                    .SetProperty(u => u.MfaLastStep, (long?)step)
                    .SetProperty(u => u.MfaEnrolledAt, (DateTime?)now), cancellationToken);

            if (updated == 0)
            {
                return null;
            }

            user.MfaEnabled = true;
            user.MfaRecoveryCodes = storedJson;
            user.MfaLastStep = step;
            user.MfaEnrolledAt = now;
            return codes;
        }

        // -------------------------------------------------------- Verification
        public async Task<MfaVerifyOutcome> VerifyAsync(User user, string code, CancellationToken cancellationToken = default)
        {
            if (!user.MfaEnabled || string.IsNullOrEmpty(user.MfaSecret))
            {
                return MfaVerifyOutcome.Invalid;
            }

            if (RecoveryCodes.LooksLikeRecoveryCode(code))
            {
                return await TryRecoveryCodeAsync(user, code, cancellationToken)
                    ? MfaVerifyOutcome.RecoveryCode
                    : MfaVerifyOutcome.Invalid;
            }

            if (!_protector.TryUnprotect(user.MfaSecret, out byte[] secret))
            {
                // The stored secret cannot be read: wrong or missing Mfa:EncryptionKey.
                // Fail closed, and say so in the log where an operator will look.
                _logger.LogError(
                    "Two-step verification secret for user {UserId} could not be decrypted. "
                    + "Check Mfa:EncryptionKey; the key may have changed since enrolment.", user.UserId);
                return MfaVerifyOutcome.Invalid;
            }

            if (!Totp.Verify(secret, code, DateTimeOffset.UtcNow, user.MfaLastStep ?? -1, out long step))
            {
                return MfaVerifyOutcome.Invalid;
            }

            // Atomic "only if newer": of two requests carrying the same code at the same
            // moment, exactly one updates a row and the other is refused as a replay.
            int updated = await _db.Users
                .Where(u => u.UserId == user.UserId && (u.MfaLastStep == null || u.MfaLastStep < step))
                .ExecuteUpdateAsync(set => set.SetProperty(u => u.MfaLastStep, (long?)step), cancellationToken);

            if (updated == 0)
            {
                _logger.LogWarning("Two-step code replay refused for user {UserId}.", user.UserId);
                return MfaVerifyOutcome.Invalid;
            }

            user.MfaLastStep = step;
            return MfaVerifyOutcome.AuthenticatorCode;
        }

        private async Task<bool> TryRecoveryCodeAsync(User user, string code, CancellationToken cancellationToken)
        {
            string? before = user.MfaRecoveryCodes;
            if (!RecoveryCodes.TryConsume(before, code, out string after, out _))
            {
                return false;
            }

            // Conditional on the list being unchanged, so one code cannot be spent twice
            // by two simultaneous requests.
            int updated = await _db.Users
                .Where(u => u.UserId == user.UserId && u.MfaRecoveryCodes == before)
                .ExecuteUpdateAsync(set => set.SetProperty(u => u.MfaRecoveryCodes, after), cancellationToken);

            if (updated == 0)
            {
                return false;
            }

            user.MfaRecoveryCodes = after;
            return true;
        }

        public async Task DisableAsync(User user, CancellationToken cancellationToken = default)
        {
            await _db.Users.Where(u => u.UserId == user.UserId)
                .ExecuteUpdateAsync(set => set
                    .SetProperty(u => u.MfaEnabled, false)
                    .SetProperty(u => u.MfaSecret, (string?)null)
                    .SetProperty(u => u.MfaRecoveryCodes, (string?)null)
                    .SetProperty(u => u.MfaLastStep, (long?)null)
                    .SetProperty(u => u.MfaEnrolledAt, (DateTime?)null), cancellationToken);

            user.MfaEnabled = false;
            user.MfaSecret = null;
            user.MfaRecoveryCodes = null;
            user.MfaLastStep = null;
            user.MfaEnrolledAt = null;
        }
    }
}
