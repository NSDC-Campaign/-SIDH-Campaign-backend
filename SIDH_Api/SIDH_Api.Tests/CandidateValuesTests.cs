using SIDH_Api.Integrations.Sidh;
using Xunit;

namespace SIDH_Api.Tests
{
    /// <summary>Cleaning the values of candidate records, and the candidate source setting. Numbers are made up.</summary>
    public class CandidateValuesTests
    {
        private static readonly Dictionary<string, int> States = new(StringComparer.OrdinalIgnoreCase)
        {
            ["Haryana"] = 8,
            ["Jammu and Kashmir"] = 11,
            ["Odisha"] = 20,
        };

        [Theory]
        [InlineData("9000000001", "+919000000001")]
        [InlineData("+91 90000 00001", "+919000000001")]
        [InlineData("919000000001", "+919000000001")]
        [InlineData("09000000001", "+919000000001")]
        [InlineData("90000-00001", "+919000000001")]
        [InlineData("9000000001.0", "+919000000001")]
        [InlineData("9.000000001E+9", "+919000000001")]
        [InlineData("9.19000000001E+11", "+919000000001")]
        public void Phone_numbers_are_cleaned_to_plus_91_and_ten_digits(string raw, string expected)
        {
            Assert.Equal(expected, CandidateValues.Phone(raw));
        }

        [Theory]
        [InlineData("9.00000E+09")]   // a rounded display: digits are lost
        [InlineData("12345")]
        [InlineData("5000000001")]    // not a mobile number
        [InlineData("90000000012")]
        [InlineData("")]
        [InlineData(null)]
        public void Phone_numbers_that_cannot_be_trusted_are_left_empty(string? raw)
        {
            Assert.Null(CandidateValues.Phone(raw));
        }

        [Theory]
        [InlineData("2025-11-14", 2025, 11, 14)]
        [InlineData("2025-11-14 00:00:00", 2025, 11, 14)]
        [InlineData("14/11/2025", 2025, 11, 14)]
        [InlineData("05/06/2025", 2025, 6, 5)]       // day first, as in India
        [InlineData("14-Nov-2025", 2025, 11, 14)]
        [InlineData("45975", 2025, 11, 14)]           // Excel day number
        public void Dates_are_read_in_the_forms_spreadsheets_use(string raw, int y, int m, int d)
        {
            Assert.Equal(new DateOnly(y, m, d), CandidateValues.Date(raw));
        }

        [Theory]
        [InlineData("not a date")]
        [InlineData("31/02/2025")]
        [InlineData("")]
        public void An_unreadable_date_is_left_empty(string raw)
        {
            Assert.Null(CandidateValues.Date(raw));
        }

        [Theory]
        [InlineData("Jammu & Kashmir", 11)]
        [InlineData("J&K", 11)]
        [InlineData("Orissa", 20)]
        [InlineData("  odisha ", 20)]
        public void State_names_match_despite_case_ampersands_and_old_spellings(string raw, int expected)
        {
            Assert.Equal(expected, CandidateValues.MatchState(CandidateValues.StateIndex(States), raw)?.Id);
        }

        [Theory]
        [InlineData("The Dadra and Nagar Haveli and Daman and Diu")]
        [InlineData("Dadra and Nagar Haveli and Daman and Diu")]
        public void The_dadra_and_daman_spellings_match_whichever_the_state_list_uses(string listName)
        {
            var states = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase) { [listName] = 38 };
            foreach (string raw in new[]
                     {
                         "THE DADRA AND NAGAR HAVELI AND DAMAN AND DIU", "Dadra & Nagar Haveli and Daman & Diu",
                         "Dadra and Nagar Haveli", "Daman & Diu",
                     })
            {
                Assert.Equal((listName, 38), CandidateValues.MatchState(CandidateValues.StateIndex(states), raw));
            }
        }

        [Theory]
        [InlineData("Atlantis")]
        [InlineData("")]
        [InlineData(null)]
        public void An_unknown_state_matches_nothing(string? raw)
        {
            Assert.Null(CandidateValues.MatchState(CandidateValues.StateIndex(States), raw));
        }

        [Theory]
        [InlineData("Api")]
        [InlineData(" nsdc ")]
        [InlineData("")]
        public void A_known_candidate_source_is_accepted_in_any_case(string source)
        {
            Assert.Null(new SidhSettings { Source = source }.SourceProblem);
        }

        [Theory]
        [InlineData("Database")]   // the client's Excel file, removed
        [InlineData("Nsdcc")]      // a typing mistake
        public void An_unknown_candidate_source_is_refused_and_not_read_as_the_api(string source)
        {
            string? problem = new SidhSettings { Source = source }.SourceProblem;

            Assert.Contains($"\"{source}\"", problem);
            Assert.Contains("Sidh__Source", problem);
        }
    }
}
