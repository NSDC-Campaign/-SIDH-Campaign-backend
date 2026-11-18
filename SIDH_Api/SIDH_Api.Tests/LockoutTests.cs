using System.Reflection;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;
using SIDH_Api.Entities;
using SIDH_Api.Helpers;
using SIDH_Api.Integrations.Email;
using SIDH_Api.Interfaces;
using SIDH_Api.Services;
using Xunit;

namespace SIDH_Api.Tests
{
    /// <summary>
    /// Account lockout. The members are private (they are implementation of the
    /// login flow, not an API), so they are exercised through reflection on a real
    /// AuthService; the database is never touched because only the in-memory
    /// counters are used.
    /// </summary>
    public class LockoutTests
    {
        private static AuthService Create(IMemoryCache cache) =>
            new(new SidhContext(),
                Options.Create(new JwtSettings()),
                cache,
                Substitute.For<ISessionValidator>(),
                Substitute.For<IAuditService>(),
                Substitute.For<IEmailSender>(),
                Options.Create(new AppSettings()),
                Substitute.For<IMfaService>(),
                NullLogger<AuthService>.Instance);

        private static T Call<T>(AuthService service, string method, params object[] args) =>
            (T)typeof(AuthService)
                .GetMethod(method, BindingFlags.NonPublic | BindingFlags.Instance)!
                .Invoke(service, args)!;

        private static bool IsLocked(AuthService service, string userName, out TimeSpan remaining)
        {
            object?[] args = { userName, null };
            MethodInfo m = typeof(AuthService).GetMethod("TryGetLockRemaining", BindingFlags.NonPublic | BindingFlags.Instance)!;
            bool locked = (bool)m.Invoke(service, args)!;
            remaining = (TimeSpan)args[1]!;
            return locked;
        }

        [Fact]
        public void The_tenth_failure_locks_the_account_and_earlier_ones_do_not()
        {
            AuthService service = Create(new MemoryCache(new MemoryCacheOptions()));

            for (int i = 1; i <= 9; i++)
            {
                Assert.False(Call<bool>(service, "RegisterLoginFailure", "admin"), $"attempt {i} must not lock");
                Assert.False(IsLocked(service, "admin", out _));
            }

            Assert.True(Call<bool>(service, "RegisterLoginFailure", "admin"), "attempt 10 triggers the lock");
            Assert.True(IsLocked(service, "admin", out TimeSpan remaining));
            Assert.InRange(remaining.TotalMinutes, 14, 15.01);
        }

        [Fact]
        public void The_lock_is_per_username_and_ignores_case_and_spaces()
        {
            AuthService service = Create(new MemoryCache(new MemoryCacheOptions()));

            for (int i = 0; i < 10; i++)
            {
                Call<bool>(service, "RegisterLoginFailure", " Admin ");
            }

            Assert.True(IsLocked(service, "admin", out _));
            Assert.False(IsLocked(service, "someone.else", out _));
        }

        [Fact]
        public void Clearing_lifts_the_lock_which_is_what_a_successful_login_or_reset_does()
        {
            AuthService service = Create(new MemoryCache(new MemoryCacheOptions()));

            for (int i = 0; i < 10; i++)
            {
                Call<bool>(service, "RegisterLoginFailure", "admin");
            }
            Assert.True(IsLocked(service, "admin", out _));

            typeof(AuthService).GetMethod("ClearLoginFailures", BindingFlags.NonPublic | BindingFlags.Instance)!
                .Invoke(service, new object[] { "admin" });

            Assert.False(IsLocked(service, "admin", out _));
            Assert.False(Call<bool>(service, "RegisterLoginFailure", "admin"), "the count starts again from one");
        }
    }
}
