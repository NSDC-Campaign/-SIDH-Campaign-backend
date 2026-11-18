using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using NSubstitute;
using SIDH_Api.Entities;
using SIDH_Api.Helpers;
using SIDH_Api.Services;
using Xunit;

namespace SIDH_Api.Tests
{
    public class TotpTests
    {
        // RFC 6238, Appendix B, SHA-1: secret is the ASCII string "12345678901234567890".
        private static readonly byte[] RfcSecret = Encoding.ASCII.GetBytes("12345678901234567890");

        [Theory]
        [InlineData(59L, "94287082")]
        [InlineData(1111111109L, "07081804")]
        [InlineData(1111111111L, "14050471")]
        [InlineData(1234567890L, "89005924")]
        [InlineData(2000000000L, "69279037")]
        [InlineData(20000000000L, "65353130")]
        public void Matches_the_published_rfc_6238_test_vectors(long unixSeconds, string expectedEightDigits)
        {
            long step = unixSeconds / 30;

            Assert.Equal(expectedEightDigits, Totp.Compute(RfcSecret, step, 8));
            // The six-digit code an authenticator shows is the last six of the same value.
            Assert.Equal(expectedEightDigits[2..], Totp.Compute(RfcSecret, step));
        }

        [Fact]
        public void Accepts_the_current_code_and_one_step_either_side_but_not_further()
        {
            var now = DateTimeOffset.FromUnixTimeSeconds(1234567890);
            long step = Totp.StepFor(now);

            Assert.True(Totp.Verify(RfcSecret, Totp.Compute(RfcSecret, step), now, -1, out long matched));
            Assert.Equal(step, matched);
            Assert.True(Totp.Verify(RfcSecret, Totp.Compute(RfcSecret, step - 1), now, -1, out _));
            Assert.True(Totp.Verify(RfcSecret, Totp.Compute(RfcSecret, step + 1), now, -1, out _));
            Assert.False(Totp.Verify(RfcSecret, Totp.Compute(RfcSecret, step - 2), now, -1, out _));
            Assert.False(Totp.Verify(RfcSecret, Totp.Compute(RfcSecret, step + 2), now, -1, out _));
        }

        [Fact]
        public void A_code_cannot_be_used_twice_or_after_a_newer_one()
        {
            var now = DateTimeOffset.FromUnixTimeSeconds(1234567890);
            long step = Totp.StepFor(now);
            string code = Totp.Compute(RfcSecret, step);

            Assert.True(Totp.Verify(RfcSecret, code, now, -1, out long accepted));
            Assert.False(Totp.Verify(RfcSecret, code, now, accepted, out _), "same code again is a replay");
            Assert.False(Totp.Verify(RfcSecret, Totp.Compute(RfcSecret, step - 1), now, accepted, out _), "an older step is refused");
        }

        [Theory]
        [InlineData("")]
        [InlineData("12345")]
        [InlineData("1234567")]
        [InlineData("abcdef")]
        [InlineData("12 34 5x")]
        public void Malformed_codes_are_refused(string code)
        {
            Assert.False(Totp.Verify(RfcSecret, code, DateTimeOffset.UtcNow, -1, out _));
        }

        [Fact]
        public void Spaces_and_dashes_typed_into_a_code_are_ignored()
        {
            var now = DateTimeOffset.FromUnixTimeSeconds(1234567890);
            string code = Totp.Compute(RfcSecret, Totp.StepFor(now));

            Assert.True(Totp.Verify(RfcSecret, code[..3] + " " + code[3..], now, -1, out _));
            Assert.True(Totp.Verify(RfcSecret, code[..3] + "-" + code[3..], now, -1, out _));
        }

        [Fact]
        public void The_secret_survives_the_base32_form_an_authenticator_app_is_given()
        {
            byte[] secret = Totp.GenerateSecret();
            string base32 = Totp.ToBase32(secret);

            Assert.Equal(Totp.SecretBytes, secret.Length);
            Assert.Matches("^[A-Z2-7]+$", base32);
            Assert.True(Totp.TryFromBase32(base32.ToLowerInvariant(), out byte[] back));
            Assert.Equal(secret, back);
        }
    }

    public class RecoveryCodeTests
    {
        [Fact]
        public void Codes_are_distinct_formatted_and_stored_only_as_hashes()
        {
            (IReadOnlyList<string> codes, string stored) = RecoveryCodes.Generate(10);

            Assert.Equal(10, codes.Count);
            Assert.Equal(10, codes.Distinct().Count());
            Assert.All(codes, c => Assert.Matches("^[A-Z2-7]{4}-[A-Z2-7]{4}-[A-Z2-7]{4}-[A-Z2-7]{4}$", c));
            Assert.All(codes, c => Assert.DoesNotContain(c.Replace("-", ""), stored));
            Assert.Equal(10, RecoveryCodes.Count(stored));
        }

        [Fact]
        public void A_code_works_once_then_is_gone()
        {
            (IReadOnlyList<string> codes, string stored) = RecoveryCodes.Generate(3);

            Assert.True(RecoveryCodes.TryConsume(stored, codes[1], out string after, out int remaining));
            Assert.Equal(2, remaining);
            Assert.False(RecoveryCodes.TryConsume(after, codes[1], out _, out _), "second use must fail");
            Assert.True(RecoveryCodes.TryConsume(after, codes[0], out _, out _), "the others still work");
        }

        [Fact]
        public void Case_dashes_and_spaces_do_not_matter_but_wrong_codes_fail()
        {
            (IReadOnlyList<string> codes, string stored) = RecoveryCodes.Generate(2);
            string sloppy = codes[0].ToLowerInvariant().Replace("-", " ");

            Assert.True(RecoveryCodes.TryConsume(stored, sloppy, out _, out _));
            Assert.False(RecoveryCodes.TryConsume(stored, "AAAA-AAAA-AAAA-AAAA", out _, out _));
            Assert.False(RecoveryCodes.TryConsume(stored, "123456", out _, out _));
            Assert.False(RecoveryCodes.TryConsume(null, codes[0], out _, out _));
        }

        [Fact]
        public void Shape_check_separates_recovery_codes_from_authenticator_codes()
        {
            Assert.True(RecoveryCodes.LooksLikeRecoveryCode("ABCD-EFGH-2345-6723"));
            Assert.False(RecoveryCodes.LooksLikeRecoveryCode("123456"));
            Assert.False(RecoveryCodes.LooksLikeRecoveryCode(null));
        }
    }

    public class MfaSecretProtectorTests
    {
        private static MfaSecretProtector Create(string? key, string environment = "Production", string jwtKey = "unit-test-signing-key-0123456789abcdef")
        {
            IHostEnvironment env = Substitute.For<IHostEnvironment>();
            env.EnvironmentName.Returns(environment);
            return new MfaSecretProtector(
                Options.Create(new MfaSettings { EncryptionKey = key }),
                Options.Create(new JwtSettings { Key = jwtKey }),
                env);
        }

        private static string NewKey() => Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));

        [Fact]
        public void A_secret_round_trips_and_is_not_stored_in_the_clear()
        {
            MfaSecretProtector protector = Create(NewKey());
            byte[] secret = Totp.GenerateSecret();

            string stored = protector.Protect(secret);

            Assert.StartsWith("v1.", stored);
            Assert.DoesNotContain(Totp.ToBase32(secret), stored);
            Assert.True(protector.TryUnprotect(stored, out byte[] back));
            Assert.Equal(secret, back);
        }

        [Fact]
        public void The_same_secret_encrypts_differently_each_time()
        {
            MfaSecretProtector protector = Create(NewKey());
            byte[] secret = Totp.GenerateSecret();

            Assert.NotEqual(protector.Protect(secret), protector.Protect(secret));
        }

        [Fact]
        public void A_tampered_value_or_a_different_key_is_refused()
        {
            string key = NewKey();
            MfaSecretProtector protector = Create(key);
            string stored = protector.Protect(Totp.GenerateSecret());

            char flipped = stored[^3] == 'A' ? 'B' : 'A';
            string tampered = stored[..^3] + flipped + stored[^2..];

            Assert.False(protector.TryUnprotect(tampered, out _));
            Assert.False(Create(NewKey()).TryUnprotect(stored, out _));
            Assert.False(protector.TryUnprotect("not-a-protected-value", out _));
        }

        [Fact]
        public void Without_a_key_outside_development_nothing_can_be_protected_but_the_app_still_starts()
        {
            MfaSecretProtector protector = Create(null); // constructing must not throw

            Assert.Throws<InvalidOperationException>(() => protector.Protect(Totp.GenerateSecret()));
            Assert.False(protector.TryUnprotect("v1.AAAA", out _));
        }

        [Fact]
        public void Development_without_a_key_derives_one_so_a_fresh_clone_works()
        {
            MfaSecretProtector protector = Create(null, "Development");
            byte[] secret = Totp.GenerateSecret();

            Assert.True(protector.TryUnprotect(protector.Protect(secret), out byte[] back));
            Assert.Equal(secret, back);
        }

        [Fact]
        public void A_key_of_the_wrong_length_is_rejected_at_start()
        {
            Assert.Throws<InvalidOperationException>(() => Create(Convert.ToBase64String(new byte[16])));
        }
    }

    public class MfaChallengeTokenTests
    {
        private static readonly JwtSettings Jwt = new()
        {
            Key = "unit-test-signing-key-0123456789abcdef",
            Issuer = "SIDH_Api",
            Audience = "SIDH_Client",
        };

        private static MfaChallengeTokens Create() => new(Jwt, new MfaSettings { ChallengeMinutes = 5 });

        [Fact]
        public void A_token_round_trips_for_the_purpose_it_was_issued_for()
        {
            string token = Create().Create(42, MfaPurposes.Login);

            Assert.True(Create().TryRead(token, MfaPurposes.Login, out int userId));
            Assert.Equal(42, userId);
        }

        [Fact]
        public void A_token_for_one_purpose_is_refused_for_the_other()
        {
            MfaChallengeTokens tokens = Create();

            Assert.False(tokens.TryRead(tokens.Create(42, MfaPurposes.Login), MfaPurposes.Setup, out _));
            Assert.False(tokens.TryRead(tokens.Create(42, MfaPurposes.Setup), MfaPurposes.Login, out _));
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("not.a.jwt")]
        public void Garbage_is_refused(string? token)
        {
            Assert.False(Create().TryRead(token, MfaPurposes.Login, out _));
        }

        [Fact]
        public void A_token_signed_with_another_key_is_refused()
        {
            var other = new MfaChallengeTokens(new JwtSettings { Key = "a-completely-different-signing-key-9876543210", Issuer = "SIDH_Api" }, new MfaSettings());

            Assert.False(Create().TryRead(other.Create(42, MfaPurposes.Login), MfaPurposes.Login, out _));
        }

        [Fact]
        public void A_tampered_token_is_refused()
        {
            string token = Create().Create(42, MfaPurposes.Login);
            string tampered = token[..^4] + (token[^4] == 'A' ? 'B' : 'A') + token[^3..];

            Assert.False(Create().TryRead(tampered, MfaPurposes.Login, out _));
        }

        [Fact]
        public void An_ordinary_access_token_cannot_be_used_as_a_challenge_token()
        {
            // Signed with the application key and the application audience, exactly as a session token is.
            var accessToken = new JwtSecurityTokenHandler().WriteToken(new JwtSecurityToken(
                issuer: Jwt.Issuer,
                audience: Jwt.Audience,
                claims: new[] { new Claim(JwtRegisteredClaimNames.Sub, "42"), new Claim("purpose", MfaPurposes.Login) },
                expires: DateTime.UtcNow.AddMinutes(5),
                signingCredentials: new SigningCredentials(
                    new SymmetricSecurityKey(Encoding.UTF8.GetBytes(Jwt.Key)), SecurityAlgorithms.HmacSha256)));

            Assert.False(Create().TryRead(accessToken, MfaPurposes.Login, out _));
        }

        [Fact]
        public void A_challenge_token_is_not_accepted_by_the_api_s_bearer_validation()
        {
            string challenge = Create().Create(42, MfaPurposes.Login);

            // The parameters the API validates session tokens with (Program.cs): application audience + key.
            var apiParameters = new TokenValidationParameters
            {
                ValidateIssuer = true,
                ValidIssuer = Jwt.Issuer,
                ValidateAudience = true,
                ValidAudience = Jwt.Audience,
                ValidateIssuerSigningKey = true,
                IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(Jwt.Key)),
                ValidateLifetime = true,
            };

            Assert.ThrowsAny<SecurityTokenException>(
                () => new JwtSecurityTokenHandler().ValidateToken(challenge, apiParameters, out _));
        }
    }

    public class MfaRoleRuleTests
    {
        private static MfaService Create(bool enforce, params string[] requiredRoles) =>
            new(new SidhContext(),
                Substitute.For<IMfaSecretProtector>(),
                Options.Create(new MfaSettings { Enforce = enforce, RequiredRoles = requiredRoles }),
                Options.Create(new JwtSettings { Key = "unit-test-signing-key-0123456789abcdef", Issuer = "SIDH_Api" }),
                NullLogger<MfaService>.Instance);

        private static User UserWithRoles(params string[] roles) =>
            new() { UserName = "someone", Roles = roles.Select(r => new Role { RoleName = r }).ToList() };

        [Fact]
        public void When_enforcement_is_off_no_role_is_required_to_use_it()
        {
            Assert.False(Create(false, "Super Admin", "Admin").IsRequiredFor(UserWithRoles("Super Admin")));
        }

        [Fact]
        public void When_enforcement_is_on_only_the_listed_roles_are_required_case_insensitively()
        {
            MfaService service = Create(true, "Super Admin", "Admin");

            Assert.True(service.IsRequiredFor(UserWithRoles("Super Admin")));
            Assert.True(service.IsRequiredFor(UserWithRoles("agent", "admin")));
            Assert.False(service.IsRequiredFor(UserWithRoles("Agent")));
            Assert.False(service.IsRequiredFor(UserWithRoles()));
        }
    }
}
