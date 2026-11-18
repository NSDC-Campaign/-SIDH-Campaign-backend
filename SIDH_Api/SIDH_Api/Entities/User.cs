using System;
using System.Collections.Generic;

namespace SIDH_Api.Entities;

public partial class User
{
    public int UserId { get; set; }

    public string UserName { get; set; } = null!;

    public string PasswordHash { get; set; } = null!;

    public string? FullName { get; set; }

    public string? Email { get; set; }

    public bool IsActive { get; set; }

    public DateTime CreatedDate { get; set; }

    /// <summary>
    /// True once the user has confirmed an authenticator-app enrolment. Sign-in then
    /// requires a one-time code after the password.
    /// </summary>
    public bool MfaEnabled { get; set; }

    /// <summary>
    /// The TOTP secret, encrypted (see MfaSecretProtector); never stored in clear.
    /// While <see cref="MfaEnabled"/> is false this is a pending secret for an
    /// enrolment that has been started but not yet confirmed.
    /// </summary>
    public string? MfaSecret { get; set; }

    /// <summary>JSON array of SHA-256 hashes of the unused single-use recovery codes.</summary>
    public string? MfaRecoveryCodes { get; set; }

    /// <summary>
    /// The last accepted 30-second time step. A code whose step is not newer than
    /// this is refused, so a captured code cannot be replayed.
    /// </summary>
    public long? MfaLastStep { get; set; }

    public DateTime? MfaEnrolledAt { get; set; }

    public virtual ICollection<Campaign> Campaigns { get; set; } = new List<Campaign>();

    public virtual ICollection<Role> Roles { get; set; } = new List<Role>();
}
