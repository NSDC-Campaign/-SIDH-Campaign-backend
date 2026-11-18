using System.ComponentModel.DataAnnotations;

namespace SIDH_Api.DTOs.Auth
{
    public class ForgotPasswordRequest
    {
        [Required]
        [EmailAddress]
        [StringLength(254, MinimumLength = 3)]
        public string Email { get; set; } = null!;
    }
}
