using SIDH_Api.Entities;
using SIDH_Api.Helpers;
using SIDH_Api.Integrations.Sidh;
using Xunit;

namespace SIDH_Api.Tests
{
    /// <summary>A candidate's language (preferred, else their state's, else English) and campaign targeting by state and language.</summary>
    public class CampaignLanguageTests
    {
        private static readonly Dictionary<string, string?> StateLanguages = new(StringComparer.OrdinalIgnoreCase)
        {
            ["Haryana"] = "hi",
            ["Maharashtra"] = "mr",
            ["Assam"] = "as",
            ["Goa"] = "en",
            ["Sikkim"] = null,
        };

        private static readonly Dictionary<string, int> StateIds = new(StringComparer.OrdinalIgnoreCase)
        {
            ["Haryana"] = 8,
            ["Maharashtra"] = 15,
            ["Assam"] = 3,
            ["Goa"] = 7,
        };

        private static SidhCandidate Candidate(string? state, string? preferred = null, int? stateId = null) => new()
        {
            ReferenceId = "CAN_" + Guid.NewGuid().ToString("N")[..8],
            State = state,
            StateId = stateId,
            LanguagePreference = preferred,
        };

        [Theory]
        [InlineData("Hindi", "hi")]
        [InlineData("HINDI", "hi")]
        [InlineData(" hindi ", "hi")]
        [InlineData("hi", "hi")]
        [InlineData("hi-IN", "hi")]
        [InlineData("हिंदी", "hi")]
        [InlineData("Bangla", "bn")]
        [InlineData("Oriya", "or")]
        [InlineData("Odia", "or")]
        [InlineData("Assamese", "as")]
        [InlineData("Hindi, English", "hi")]   // several: the first
        [InlineData("Tamil / English", "ta")]
        [InlineData("English", "en")]
        public void Language_values_are_read_as_codes(string raw, string expected)
        {
            Assert.Equal(expected, CandidateLanguage.Normalize(raw));
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("  ")]
        [InlineData("Klingon")]
        [InlineData("NA")]
        public void Blank_or_unknown_languages_are_null(string? raw)
        {
            Assert.Null(CandidateLanguage.Normalize(raw));
        }

        [Fact]
        public void Preferred_language_comes_first()
        {
            Assert.Equal("hi", CandidateLanguage.Resolve(Candidate("Maharashtra", "Hindi"), StateLanguages));
        }

        [Fact]
        public void Without_a_usable_preferred_language_the_state_language_is_used()
        {
            Assert.Equal("mr", CandidateLanguage.Resolve(Candidate("Maharashtra"), StateLanguages));
            Assert.Equal("mr", CandidateLanguage.Resolve(Candidate("Maharashtra", "Klingon"), StateLanguages));
            Assert.Equal("as", CandidateLanguage.Resolve(Candidate("ASSAM "), StateLanguages));
        }

        [Fact]
        public void Without_either_it_is_English()
        {
            Assert.Equal("en", CandidateLanguage.Resolve(Candidate("Sikkim"), StateLanguages));
            Assert.Equal("en", CandidateLanguage.Resolve(Candidate(null), StateLanguages));
            Assert.Equal("en", CandidateLanguage.Resolve(Candidate("Atlantis"), StateLanguages));
        }

        [Fact]
        public void No_states_and_no_languages_targets_everyone()
        {
            var targeting = new CampaignTargeting(Array.Empty<int>(), Array.Empty<string>(), StateIds, StateLanguages);

            Assert.True(targeting.Matches(Candidate("Goa")));
            Assert.True(targeting.Matches(Candidate(null)));
        }

        [Fact]
        public void Languages_only_targets_speakers_in_any_state()
        {
            var targeting = new CampaignTargeting(Array.Empty<int>(), new[] { "hi" }, StateIds, StateLanguages);

            Assert.True(targeting.Matches(Candidate("Haryana")));                 // state language
            Assert.True(targeting.Matches(Candidate("Maharashtra", "Hindi")));    // preferred language
            Assert.False(targeting.Matches(Candidate("Maharashtra")));
            Assert.False(targeting.Matches(Candidate("Haryana", "Marathi")));     // preferred beats state
        }

        [Fact]
        public void States_and_languages_must_both_match()
        {
            var targeting = new CampaignTargeting(new[] { 15 }, new[] { "hi" }, StateIds, StateLanguages);

            Assert.True(targeting.Matches(Candidate("Maharashtra", "Hindi")));
            Assert.False(targeting.Matches(Candidate("Maharashtra")));            // Marathi
            Assert.False(targeting.Matches(Candidate("Haryana")));                // Hindi, wrong state
        }

        [Fact]
        public void States_match_by_id_or_by_name()
        {
            var targeting = new CampaignTargeting(new[] { 8 }, Array.Empty<string>(), StateIds, StateLanguages);

            Assert.True(targeting.Matches(Candidate("Somewhere", stateId: 8)));
            Assert.True(targeting.Matches(Candidate("haryana")));
            Assert.False(targeting.Matches(Candidate("Goa")));
        }

        [Fact]
        public void Target_language_codes_ignore_case()
        {
            var targeting = new CampaignTargeting(Array.Empty<int>(), new[] { " HI " }, StateIds, StateLanguages);

            Assert.True(targeting.Matches(Candidate("Haryana")));
        }

        [Fact]
        public void The_import_reads_the_preferred_language_and_counts_unknown_values()
        {
            var rows = new List<CandidateImport>
            {
                new() { CandidateId = "CAN_1", Phone = "9000000001", CandidateState = "Haryana", PreferredLanguage = "Marathi" },
                new() { CandidateId = "CAN_2", Phone = "9000000002", CandidateState = "Haryana", PreferredLanguage = "Klingon" },
                new() { CandidateId = "CAN_3", Phone = "9000000003", CandidateState = "Haryana" },
            };
            var stats = new CandidateImportStats();

            IReadOnlyList<SidhCandidate> candidates = CandidateImportMapper.Map(rows, StateIds, stats);

            Assert.Equal("mr", candidates.Single(c => c.ReferenceId == "CAN_1").LanguagePreference);
            Assert.Null(candidates.Single(c => c.ReferenceId == "CAN_2").LanguagePreference);
            Assert.Null(candidates.Single(c => c.ReferenceId == "CAN_3").LanguagePreference);
            Assert.Equal(1, stats.UnknownLanguages["Klingon"]);
        }
    }
}
