using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using SIDH_Api.Controllers;
using SIDH_Api.Integrations.Sidh;
using SIDH_Api.Interfaces;
using Xunit;

namespace SIDH_Api.Tests
{
    public class CandidateDirectoryTests
    {
        private static SidhController Create(ISidhCandidateService sidh, IAuditService audit, string? userId)
        {
            var identity = userId is null
                ? new ClaimsIdentity()
                : new ClaimsIdentity(new[] { new Claim(ClaimTypes.NameIdentifier, userId) }, "test");

            return new SidhController(sidh, audit, NullLogger<SidhController>.Instance)
            {
                ControllerContext = new ControllerContext
                {
                    HttpContext = new DefaultHttpContext { User = new ClaimsPrincipal(identity) },
                },
            };
        }

        private static ISidhCandidateService TwoCandidates()
        {
            var sidh = Substitute.For<ISidhCandidateService>();
            sidh.GetCandidatesAsync(Arg.Any<CancellationToken>()).Returns(new List<SidhCandidate>
            {
                new() { ReferenceId = "R1", FullName = "Asha Verma", MobileNumber = "919818818891" },
                new() { ReferenceId = "R2", FullName = "Ravi Kumar", MobileNumber = "919995551170" },
            });
            return sidh;
        }

        [Fact]
        public async Task Reading_the_candidate_directory_is_audited_with_who_and_how_many_but_no_content()
        {
            var audit = Substitute.For<IAuditService>();
            var controller = Create(TwoCandidates(), audit, "5");

            IActionResult result = await controller.GetCandidates(CancellationToken.None);

            Assert.IsType<OkObjectResult>(result);
            await audit.Received(1).LogAsync(
                5, "ViewCandidateDirectory", "SidhCandidate", "2 records", Arg.Any<CancellationToken>());

            // Nothing about the candidates themselves may reach the audit trail.
            await audit.DidNotReceive().LogAsync(
                Arg.Any<int?>(), Arg.Any<string>(), Arg.Any<string>(),
                Arg.Is<string?>(s => s != null && (s.Contains("Asha") || s.Contains("9198"))),
                Arg.Any<CancellationToken>());
        }

        [Fact]
        public async Task The_response_never_carries_a_full_mobile_number()
        {
            var controller = Create(TwoCandidates(), Substitute.For<IAuditService>(), "5");

            var ok = Assert.IsType<OkObjectResult>(await controller.GetCandidates(CancellationToken.None));
            string json = System.Text.Json.JsonSerializer.Serialize(ok.Value);

            Assert.DoesNotContain("919818818891", json);
            Assert.DoesNotContain("919995551170", json);
            Assert.Contains("8891", json);
        }
    }
}
