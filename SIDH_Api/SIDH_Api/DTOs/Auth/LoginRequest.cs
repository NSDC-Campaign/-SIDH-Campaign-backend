using System.ComponentModel.DataAnnotations;

namespace SIDH_Api.DTOs.Auth
{
    public class LoginRequest
    {
        [Required]
        [StringLength(100, MinimumLength = 1)]
        public string UserName { get; set; } = null!;

        // Bounded because verification is deliberately expensive: PasswordHasher
        // runs 100,000 PBKDF2 iterations over whatever arrives here, so an
        // unbounded field lets an anonymous caller buy a lot of CPU with one
        // request. 128 is far above any real password.
        [Required]
        [StringLength(128, MinimumLength = 1)]
        public string Password { get; set; } = null!;
    }
}
