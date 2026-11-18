using System.Text.Json;
using Microsoft.Extensions.Options;
using SIDH_Api.Helpers;
using SIDH_Api.Services;
using Xunit;

namespace SIDH_Api.Tests
{
    /// <summary>
    /// Lawful basis and message class on a campaign: what may be saved, what may run, and that the paths that contact
    /// people actually check it. Saving and the live behaviour are exercised against a real database in the live checks.
    /// </summary>
    public class CampaignBasisTests
    {
        [Theory]
        [InlineData("consent", "Consent")]
        [InlineData(" LegitimateUse ", "LegitimateUse")]
        [InlineData("LEGALOBLIGATION", "LegalObligation")]
        [InlineData("notstated", "NotStated")]
        [InlineData("because I said so", null)]
        [InlineData("", null)]
        public void A_lawful_basis_is_one_of_the_four_or_nothing(string input, string? expected)
        {
            Assert.Equal(expected, CampaignBasis.NormaliseBasis(input));
        }

        [Theory]
        [InlineData("marketing", "Marketing")]
        [InlineData("SERVICE", "Service")]
        [InlineData("promo", null)]
        public void A_message_class_is_service_or_marketing_or_nothing(string input, string? expected)
        {
            Assert.Equal(expected, CampaignBasis.NormaliseClass(input));
        }

        [Fact]
        public void Marketing_is_only_allowed_with_consent_as_its_basis()
        {
            Assert.Null(CampaignBasis.Validate(CampaignBasis.Consent, CampaignBasis.Marketing));

            foreach (string basis in new[] { CampaignBasis.LegitimateUse, CampaignBasis.LegalObligation, CampaignBasis.NotStated })
            {
                string? error = CampaignBasis.Validate(basis, CampaignBasis.Marketing);
                Assert.NotNull(error);
                Assert.Contains("consent", error, StringComparison.OrdinalIgnoreCase);
            }
        }

        [Fact]
        public void A_service_campaign_is_allowed_with_any_basis()
        {
            foreach (string basis in CampaignBasis.Bases)
            {
                Assert.Null(CampaignBasis.Validate(basis, CampaignBasis.Service));
            }
        }

        [Fact]
        public void A_campaign_that_does_not_state_its_basis_runs_unless_the_Client_has_asked_for_the_stricter_rule()
        {
            Assert.Null(CampaignBasis.RunBlockedReason(CampaignBasis.NotStated, CampaignBasis.Service, requireBasisStated: false));
            Assert.NotNull(CampaignBasis.RunBlockedReason(CampaignBasis.NotStated, CampaignBasis.Service, requireBasisStated: true));
            Assert.Null(CampaignBasis.RunBlockedReason(CampaignBasis.LegitimateUse, CampaignBasis.Service, requireBasisStated: true));
        }

        [Fact]
        public void The_marketing_rule_is_rechecked_at_run_time_so_a_hand_edited_row_cannot_bypass_it()
        {
            Assert.NotNull(CampaignBasis.RunBlockedReason(CampaignBasis.LegitimateUse, CampaignBasis.Marketing, requireBasisStated: false));
            Assert.Null(CampaignBasis.RunBlockedReason(CampaignBasis.Consent, CampaignBasis.Marketing, requireBasisStated: true));
        }

        [Theory]
        [InlineData(null, null)]
        [InlineData("garbage", "garbage")]
        public void Unrecognised_stored_values_are_treated_as_the_safe_defaults(string? basis, string? messageClass)
        {
            // Not stated + Service: allowed to run unless the stricter rule is on; never an accidental "marketing".
            Assert.Null(CampaignBasis.RunBlockedReason(basis, messageClass, requireBasisStated: false));
            Assert.NotNull(CampaignBasis.RunBlockedReason(basis, messageClass, requireBasisStated: true));
        }

        [Fact]
        public void The_services_that_run_or_push_a_campaign_take_the_campaign_rules()
        {
            foreach (Type service in new[] { typeof(CampaignExecutionService), typeof(OzonetelCampaignService) })
            {
                Assert.Contains(service.GetConstructors().SelectMany(c => c.GetParameters()),
                    p => p.ParameterType == typeof(IOptions<CampaignRulesSettings>));
            }
        }

        [Fact]
        public void The_shipped_settings_do_not_require_a_stated_basis_yet()
        {
            string? dir = AppContext.BaseDirectory;
            while (dir is not null && !File.Exists(Path.Combine(dir, "SIDH_Api", "appsettings.json")))
            {
                dir = Path.GetDirectoryName(dir);
            }

            Assert.NotNull(dir);
            using JsonDocument doc = JsonDocument.Parse(
                File.ReadAllText(Path.Combine(dir!, "SIDH_Api", "appsettings.json")),
                new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });

            Assert.False(doc.RootElement.GetProperty("Campaigns").GetProperty("RequireLawfulBasis").GetBoolean());
        }
    }
}
