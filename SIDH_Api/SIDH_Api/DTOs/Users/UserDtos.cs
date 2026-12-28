using System.ComponentModel.DataAnnotations;

namespace SIDH_Api.DTOs.Users
{
    /// <summary>One staff account on the Users page.</summary>
    public class UserListItem
    {
        public int UserId { get; set; }

        public string UserName { get; set; } = string.Empty;

        public string? FullName { get; set; }

        public string? Email { get; set; }

        /// <summary>The role held; several (accounts made by hand) are joined with a comma, and none is empty.</summary>
        public string Role { get; set; } = string.Empty;

        /// <summary>Active, Invited (no password chosen yet) or Deactivated.</summary>
        public string Status { get; set; } = string.Empty;

        public bool TwoStepOn { get; set; }

        public bool IsSelf { get; set; }

        /// <summary>Whether the signed-in user may change this account.</summary>
        public bool CanManage { get; set; }
    }

    public class UserListResponse
    {
        public IReadOnlyList<UserListItem> Users { get; set; } = Array.Empty<UserListItem>();

        /// <summary>The roles the signed-in user may give.</summary>
        public IReadOnlyList<UserRoleOption> Roles { get; set; } = Array.Empty<UserRoleOption>();
    }

    public class UserRoleOption
    {
        public string Name { get; set; } = string.Empty;

        public string Description { get; set; } = string.Empty;
    }

    public class CreateUserRequest : UpdateUserRequest
    {
        [Required(ErrorMessage = "Enter a username.")]
        [RegularExpression("^[A-Za-z0-9][A-Za-z0-9._-]{2,49}$",
            ErrorMessage = "Username must be 3 to 50 letters, numbers, dots, dashes or underscores, with no spaces.")]
        public string UserName { get; set; } = null!;
    }

    public class UpdateUserRequest
    {
        [Required(ErrorMessage = "Enter a name.")]
        [StringLength(100, MinimumLength = 2, ErrorMessage = "Name must be 2 to 100 characters.")]
        public string FullName { get; set; } = null!;

        [Required(ErrorMessage = "Enter an email address.")]
        [EmailAddress(ErrorMessage = "Enter a valid email address.")]
        [StringLength(200, ErrorMessage = "Email address is too long.")]
        public string Email { get; set; } = null!;

        [Required(ErrorMessage = "Choose a role.")]
        [StringLength(100)]
        public string Role { get; set; } = null!;
    }
}
