using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using SIDH_Api.DTOs;
using SIDH_Api.DTOs.Users;
using SIDH_Api.Entities;
using SIDH_Api.Helpers;
using SIDH_Api.Integrations.Email;
using SIDH_Api.Interfaces;

namespace SIDH_Api.Services
{
    /// <inheritdoc cref="IUserService"/>
    public class UserService : IUserService
    {
        private readonly SidhContext _db;
        private readonly ISessionValidator _sessions;
        private readonly IAuditService _audit;
        private readonly IEmailSender _email;
        private readonly AppSettings _app;
        private readonly JwtSettings _jwt;
        private readonly string _superRole;
        private readonly ILogger<UserService> _logger;

        public UserService(
            SidhContext db,
            ISessionValidator sessions,
            IAuditService audit,
            IEmailSender email,
            IOptions<AppSettings> app,
            IOptions<JwtSettings> jwt,
            IConfiguration configuration,
            ILogger<UserService> logger)
        {
            _db = db;
            _sessions = sessions;
            _audit = audit;
            _email = email;
            _app = app.Value;
            _jwt = jwt.Value;
            _superRole = ConfiguredRolesHandler.SuperRole(configuration);
            _logger = logger;
        }

        public async Task<ServiceResult<UserListResponse>> ListAsync(int actorId, CancellationToken cancellationToken = default)
        {
            var rows = await _db.Users.AsNoTracking()
                .OrderBy(u => u.FullName ?? u.UserName)
                .Select(u => new
                {
                    u.UserId, u.UserName, u.FullName, u.Email, u.IsActive, u.PasswordHash, u.MfaEnabled,
                    Roles = u.Roles.Select(r => r.RoleName).ToList(),
                })
                .ToListAsync(cancellationToken);

            List<string> actorRoles = rows.FirstOrDefault(r => r.UserId == actorId)?.Roles ?? new List<string>();

            return ServiceResult<UserListResponse>.Ok(new UserListResponse
            {
                Users = rows.Select(r => new UserListItem
                {
                    UserId = r.UserId,
                    UserName = r.UserName,
                    FullName = r.FullName,
                    Email = r.Email,
                    Role = string.Join(", ", r.Roles),
                    Status = !r.IsActive ? "Deactivated" : UserInvites.IsPending(r.PasswordHash) ? "Invited" : "Active",
                    TwoStepOn = r.MfaEnabled,
                    IsSelf = r.UserId == actorId,
                    CanManage = r.UserId == actorId || StaffRoles.CanManage(actorRoles, r.Roles, _superRole),
                }).ToList(),
                Roles = StaffRoles.AssignableBy(actorRoles, _superRole)
                    .Select(o => new UserRoleOption { Name = o.Name, Description = o.Description }).ToList(),
            });
        }

        public async Task<ServiceResult<string>> CreateAsync(CreateUserRequest request, int actorId, CancellationToken cancellationToken = default)
        {
            List<string> actorRoles = await RolesOfAsync(actorId, cancellationToken);
            (Role? role, ServiceResult<string>? refusal) = await FindAssignableRoleAsync(request.Role, actorRoles, cancellationToken);
            if (role is null)
            {
                return refusal!;
            }

            string userName = request.UserName.Trim();
            string email = request.Email.Trim();
            if (await _db.Users.AnyAsync(u => u.UserName == userName, cancellationToken))
            {
                return Conflict("This username is already used. Choose another one.");
            }

            if (await _db.Users.AnyAsync(u => u.Email == email, cancellationToken))
            {
                return Conflict("Another user already has this email address.");
            }

            var user = new User
            {
                UserName = userName,
                FullName = request.FullName.Trim(),
                Email = email,
                IsActive = true,
                CreatedDate = DateTime.UtcNow,
                PasswordHash = UserInvites.NewPlaceholder(),
            };
            user.Roles.Add(role);
            _db.Users.Add(user);

            try
            {
                await _db.SaveChangesAsync(cancellationToken);
            }
            catch (DbUpdateException ex)
            {
                // Two people adding the same username at the same moment: the database's own unique rule decides.
                _logger.LogWarning(ex, "Could not save a new user.");
                return Conflict("The user could not be saved. The username may already be used.");
            }

            await _audit.LogAsync(actorId, "UserCreated", nameof(User), user.UserId.ToString(), detail: $"Role: {role.RoleName}");
            return await SendInviteAsync(user, actorId, "User added.");
        }

        public async Task<ServiceResult<string>> UpdateAsync(
            int userId, UpdateUserRequest request, int actorId, CancellationToken cancellationToken = default)
        {
            (User? user, List<string> actorRoles, ServiceResult<string>? refusal) = await LoadManageableAsync(userId, actorId, cancellationToken);
            if (user is null)
            {
                return refusal!;
            }

            string oldRole = string.Join(", ", user.Roles.Select(r => r.RoleName));
            bool roleChanged = !string.Equals(oldRole, request.Role.Trim(), StringComparison.OrdinalIgnoreCase);
            Role? role = null;
            if (roleChanged)
            {
                if (userId == actorId)
                {
                    return Forbidden("You cannot change your own role. Ask another Super Admin.");
                }

                (role, refusal) = await FindAssignableRoleAsync(request.Role, actorRoles, cancellationToken);
                if (role is null)
                {
                    return refusal!;
                }

                if (!StaffRoles.Holds(new[] { role.RoleName }, _superRole) && await IsLastSuperAdminAsync(user, cancellationToken))
                {
                    return Conflict("This is the only active Super Admin, so the role cannot be changed.");
                }
            }

            string email = request.Email.Trim();
            bool emailChanged = !string.Equals(user.Email, email, StringComparison.OrdinalIgnoreCase);
            if (emailChanged && await _db.Users.AnyAsync(u => u.Email == email && u.UserId != userId, cancellationToken))
            {
                return Conflict("Another user already has this email address.");
            }

            user.FullName = request.FullName.Trim();
            user.Email = email;
            if (role is not null)
            {
                user.Roles.Clear();
                user.Roles.Add(role);

                // The role travels in the sign-in token, so the old one must stop working now, not when it runs out.
                await EndSessionsAsync(userId, "RoleChanged", cancellationToken);
            }

            await _db.SaveChangesAsync(cancellationToken);

            // What changed, never the name or the address itself.
            var changes = new List<string>();
            if (role is not null) changes.Add($"Role: {(oldRole.Length == 0 ? "none" : oldRole)} to {role.RoleName}");
            if (emailChanged) changes.Add("Email changed");
            await _audit.LogAsync(actorId, "UserUpdated", nameof(User), userId.ToString(),
                detail: changes.Count == 0 ? null : string.Join("; ", changes));

            // The first link went to the old address, which may have been a typing mistake: replace it.
            if (emailChanged && user.IsActive && UserInvites.IsPending(user.PasswordHash))
            {
                return await SendInviteAsync(user, actorId, "User saved.");
            }

            return Ok(role is not null && !UserInvites.IsPending(user.PasswordHash)
                ? "User saved. They are signed out and get the new role when they sign in again."
                : "User saved.");
        }

        public async Task<ServiceResult<string>> ResendInviteAsync(int userId, int actorId, CancellationToken cancellationToken = default)
        {
            (User? user, _, ServiceResult<string>? refusal) = await LoadManageableAsync(userId, actorId, cancellationToken);
            if (user is null)
            {
                return refusal!;
            }

            if (!user.IsActive)
            {
                return Conflict("This user is deactivated. Activate them first.");
            }

            if (!UserInvites.IsPending(user.PasswordHash))
            {
                return Conflict("This user has already set a password. They can use \"Forgot password\" on the sign-in page.");
            }

            return await SendInviteAsync(user, actorId, string.Empty);
        }

        public async Task<ServiceResult<string>> SetActiveAsync(int userId, bool active, int actorId, CancellationToken cancellationToken = default)
        {
            if (userId == actorId)
            {
                return Forbidden("You cannot deactivate your own account.");
            }

            (User? user, _, ServiceResult<string>? refusal) = await LoadManageableAsync(userId, actorId, cancellationToken);
            if (user is null)
            {
                return refusal!;
            }

            if (user.IsActive == active)
            {
                return Ok(active ? "User is already active." : "User is already deactivated.");
            }

            if (!active && await IsLastSuperAdminAsync(user, cancellationToken))
            {
                return Conflict("This is the only active Super Admin, so it cannot be deactivated.");
            }

            user.IsActive = active;
            if (!active)
            {
                await EndSessionsAsync(userId, "Deactivated", cancellationToken);
            }

            await _db.SaveChangesAsync(cancellationToken);
            await _audit.LogAsync(actorId, active ? "UserActivated" : "UserDeactivated", nameof(User), userId.ToString());
            return Ok(active ? "User activated." : "User deactivated and signed out.");
        }

        // ------------------------------------------------------------- Helpers
        /// <summary>The roles as they are NOW, not as the token says: a role taken away a moment ago must not still count.</summary>
        private Task<List<string>> RolesOfAsync(int userId, CancellationToken cancellationToken) =>
            _db.Users.AsNoTracking().Where(u => u.UserId == userId && u.IsActive)
                .SelectMany(u => u.Roles.Select(r => r.RoleName)).ToListAsync(cancellationToken);

        private async Task<(User? User, List<string> ActorRoles, ServiceResult<string>? Refusal)> LoadManageableAsync(
            int userId, int actorId, CancellationToken cancellationToken)
        {
            List<string> actorRoles = await RolesOfAsync(actorId, cancellationToken);
            User? user = await _db.Users.Include(u => u.Roles).FirstOrDefaultAsync(u => u.UserId == userId, cancellationToken);
            if (user is null)
            {
                return (null, actorRoles, ServiceResult<string>.Fail("User not found.", StatusCodes.Status404NotFound));
            }

            if (userId != actorId && !StaffRoles.CanManage(actorRoles, user.Roles.Select(r => r.RoleName).ToList(), _superRole))
            {
                await _audit.LogAsync(actorId, "UserChangeRefused", nameof(User), userId.ToString());
                return (null, actorRoles, Forbidden("Only a Super Admin can change this user."));
            }

            return (user, actorRoles, null);
        }

        private async Task<(Role? Role, ServiceResult<string>? Refusal)> FindAssignableRoleAsync(
            string name, List<string> actorRoles, CancellationToken cancellationToken)
        {
            name = name.Trim();
            if (!StaffRoles.Holds(StaffRoles.AssignableBy(actorRoles, _superRole).Select(o => o.Name), name))
            {
                return (null, Forbidden("You cannot give this role."));
            }

            Role? role = await _db.Roles.FirstOrDefaultAsync(r => r.RoleName == name, cancellationToken);
            return role is null
                ? (null, ServiceResult<string>.Fail("This role does not exist in the database.", StatusCodes.Status409Conflict))
                : (role, null);
        }

        private async Task<bool> IsLastSuperAdminAsync(User user, CancellationToken cancellationToken) =>
            user.IsActive
            && StaffRoles.Holds(user.Roles.Select(r => r.RoleName), _superRole)
            && !await _db.Users.AnyAsync(
                u => u.UserId != user.UserId && u.IsActive && u.Roles.Any(r => r.RoleName == _superRole), cancellationToken);

        /// <summary>Marks every open session closed; the caller saves.</summary>
        private async Task EndSessionsAsync(int userId, string reason, CancellationToken cancellationToken)
        {
            List<Refreshtoken> tokens = await _db.Refreshtokens
                .Where(t => t.UserId == userId && t.IsActive == true)
                .ToListAsync(cancellationToken);

            foreach (Refreshtoken token in tokens)
            {
                token.IsActive = false;
                token.RevokedReason = reason;
                _sessions.RevokeToken(token.TokenId);
            }
        }

        /// <summary>
        /// E-mails a new link. The account is kept when the mail fails, and the message says so: the link is never shown
        /// to the administrator, because whoever holds it chooses the password.
        /// </summary>
        private async Task<ServiceResult<string>> SendInviteAsync(User user, int actorId, string done)
        {
            // A new placeholder makes every earlier link useless.
            user.PasswordHash = UserInvites.NewPlaceholder();
            await _db.SaveChangesAsync();

            bool sent = false;
            if (string.IsNullOrWhiteSpace(_app.PublicBaseUrl))
            {
                _logger.LogError("Invitation not sent to user {UserId}: App:PublicBaseUrl is not configured.", user.UserId);
            }
            else
            {
                string token = UserInvites.CreateToken(user.UserId, user.PasswordHash, _jwt.Key, DateTimeOffset.UtcNow);
                string link = $"{_app.PublicBaseUrl.TrimEnd('/')}/set-password?token={Uri.EscapeDataString(token)}";
                sent = await _email.SendAsync(user.Email!, "Set up your SIDH Campaign account", InviteBody(user, link));
            }

            await _audit.LogAsync(actorId, sent ? "UserInviteSent" : "UserInviteFailed", nameof(User), user.UserId.ToString());
            return Ok($"{done} {(sent
                ? "An email with a link to set the password has been sent."
                : "But the email could not be sent. Check the email settings, then press \"Send link again\".")}".Trim(),
                sent ? "sent" : "email-failed");
        }

        private static string InviteBody(User user, string link) =>
            $"<p>Hello {WebUtility.HtmlEncode(user.FullName)},</p>" +
            "<p>An account has been created for you on SIDH Campaign.</p>" +
            $"<p>Your username is <strong>{WebUtility.HtmlEncode(user.UserName)}</strong>.</p>" +
            $"<p><a href=\"{WebUtility.HtmlEncode(link)}\">Set your password</a></p>" +
            $"<p>This link works for {UserInvites.Lifetime.TotalDays:0} days and can be used once. " +
            "If you did not expect this e-mail, you can ignore it.</p>";

        private static ServiceResult<string> Ok(string message, string data = "ok") => ServiceResult<string>.Ok(data, message);

        private static ServiceResult<string> Conflict(string message) => ServiceResult<string>.Fail(message, StatusCodes.Status409Conflict);

        private static ServiceResult<string> Forbidden(string message) => ServiceResult<string>.Fail(message, StatusCodes.Status403Forbidden);
    }
}
