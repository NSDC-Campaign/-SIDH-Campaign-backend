using System.Text.Json;
using SIDH_Api.Entities;
using SIDH_Api.Helpers;
using SIDH_Api.Interfaces;
using SIDH_Api.Services;
using Xunit;

namespace SIDH_Api.Tests
{
    /// <summary>
    /// Consent evidence: the hash chain that makes a changed, forged or middle-removed event detectable, and the wiring
    /// that makes sure it is actually written. The append-only trigger and the transaction are exercised against a real
    /// database in the live checks recorded with the release.
    /// </summary>
    public class ConsentChainTests
    {
        private static readonly DateTime T0 = new DateTime(2026, 10, 21, 9, 30, 15, DateTimeKind.Utc).AddTicks(1234567);

        private static ConsentRecord Event(long id, string? prev, string @event = "Given", string purpose = "Answers to the survey", int? campaign = 7, DateTime? at = null)
        {
            var r = new ConsentRecord
            {
                ConsentId = id,
                ReferenceId = "SIDH005",
                CampaignId = campaign,
                FormId = 4,
                ResponseId = id * 10,
                Event = @event,
                Purpose = purpose,
                NoticeVersion = "1.0",
                Method = "FormCheckbox",
                Channel = "WhatsApp",
                RecordedAt = at ?? T0.AddMinutes(id),
                PrevHash = prev,
            };
            r.RowHash = ConsentChain.ComputeHash(r);
            return r;
        }

        private static List<ConsentRecord> Chain(int length)
        {
            var list = new List<ConsentRecord>();
            string? prev = null;
            for (int i = 1; i <= length; i++)
            {
                ConsentRecord e = Event(i, prev, i % 2 == 0 ? "Withdrawn" : "Given");
                list.Add(e);
                prev = e.RowHash;
            }

            return list;
        }

        [Fact]
        public void The_same_content_always_gives_the_same_hash_and_it_is_64_lowercase_hex_characters()
        {
            ConsentRecord a = Event(1, null);
            ConsentRecord b = Event(1, null);

            Assert.Equal(a.RowHash, b.RowHash);
            Assert.Matches("^[0-9a-f]{64}$", a.RowHash);
        }

        [Fact]
        public void An_unbroken_chain_verifies()
        {
            ConsentChain.Verification result = ConsentChain.Verify(Chain(4));

            Assert.True(result.Valid);
            Assert.Empty(result.Problems);
        }

        [Theory]
        [InlineData("purpose")]
        [InlineData("event")]
        [InlineData("notice")]
        [InlineData("time")]
        [InlineData("campaign")]
        public void Changing_any_field_of_an_event_is_detected(string field)
        {
            List<ConsentRecord> chain = Chain(3);
            ConsentRecord target = chain[1];
            switch (field)
            {
                case "purpose": target.Purpose = "Something broader than what was agreed"; break;
                case "event": target.Event = "Given"; break;
                case "notice": target.NoticeVersion = "2.0"; break;
                case "time": target.RecordedAt = target.RecordedAt.AddDays(-30); break;
                case "campaign": target.CampaignId = 99; break;
            }

            ConsentChain.Verification result = ConsentChain.Verify(chain);

            Assert.False(result.Valid);
            Assert.Contains(result.Problems, p => p.Contains($"Event {target.ConsentId}") && p.Contains("changed"));
        }

        [Fact]
        public void Removing_an_event_from_the_middle_is_detected()
        {
            List<ConsentRecord> chain = Chain(4);
            chain.RemoveAt(1);

            ConsentChain.Verification result = ConsentChain.Verify(chain);

            Assert.False(result.Valid);
            Assert.Contains(result.Problems, p => p.Contains("removed"));
        }

        [Fact]
        public void A_forged_event_that_does_not_match_its_own_hash_is_detected()
        {
            List<ConsentRecord> chain = Chain(2);
            chain.Add(new ConsentRecord
            {
                ConsentId = 3, ReferenceId = "SIDH005", Event = "Given", Purpose = "Forged", Method = "Staff",
                RecordedAt = T0.AddHours(1), PrevHash = chain[1].RowHash, RowHash = new string('a', 64),
            });

            Assert.False(ConsentChain.Verify(chain).Valid);
        }

        [Fact]
        public void Two_events_that_both_follow_the_same_earlier_one_are_accepted()
        {
            // Two things recorded at the same instant for one person can both point at the same predecessor.
            ConsentRecord first = Event(1, null);
            ConsentRecord a = Event(2, first.RowHash, "Given");
            ConsentRecord b = Event(3, first.RowHash, "Withdrawn");

            Assert.True(ConsentChain.Verify(new List<ConsentRecord> { first, a, b }).Valid);
        }

        [Fact]
        public void A_person_with_no_events_verifies_trivially()
        {
            Assert.True(ConsentChain.Verify(new List<ConsentRecord>()).Valid);
        }

        [Fact]
        public void The_hash_does_not_depend_on_whether_the_time_is_marked_as_UTC()
        {
            // Written as UTC; read back from the database as "unspecified" (it keeps the ticks, not the marker). A stored
            // row must re-hash to the same value, or every real event would fail verification. (Found by the live test.)
            DateTime written = new(T0.Ticks, DateTimeKind.Utc);
            DateTime readBack = new(T0.Ticks, DateTimeKind.Unspecified);

            Assert.Equal(
                ConsentChain.ComputeHash(null, "R", 1, 2, 3, "Given", "p", "1.0", "FormCheckbox", "SMS", written),
                ConsentChain.ComputeHash(null, "R", 1, 2, 3, "Given", "p", "1.0", "FormCheckbox", "SMS", readBack));
        }

        [Fact]
        public void A_different_instant_is_a_different_hash_even_by_one_tick()
        {
            Assert.NotEqual(
                ConsentChain.ComputeHash(null, "R", 1, 2, 3, "Given", "p", "1.0", "FormCheckbox", "SMS", T0),
                ConsentChain.ComputeHash(null, "R", 1, 2, 3, "Given", "p", "1.0", "FormCheckbox", "SMS", T0.AddTicks(1)));
        }
    }

    public class ConsentWiringTests
    {
        public static IEnumerable<object[]> Writers() => new[]
        {
            new object[] { typeof(FormService) },            // records "Given" with the submission, in one transaction
            new object[] { typeof(SuppressionService) },     // records "Withdrawn" when someone asks not to be contacted
            new object[] { typeof(DataRetentionService) },   // erases / purges consent evidence (the only code allowed to)
        };

        [Theory]
        [MemberData(nameof(Writers))]
        public void The_services_that_create_or_remove_consent_evidence_depend_on_the_consent_service(Type service)
        {
            Assert.Contains(service.GetConstructors().SelectMany(c => c.GetParameters()), p => p.ParameterType == typeof(IConsentService));
        }

        [Fact]
        public void The_consent_history_is_privacy_administration_only()
        {
            Assert.True(RoleAccessConvention.Table.TryGetValue("Consent", out var policies));
            Assert.Equal(AccessPolicies.DataProtection, policies.Read);
            Assert.Equal(AccessPolicies.DataProtection, policies.Write);
        }

        [Fact]
        public void A_submission_does_not_carry_consent_unless_the_caller_says_so()
        {
            var request = new DTOs.Forms.SubmitFormRequest();

            Assert.False(request.ConsentGiven);
            Assert.Null(request.NoticeVersion);
        }

        [Fact]
        public void The_shipped_settings_do_not_enforce_consent_yet_and_do_not_purge_consent_records()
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

            Assert.False(doc.RootElement.GetProperty("Consent").GetProperty("Enforce").GetBoolean());
            Assert.Equal(0, doc.RootElement.GetProperty("Retention").GetProperty("Months").GetProperty("ConsentRecords").GetInt32());
        }
    }
}
