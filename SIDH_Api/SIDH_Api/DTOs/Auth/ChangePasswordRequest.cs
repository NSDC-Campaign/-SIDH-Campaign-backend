using System.ComponentModel.DataAnnotations;

namespace SIDH_Api.DTOs.Auth
{
    public class ChangePasswordRequest
    {
        [Required]
        [StringLength(128, MinimumLength = 1)]
        public string CurrentPassword { get; set; } = null!;

        // Upper bound as well as lower: the hash cost scales with what is sent.
        [Required]
        [StringLength(128, MinimumLength = 8, ErrorMessage = "New password must be between 8 and 128 characters.")]
        [StrongPassword]
        public string NewPassword { get; set; } = null!;

        [Required]
        [Compare(nameof(NewPassword), ErrorMessage = "Passwords do not match.")]
        public string ConfirmPassword { get; set; } = null!;
    }
}
