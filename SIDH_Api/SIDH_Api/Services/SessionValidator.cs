using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using SIDH_Api.Entities;
using SIDH_Api.Helpers;
using SIDH_Api.Interfaces;

namespace SIDH_Api.Services
{
    /// <summary>
    /// Decides whether an otherwise-valid JWT still corresponds to a live session.
    /// Answers two findings from the security assessment:
    ///
    ///   5. "Application Token Not Invalidated After Logout" — a JWT is
    ///      self-contained, so signature and expiry checks alone cannot know the
    ///      user has logged out. Every access token is issued alongside a
    ///      Refreshtoken row carrying its JTI, and that row is what logout
    ///      deactivates. Checking the JTI here is what makes logout actually end
    ///      the session rather than merely delete the client's copy of the token.
    ///
    ///   7. "Insufficient Session Timeout" — the row also records when it was last
    ///      used, so a session idle beyond Jwt:IdleTimeoutMinutes is refused even
    ///      though the JWT itself has not expired.
    ///
    /// Cost and caching. The revocation check must be exact — a cached "still
    /// valid" verdict would keep a logged-out token working for the life of the
    /// cache entry, which is the very thing the finding describes. So a live
    /// session costs one indexed lookup per request. Only the REVOKED verdict is
    /// cached, because revocation is one-way: once a session is dead it can never
    /// become live again, so a replayed token is rejected from memory thereafter
    /// and cannot be used to generate database load.
    /// </summary>
    public class SessionValidator : ISessionValidator
    {
        /// <summary>
        /// How stale LastActivityAt may get before it is written again. Without
        /// this every request would be a write; with it the column costs at most
        /// one update per session per minute while staying accurate enough for an
        /// idle timeout measured in tens of minutes.
        /// </summary>
        private static readonly TimeSpan ActivityWriteInterval = TimeSpan.FromMinutes(1);

        private readonly SidhContext _db;
        private readonly IMemoryCache _cache;
        private readonly JwtSettings _jwt;
        private readonly ILogger<SessionValidator> _logger;

        public SessionValidator(
            SidhContext db,
            IMemoryCache cache,
            IOptions<JwtSettings> jwt,
            ILogger<SessionValidator> logger)
        {
            _db = db;
            _cache = cache;
            _jwt = jwt.Value;
            _logger = logger;
        }

        public async Task<bool> IsSessionActiveAsync(ClaimsPrincipal principal, CancellationToken cancellationToken = default)
        {
            string? jti = principal.FindFirst(JwtRegisteredClaimNames.Jti)?.Value;
            if (string.IsNullOrWhiteSpace(jti))
            {
                // A token without a JTI predates session tracking and cannot be tied
                // to a session row. Refuse it rather than grant an unrevocable pass.
                _logger.LogWarning("Rejected an access token that carries no JTI claim.");
                return false;
            }

            if (_cache.TryGetValue(RevokedKey(jti), out _))
            {
                return false;
            }

            // Deadlock-safe by shape. The page fires several requests at once with the
            // same token, and when the activity write falls due they all update this
            // row together. So the read takes only columns held in
            // IX_Refreshtokens_TokenId (it never touches the table row, which the
            // update locks first), and the writes are single conditional UPDATEs
            // that lock in one order, rather than read-then-save.
            var session = await _db.Refreshtokens.AsNoTracking()
                .Where(t => t.TokenId == jti)
                .Select(t => new { t.UserId, t.IsActive, t.LastActivityAt })
                .FirstOrDefaultAsync(cancellationToken);

            if (session is null || session.IsActive != true)
            {
                Revoke(jti);
                return false;
            }

            DateTime now = DateTime.UtcNow;

            // Rows issued since session tracking began always carry LastActivityAt;
            // only an older row falls back to its issue time.
            DateTime lastSeen = session.LastActivityAt
                ?? await _db.Refreshtokens.AsNoTracking()
                    .Where(t => t.TokenId == jti)
                    .Select(t => t.CreatedAt)
                    .FirstOrDefaultAsync(cancellationToken)
                ?? now;

            // Idle timeout. Measured from last use, not from issue, so an active
            // user is never interrupted and an abandoned session always closes.
            int idleMinutes = _jwt.IdleTimeoutMinutes > 0 ? _jwt.IdleTimeoutMinutes : 60;
            if (now - lastSeen > TimeSpan.FromMinutes(idleMinutes))
            {
                await _db.Refreshtokens
                    .Where(t => t.TokenId == jti && t.IsActive == true)
                    .ExecuteUpdateAsync(set => set
                        .SetProperty(t => t.IsActive, false)
                        .SetProperty(t => t.RevokedReason, "IdleTimeout"), cancellationToken);

                Revoke(jti);
                _logger.LogInformation(
                    "Session for user {UserId} closed after {Minutes} minute(s) idle.",
                    session.UserId, (int)(now - lastSeen).TotalMinutes);
                return false;
            }

            if (now - lastSeen >= ActivityWriteInterval)
            {
                // The staleness test is repeated in the WHERE, so of several requests
                // arriving together only the first writes; the rest match no row.
                DateTime staleBefore = now - ActivityWriteInterval;
                await _db.Refreshtokens
                    .Where(t => t.TokenId == jti && t.IsActive == true
                                && (t.LastActivityAt == null || t.LastActivityAt <= staleBefore))
                    .ExecuteUpdateAsync(set => set.SetProperty(t => t.LastActivityAt, (DateTime?)now), cancellationToken);
            }

            return true;
        }

        public void RevokeToken(string? jti)
        {
            if (!string.IsNullOrWhiteSpace(jti))
            {
                Revoke(jti);
            }
        }

        /// <summary>
        /// Remembers a dead JTI so replays never reach the database again. Held for
        /// the access token's own lifetime plus a margin — past that the JWT fails
        /// its own expiry check and the entry is redundant.
        /// </summary>
        private void Revoke(string jti)
        {
            int minutes = _jwt.AccessTokenMinutes > 0 ? _jwt.AccessTokenMinutes : 15;
            _cache.Set(RevokedKey(jti), true, TimeSpan.FromMinutes(minutes + 5));
        }

        private static string RevokedKey(string jti) => $"session:revoked:{jti}";
    }
}
