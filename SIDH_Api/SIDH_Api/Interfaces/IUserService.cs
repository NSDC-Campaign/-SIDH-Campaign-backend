using SIDH_Api.DTOs;
using SIDH_Api.DTOs.Users;

namespace SIDH_Api.Interfaces
{
    /// <summary>
    /// Staff accounts: who can sign in, and with which role. Accounts are deactivated, never deleted, so the audit
    /// trail keeps pointing at a person. Nobody ever sees or sets another user's password.
    /// </summary>
    public interface IUserService
    {
        Task<ServiceResult<UserListResponse>> ListAsync(int actorId, CancellationToken cancellationToken = default);

        /// <summary>Creates the account and e-mails a link with which its owner chooses a password.</summary>
        Task<ServiceResult<string>> CreateAsync(CreateUserRequest request, int actorId, CancellationToken cancellationToken = default);

        Task<ServiceResult<string>> UpdateAsync(int userId, UpdateUserRequest request, int actorId, CancellationToken cancellationToken = default);

        /// <summary>Sends a fresh link to a user who has not chosen a password yet; the earlier link stops working.</summary>
        Task<ServiceResult<string>> ResendInviteAsync(int userId, int actorId, CancellationToken cancellationToken = default);

        /// <summary>Turns an account on or off. Turning it off ends its sessions at once.</summary>
        Task<ServiceResult<string>> SetActiveAsync(int userId, bool active, int actorId, CancellationToken cancellationToken = default);
    }
}
