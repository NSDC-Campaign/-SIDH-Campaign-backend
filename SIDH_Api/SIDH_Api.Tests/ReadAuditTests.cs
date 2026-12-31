using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using NSubstitute;
using SIDH_Api.Controllers;
using SIDH_Api.DTOs;
using SIDH_Api.DTOs.Campaigns;
using SIDH_Api.DTOs.Common;
using SIDH_Api.DTOs.FormResponses;
using SIDH_Api.Helpers;
using SIDH_Api.Interfaces;
using Xunit;

namespace SIDH_Api.Tests
{
    /// <summary>
    /// Reads of candidates' personal data are audited: how many rows a user was shown, never the
    /// search text or filter values (which are often a name or a number).
    /// </summary>
    public class ReadAuditTests
    {
        private const string SecretSearch = "Asha Verma 9818818891";

        private static ControllerContext ContextFor(string userId) => new()
        {
            HttpContext = new DefaultHttpContext
            {
                User = new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim(ClaimTypes.NameIdentifier, userId) }, "test")),
            },
        };

        [Fact]
        public void The_description_has_counts_only()
        {
            Assert.Equal("page 2; 20 of 312 rows", ReadAudit.Describe(2, 20, 312, 0, false));
            Assert.Equal("page 1; 5 of 5 rows; 2 filter(s); text search", ReadAudit.Describe(1, 5, 5, 2, true));
        }

        [Fact]
        public void The_user_id_comes_from_the_token_and_is_null_when_absent()
        {
            Assert.Equal(7, ReadAudit.UserIdOf(new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim(ClaimTypes.NameIdentifier, "7") }))));
            Assert.Null(ReadAudit.UserIdOf(new ClaimsPrincipal(new ClaimsIdentity())));
        }

        [Fact]
        public async Task Viewing_form_responses_is_audited_with_counts_and_no_search_text()
        {
            var responses = Substitute.For<IFormResponseService>();
            var audit = Substitute.For<IAuditService>();
            responses.QueryAsync(4, Arg.Any<FormResponseQueryRequest>(), Arg.Any<CancellationToken>())
                .Returns(ServiceResult<PagedResult<FormResponseRow>>.Ok(new PagedResult<FormResponseRow>(new List<FormResponseRow>(), 3, 20, 57)));
            var controller = new FormResponsesController(responses, audit, Substitute.For<SIDH_Api.Services.Exports.IListExporter>()) { ControllerContext = ContextFor("9") };

            IActionResult result = await controller.Query(4, new FormResponseQueryRequest
            {
                Search = SecretSearch,
                Filters = new List<FormResponseFilter> { new() { Field = "Name", Value = "Asha Verma" } },
            }, CancellationToken.None);

            Assert.IsType<ObjectResult>(result);
            await audit.Received(1).LogAsync(
                9, "ViewFormResponses", "Form", "4", CancellationToken.None,
                Arg.Is<string?>(d => d == "page 3; 0 of 57 rows; 1 filter(s); text search"));
            // Nothing the user typed reaches the audit trail.
            await audit.DidNotReceive().LogAsync(
                Arg.Any<int?>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<CancellationToken>(),
                Arg.Is<string?>(d => d != null && (d.Contains("Asha") || d.Contains("9818"))));
        }

        [Fact]
        public async Task A_failed_form_response_query_is_not_audited_as_a_view()
        {
            var responses = Substitute.For<IFormResponseService>();
            var audit = Substitute.For<IAuditService>();
            responses.QueryAsync(Arg.Any<int>(), Arg.Any<FormResponseQueryRequest>(), Arg.Any<CancellationToken>())
                .Returns(ServiceResult<PagedResult<FormResponseRow>>.Fail("Form not found", 404));
            var controller = new FormResponsesController(responses, audit, Substitute.For<SIDH_Api.Services.Exports.IListExporter>()) { ControllerContext = ContextFor("9") };

            await controller.Query(99, new FormResponseQueryRequest(), CancellationToken.None);

            await audit.DidNotReceiveWithAnyArgs().LogAsync(default, default!, default!, default, TestContext.Current.CancellationToken);
        }

        [Fact]
        public async Task Viewing_campaign_recipients_is_audited_with_counts_and_no_search_text()
        {
            var campaigns = Substitute.For<ICampaignService>();
            var audit = Substitute.For<IAuditService>();
            campaigns.GetRecipientsAsync(12, Arg.Any<CampaignRecipientQueryParameters>(), Arg.Any<CancellationToken>())
                .Returns(ServiceResult<PagedResult<CampaignRecipientResponse>>.Ok(
                    new PagedResult<CampaignRecipientResponse>(new List<CampaignRecipientResponse>(), 1, 20, 2)));
            var controller = new CampaignsController(
                campaigns, Substitute.For<ICampaignExecutionService>(), Substitute.For<IDialerPushService>(),
                Substitute.For<ICampaignAudienceService>(), audit,
                Substitute.For<SIDH_Api.Integrations.Smartflo.IDialerCampaignDirectory>()) { ControllerContext = ContextFor("5") };

            await controller.GetCampaignRecipients(12, new CampaignRecipientQueryParameters
            {
                Search = SecretSearch,
                FormSubmitted = true,
                DeliveryStatus = "Failed",
            }, CancellationToken.None);

            await audit.Received(1).LogAsync(
                5, "ViewCampaignRecipients", "Campaign", "12", CancellationToken.None,
                Arg.Is<string?>(d => d == "page 1; 0 of 2 rows; 2 filter(s); text search"));
        }
    }
}
