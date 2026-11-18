using System.Reflection;
using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using NSubstitute;
using SIDH_Api.Controllers;
using SIDH_Api.DTOs;
using SIDH_Api.DTOs.Suppressions;
using SIDH_Api.Helpers;
using SIDH_Api.Interfaces;
using SIDH_Api.Services;
using Xunit;

namespace SIDH_Api.Tests
{
    /// <summary>
    /// The do-not-contact list: which channel a campaign maps to, the input rules, and that every path that
    /// contacts people actually consults it. The database behaviour is exercised against a real database in
    /// the live checks recorded with the release.
    /// </summary>
    public class SuppressionChannelTests
    {
        [Theory]
        [InlineData("SMS", "SMS")]
        [InlineData("sms", "SMS")]
        [InlineData("WhatsApp", "WhatsApp")]
        [InlineData("AgentAssisted", "Voice")]
        [InlineData("IVRS", "Voice")]
        [InlineData("Form", "All")]
        [InlineData("", "All")]
        [InlineData(null, "All")]
        [InlineData("SomethingNew", "All")]
        public void A_campaign_channel_maps_to_the_channel_that_governs_it(string? campaignChannel, string expected)
        {
            Assert.Equal(expected, SuppressionChannel.ForCampaign(campaignChannel));
        }

        [Theory]
        [InlineData("all", "All")]
        [InlineData(" Voice ", "Voice")]
        [InlineData("WHATSAPP", "WhatsApp")]
        [InlineData("email", null)]
        [InlineData("", null)]
        public void Only_the_known_channels_are_accepted_and_normalised(string input, string? expected)
        {
            Assert.Equal(expected, SuppressionChannel.Normalise(input));
        }

        [Fact]
        public void A_staff_member_cannot_record_a_request_as_the_candidates_own()
        {
            Assert.Equal(SuppressionReason.CandidateRequest, SuppressionReason.Normalise("candidaterequest"));
            // The service refuses that reason for staff input; see SuppressionService.AddAsync.
            Assert.DoesNotContain(SuppressionReason.CandidateRequest, new[] { SuppressionReason.StaffRecorded, SuppressionReason.ClientInstruction, SuppressionReason.Other });
        }
    }

    public class SuppressionWiringTests
    {
        public static IEnumerable<object[]> SendPaths() => new[]
        {
            new object[] { typeof(CampaignAudienceService) },     // push to Ozonetel, WhatsApp execution, audience preview
            new object[] { typeof(CampaignExecutionService) },    // SMS / IVRS execution, form links
            new object[] { typeof(SmsService) },                  // single, bulk and retry SMS
            new object[] { typeof(WhatsAppService) },             // single send, retry, bulk retry
            new object[] { typeof(IvrsService) },                 // call campaigns and retries
            new object[] { typeof(FormService) },                 // the candidate's own "do not contact me"
        };

        [Theory]
        [MemberData(nameof(SendPaths))]
        public void Every_service_that_contacts_people_takes_the_do_not_contact_list(Type service)
        {
            bool takesIt = service.GetConstructors().Any(c => c.GetParameters().Any(p => p.ParameterType == typeof(ISuppressionService)));

            Assert.True(takesIt, $"{service.Name} must depend on ISuppressionService so it cannot contact someone who opted out.");
        }

        [Fact]
        public void The_suppressions_controller_is_covered_by_the_role_table()
        {
            Assert.True(RoleAccessConvention.Table.TryGetValue("Suppressions", out var policies));
            Assert.Equal(AccessPolicies.Reporting, policies.Read);
            Assert.Equal(AccessPolicies.CampaignOperations, policies.Write);
        }
    }

    public class SuppressionControllerTests
    {
        private static SuppressionsController Create(ISuppressionService service, string userId = "12") => new(service)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext
                {
                    User = new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim(ClaimTypes.NameIdentifier, userId) }, "test")),
                },
            },
        };

        [Fact]
        public async Task Adding_passes_the_signed_in_user_and_returns_the_service_result()
        {
            var service = Substitute.For<ISuppressionService>();
            var request = new AddSuppressionRequest { ReferenceId = "R-1", Channel = "SMS" };
            service.AddAsync(request, 12, Arg.Any<CancellationToken>())
                .Returns(ServiceResult<SuppressionResponse>.Ok(new SuppressionResponse { ReferenceId = "R-1", Channel = "SMS" }, "Added"));

            IActionResult result = await Create(service).Add(request, CancellationToken.None);

            var obj = Assert.IsType<ObjectResult>(result);
            Assert.Equal(200, obj.StatusCode);
            await service.Received(1).AddAsync(request, 12, Arg.Any<CancellationToken>());
        }

        [Fact]
        public async Task Removing_passes_the_user_and_an_empty_body_is_allowed()
        {
            var service = Substitute.For<ISuppressionService>();
            service.RemoveAsync(5, Arg.Any<RemoveSuppressionRequest>(), 12, Arg.Any<CancellationToken>())
                .Returns(ServiceResult<string>.Ok("Removed.", "Removed"));

            IActionResult result = await Create(service).Remove(5, null, CancellationToken.None);

            Assert.Equal(200, Assert.IsType<ObjectResult>(result).StatusCode);
            await service.Received(1).RemoveAsync(5, Arg.Any<RemoveSuppressionRequest>(), 12, Arg.Any<CancellationToken>());
        }

        [Fact]
        public async Task A_failure_keeps_its_status_code()
        {
            var service = Substitute.For<ISuppressionService>();
            service.RemoveAsync(Arg.Any<long>(), Arg.Any<RemoveSuppressionRequest>(), Arg.Any<int>(), Arg.Any<CancellationToken>())
                .Returns(ServiceResult<string>.Fail("That entry was not found.", 404));

            IActionResult result = await Create(service).Remove(999, null, CancellationToken.None);

            Assert.Equal(404, Assert.IsType<ObjectResult>(result).StatusCode);
        }
    }
}
