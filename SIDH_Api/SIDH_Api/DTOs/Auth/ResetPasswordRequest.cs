using System.ComponentModel.DataAnnotations;

namespace SIDH_Api.DTOs.Auth
{
    public class ResetPasswordRequest
    {
        [Required]
        [StringLength(200, MinimumLength = 1)]
        public string Token { get; set; } = null!;

        [Required]
        [StringLength(128, MinimumLength = 8, ErrorMessage = "New password must be between 8 and 128 characters.")]
        [StrongPassword]
        public string NewPassword { get; set; } = null!;

        [Required]
        [Compare(nameof(NewPassword), ErrorMessage = "Passwords do not match.")]
        public string ConfirmPassword { get; set; } = null!;
    }
}
