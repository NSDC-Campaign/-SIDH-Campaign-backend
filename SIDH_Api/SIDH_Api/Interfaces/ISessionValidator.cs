using System.Security.Claims;

namespace SIDH_Api.Interfaces
{
    /// <summary>
    /// Confirms that a cryptographically valid JWT still belongs to a live session.
    /// A JWT proves only that this server issued it and that it has not expired —
    /// it cannot know the user has since logged out, been displaced by a newer
    /// login, or gone idle. That state lives in the Refreshtoken row keyed by the
    /// token's JTI, and this is what consults it.
    /// </summary>
    public interface ISessionValidator
    {
        /// <summary>
        /// True when the principal's session is still active and within its idle
        /// window. Also refreshes the session's last-activity stamp, throttled so
        /// it does not become a write on every request.
        /// </summary>
        Task<bool> IsSessionActiveAsync(ClaimsPrincipal principal, CancellationToken cancellationToken = default);

        /// <summary>
        /// Marks an access token's JTI dead in-process, so a replay is rejected
        /// without a database round-trip. Called on logout alongside the persisted
        /// deactivation, which is what makes revocation hold across restarts and
        /// other instances.
        /// </summary>
        void RevokeToken(string? jti);
    }
}
