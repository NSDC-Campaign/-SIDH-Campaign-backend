using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Microsoft.IdentityModel.Tokens;

namespace SIDH_Api.Helpers
{
    /// <summary>What a challenge token may be used for.</summary>
    public static class MfaPurposes
    {
        /// <summary>Password accepted; the next step is entering a code.</summary>
        public const string Login = "mfa-login";

        /// <summary>Password accepted; the user must enrol before getting a session.</summary>
        public const string Setup = "mfa-setup";
    }

    /// <summary>
    /// The short-lived token that carries a sign-in from the password step to the code
    /// step. It proves only that the password was correct a moment ago; it grants no
    /// access to anything else.
    ///
    /// Three things keep it from ever being mistaken for a session token:
    ///  - its audience is different, and the API's bearer validation only accepts the
    ///    application audience;
    ///  - it is signed with a key DERIVED from the signing key for this one purpose, so
    ///    even a validator that forgot to check the audience would reject the signature;
    ///  - it carries a purpose claim, so a token issued for "set up two-step
    ///    verification" cannot be presented as "I have entered my code", or the reverse.
    /// </summary>
    public sealed class MfaChallengeTokens
    {
        private const string Audience = "sidh-mfa";
        private const string PurposeClaim = "purpose";

        private readonly JwtSettings _jwt;
        private readonly MfaSettings _mfa;
        private readonly SymmetricSecurityKey _key;

        public MfaChallengeTokens(JwtSettings jwt, MfaSettings mfa)
        {
            _jwt = jwt;
            _mfa = mfa;
            _key = new SymmetricSecurityKey(HMACSHA256.HashData(
                Encoding.UTF8.GetBytes(jwt.Key), Encoding.UTF8.GetBytes("sidh-mfa-challenge-signing-v1")));
        }

        public string Create(int userId, string purpose)
        {
            DateTime now = DateTime.UtcNow;
            var token = new JwtSecurityToken(
                issuer: _jwt.Issuer,
                audience: Audience,
                claims: new[]
                {
                    new Claim(JwtRegisteredClaimNames.Sub, userId.ToString()),
                    new Claim(PurposeClaim, purpose),
                    new Claim(JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString("N")),
                },
                notBefore: now,
                expires: now.AddMinutes(Math.Max(1, _mfa.ChallengeMinutes)),
                signingCredentials: new SigningCredentials(_key, SecurityAlgorithms.HmacSha256));

            return new JwtSecurityTokenHandler().WriteToken(token);
        }

        /// <summary>Validates signature, issuer, audience, lifetime and purpose.</summary>
        public bool TryRead(string? token, string expectedPurpose, out int userId)
        {
            userId = 0;
            if (string.IsNullOrWhiteSpace(token))
            {
                return false;
            }

            try
            {
                var handler = new JwtSecurityTokenHandler { MapInboundClaims = false };
                ClaimsPrincipal principal = handler.ValidateToken(token, new TokenValidationParameters
                {
                    ValidateIssuer = true,
                    ValidIssuer = _jwt.Issuer,
                    ValidateAudience = true,
                    ValidAudience = Audience,
                    ValidateIssuerSigningKey = true,
                    IssuerSigningKey = _key,
                    ValidateLifetime = true,
                    ClockSkew = TimeSpan.FromSeconds(15),
                    ValidAlgorithms = new[] { SecurityAlgorithms.HmacSha256 },
                }, out _);

                string? purpose = principal.FindFirst(PurposeClaim)?.Value;
                string? subject = principal.FindFirst(JwtRegisteredClaimNames.Sub)?.Value;
                return string.Equals(purpose, expectedPurpose, StringComparison.Ordinal)
                       && int.TryParse(subject, out userId)
                       && userId > 0;
            }
            catch (Exception ex) when (ex is SecurityTokenException or ArgumentException)
            {
                return false;
            }
        }
    }
}
