using System;
using System.Collections.Generic;

namespace SIDH_Api.Entities;

public partial class Refreshtoken
{
    public int RefreshTokenId { get; set; }

    public int UserId { get; set; }

    /// <summary>The JTI of the access token issued alongside this refresh token.</summary>
    public string? TokenId { get; set; }

    public string? RefreshToken { get; set; }

    public bool? IsActive { get; set; }

    public DateTime? ExpiresAt { get; set; }

    public DateTime? CreatedAt { get; set; }

    /// <summary>
    /// When an authenticated request last used this session. Drives the server-side
    /// idle timeout: a session untouched for longer than Jwt:IdleTimeoutMinutes is
    /// refused even while its JWT is still within its own lifetime.
    /// </summary>
    public DateTime? LastActivityAt { get; set; }

    /// <summary>
    /// Why the session ended: Logout, Refreshed, Superseded or IdleTimeout. Audit
    /// context only — access is decided on <see cref="IsActive"/>.
    /// </summary>
    public string? RevokedReason { get; set; }

    public virtual User User { get; set; } = null!;
}
