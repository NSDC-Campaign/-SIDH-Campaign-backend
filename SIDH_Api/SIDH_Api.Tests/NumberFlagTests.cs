using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using NSubstitute;
using SIDH_Api.Controllers;
using SIDH_Api.DTOs;
using SIDH_Api.DTOs.Campaigns;
using SIDH_Api.DTOs.NumberFlags;
using SIDH_Api.Entities;
using SIDH_Api.Helpers;
using SIDH_Api.Interfaces;
using SIDH_Api.Services;
using Xunit;

namespace SIDH_Api.Tests
{
    /// <summary>
    /// Wrong-number flags ("Numbers to fix"): every path that contacts people consults them, the entities hold no contact
    /// details, and the staff endpoints are wired and gated. The database behaviour is exercised against a real database
    /// in the live checks recorded with the release.
    /// </summary>
    public class NumberFlagWiringTests
    {
        public static IEnumerable<object[]> SendPaths() => new[]
        {
            new object[] { typeof(CampaignAudienceService) },     // dialer push, WhatsApp execution, audience preview
            new object[] { typeof(CampaignExecutionService) },    // SMS / IVRS execution, form links
            new object[] { typeof(SmsService) },                  // single, bulk and retry SMS
            new object[] { typeof(WhatsAppService) },             // single send, retry, bulk retry
            new object[] { typeof(IvrsService) },                 // call campaigns and retries
            new object[] { typeof(SmartfloCallEventService) },    // raises and clears flags from dispositions
        };

        [Theory]
        [MemberData(nameof(SendPaths))]
        public void Every_service_that_contacts_people_takes_the_wrong_number_flags(Type service)
        {
            bool takesIt = service.GetConstructors().Any(c => c.GetParameters().Any(p => p.ParameterType == typeof(INumberFlagService)));

            Assert.True(takesIt, $"{service.Name} must depend on INumberFlagService so it cannot send a link to a wrong number.");
        }

        [Fact]
        public void The_number_flags_controller_is_covered_by_the_role_table()
        {
            Assert.True(RoleAccessConvention.Table.TryGetValue("NumberFlags", out var policies));
            Assert.Equal(AccessPolicies.Reporting, policies.Read);
            Assert.Equal(AccessPolicies.CampaignOperations, policies.Write);
        }

        [Theory]
        [InlineData(typeof(NumberFlag))]
        [InlineData(typeof(DialerCall))]
        public void The_new_tables_hold_no_contact_details_or_recordings(Type entity)
        {
            string[] forbidden = { "Phone", "Mobile", "Number", "Name", "Email", "Recording", "Url" };
            IEnumerable<string> columns = entity.GetProperties().Select(p => p.Name)
                // The keys and the campaign's name for the flag's reason are not contact details.
                .Where(n => n is not "NumberFlagId" and not "CampaignName");

            Assert.DoesNotContain(columns, c => forbidden.Any(f => c.Contains(f, StringComparison.OrdinalIgnoreCase)));
        }

        [Fact]
        public void A_wrong_number_is_reported_apart_from_the_other_exclusions()
        {
            var audience = new ResolvedAudience { ExcludedWrongNumber = 3 };

            Assert.Contains("flagged as wrong", audience.EmptyReason("push", "pushed"));
            Assert.Contains("Numbers to fix", NumberFlagMessages.Blocked);
            Assert.Equal("Wrong number", NumberFlagReason.Label(NumberFlagReason.WrongNumber));
            Assert.Equal("Invalid number", NumberFlagReason.Label(NumberFlagReason.InvalidNumber));
            Assert.NotNull(typeof(CampaignAudienceRequest).GetProperty(nameof(CampaignAudienceRequest.IncludeWrongNumberReferenceIds)));
        }
    }

    public class NumberFlagControllerTests
    {
        private static NumberFlagsController Create(INumberFlagService service, string userId = "12") => new(service)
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
        public async Task Clearing_passes_the_signed_in_user_and_the_note()
        {
            var service = Substitute.For<INumberFlagService>();
            var request = new ClearNumberFlagRequest { Note = "SIDH corrected the number" };
            service.ClearAsync(7, request, 12, Arg.Any<CancellationToken>()).Returns(ServiceResult<string>.Ok("Cleared.", "Cleared"));

            IActionResult result = await Create(service).Clear(7, request, CancellationToken.None);

            Assert.Equal(200, Assert.IsType<ObjectResult>(result).StatusCode);
            await service.Received(1).ClearAsync(7, request, 12, Arg.Any<CancellationToken>());
        }

        [Fact]
        public async Task The_export_is_a_csv_file_and_records_who_asked()
        {
            var service = Substitute.For<INumberFlagService>();
            service.ExportCsvAsync(Arg.Any<NumberFlagQueryParameters>(), 12, Arg.Any<CancellationToken>())
                .Returns(ServiceResult<string>.Ok("ReferenceId,State\n\"R-1\",\"Assam\"\n"));

            IActionResult result = await Create(service).Export(new NumberFlagQueryParameters(), CancellationToken.None);

            var file = Assert.IsType<FileContentResult>(result);
            Assert.StartsWith("text/csv", file.ContentType);
            Assert.EndsWith(".csv", file.FileDownloadName);
            await service.Received(1).ExportCsvAsync(Arg.Any<NumberFlagQueryParameters>(), 12, Arg.Any<CancellationToken>());
        }

        [Fact]
        public async Task A_failed_export_keeps_its_status_code()
        {
            var service = Substitute.For<INumberFlagService>();
            service.ExportCsvAsync(Arg.Any<NumberFlagQueryParameters>(), Arg.Any<int>(), Arg.Any<CancellationToken>())
                .Returns(ServiceResult<string>.Fail("Could not reach SIDH.", 502));

            IActionResult result = await Create(service).Export(new NumberFlagQueryParameters(), CancellationToken.None);

            Assert.Equal(502, Assert.IsType<ObjectResult>(result).StatusCode);
        }
    }
}
