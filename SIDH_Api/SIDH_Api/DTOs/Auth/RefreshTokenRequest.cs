using System.ComponentModel.DataAnnotations;

namespace SIDH_Api.DTOs.Auth
{
    public class RefreshTokenRequest
    {
        // 64 random bytes, Base64 — 88 characters. Anything materially longer is
        // not a token this application issued.
        [Required]
        [StringLength(200, MinimumLength = 1)]
        public string RefreshToken { get; set; } = null!;
    }
}
