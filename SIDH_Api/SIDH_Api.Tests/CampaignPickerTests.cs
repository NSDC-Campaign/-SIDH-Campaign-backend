using System.Reflection;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SIDH_Api.Controllers;
using SIDH_Api.DTOs.Campaigns;
using SIDH_Api.Helpers;
using SIDH_Api.Services;
using Xunit;

namespace SIDH_Api.Tests
{
    /// <summary>
    /// The campaign's candidate picker and chunked push: the browser gets one page of candidates at a time, an empty
    /// selection pushes nobody, and "Select all" pushes in chunks. The database side is exercised in the live checks.
    /// </summary>
    public class CampaignPickerTests
    {
        [Fact]
        public void The_picker_endpoint_needs_the_candidate_directory_permission_on_top_of_reporting()
        {
            MethodInfo action = typeof(CampaignsController).GetMethod(nameof(CampaignsController.GetCandidates))!;

            Assert.Contains(action.GetCustomAttributes<HttpGetAttribute>(), a => a.Template == "{id:int}/candidates");
            Assert.Contains(action.GetCustomAttributes<AuthorizeAttribute>(), a => a.Policy == AccessPolicies.CandidateDirectory);
        }

        [Fact]
        public void The_count_endpoint_is_a_plain_read()
        {
            MethodInfo action = typeof(CampaignsController).GetMethod(nameof(CampaignsController.GetCandidateCount))!;

            Assert.Contains(action.GetCustomAttributes<HttpGetAttribute>(), a => a.Template == "{id:int}/candidate-count");
            Assert.DoesNotContain(action.GetCustomAttributes<AuthorizeAttribute>(), a => a.Policy == AccessPolicies.CandidateDirectory);
        }

        [Fact]
        public void A_push_sends_at_most_one_chunk_and_select_all_is_an_explicit_choice()
        {
            Assert.Equal(5000, OzonetelCampaignService.MaxPushChunkSize);
            Assert.Equal(1000, new SIDH_Api.Integrations.Dialer.DialerSettings().PushChunkSize);   // well inside Azure's 230 s request limit

            var request = new CampaignAudienceRequest();
            Assert.False(request.SelectAll);   // nothing chosen = nobody, not everyone
            Assert.False(request.Summary);     // full lists unless the caller asks for a summary
        }

        [Fact]
        public void A_picker_page_never_carries_a_full_phone_number_field_name_other_than_the_masked_one()
        {
            string[] names = typeof(CampaignCandidateRow).GetProperties().Select(p => p.Name).ToArray();

            Assert.Equal(new[] { "ReferenceId", "Name", "Phone", "State", "HasPhone", "Group" }, names);
        }
    }
}
