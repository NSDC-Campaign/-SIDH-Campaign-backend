using SIDH_Api.Entities;
using SIDH_Api.Integrations.Sidh;
using Xunit;

namespace SIDH_Api.Tests
{
    /// <summary>Reading candidates loaded from a client file: what is cleaned, what is skipped. Numbers are made up.</summary>
    public class CandidateImportTests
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
            Assert.Equal(expected, CandidateImportMapper.Phone(raw));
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
            Assert.Null(CandidateImportMapper.Phone(raw));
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
            Assert.Equal(new DateOnly(y, m, d), CandidateImportMapper.Date(raw));
        }

        [Theory]
        [InlineData("not a date")]
        [InlineData("31/02/2025")]
        [InlineData("")]
        public void An_unreadable_date_is_left_empty(string raw)
        {
            Assert.Null(CandidateImportMapper.Date(raw));
        }

        [Fact]
        public void A_row_maps_to_a_candidate_with_the_state_matched_to_the_list()
        {
            var stats = new CandidateImportStats();
            IReadOnlyList<SidhCandidate> result = CandidateImportMapper.Map(new[]
            {
                new CandidateImport
                {
                    CandidateId = " C-1 ", CandidateName = "  Test   Candidate ", Phone = "9000000001",
                    CandidateState = "HARYANA", TcState = "Odisha", TcDistrict = "Hisar", JobRole = "Field Technician",
                    FirstCertifiedDate = "14/11/2025", TpName = "TP One", TcName = "Centre One", Gender = "Female",
                },
            }, States, stats);

            SidhCandidate c = Assert.Single(result);
            Assert.Equal("C-1", c.ReferenceId);
            Assert.Equal("Test Candidate", c.FullName);
            Assert.Equal("+919000000001", c.MobileNumber);
            Assert.Equal("Haryana", c.State);          // the candidate's state, in the list's spelling
            Assert.Equal(8, c.StateId);
            Assert.Equal("Hisar", c.District);
            Assert.Equal("Field Technician", c.Course);
            Assert.Equal(new DateOnly(2025, 11, 14), c.CertificationDate);
            Assert.Equal("TP One", c.TrainingPartner);
            Assert.Equal("Centre One", c.TrainingCentre);
            Assert.Equal(1, stats.Kept);
        }

        [Theory]
        [InlineData("Jammu & Kashmir", 11)]
        [InlineData("J&K", 11)]
        [InlineData("Orissa", 20)]
        [InlineData("  odisha ", 20)]
        public void State_names_match_despite_case_ampersands_and_old_spellings(string raw, int expected)
        {
            IReadOnlyList<SidhCandidate> result = CandidateImportMapper.Map(
                new[] { new CandidateImport { CandidateId = "C-1", CandidateState = raw } }, States, new CandidateImportStats());

            Assert.Equal(expected, Assert.Single(result).StateId);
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
                IReadOnlyList<SidhCandidate> result = CandidateImportMapper.Map(
                    new[] { new CandidateImport { CandidateId = "C-1", CandidateState = raw } }, states, new CandidateImportStats());

                Assert.Equal(38, Assert.Single(result).StateId);
                Assert.Equal(listName, result[0].State);
            }
        }

        [Fact]
        public void The_training_centre_state_is_used_when_the_candidate_state_is_missing()
        {
            IReadOnlyList<SidhCandidate> result = CandidateImportMapper.Map(
                new[] { new CandidateImport { CandidateId = "C-1", TcState = "Odisha", TcCDate = "2025-01-02" } }, States, new CandidateImportStats());

            Assert.Equal(20, result[0].StateId);
            Assert.Equal(new DateOnly(2025, 1, 2), result[0].CertificationDate);   // completion date when no certified date
        }

        [Fact]
        public void Rows_without_an_id_are_skipped_and_a_repeated_id_keeps_the_last_row()
        {
            var stats = new CandidateImportStats();
            IReadOnlyList<SidhCandidate> result = CandidateImportMapper.Map(new[]
            {
                new CandidateImport { CandidateId = "C-1", Phone = "9000000001" },
                new CandidateImport { CandidateId = "  ", Phone = "9000000002" },
                new CandidateImport { CandidateId = "C-2", Phone = "9000000003" },
                new CandidateImport { CandidateId = "c-1", Phone = "9000000004" },
            }, States, stats);

            Assert.Equal(new[] { "c-1", "C-2" }, result.Select(c => c.ReferenceId));
            Assert.Equal("+919000000004", result[0].MobileNumber);
            Assert.Equal(4, stats.Rows);
            Assert.Equal(2, stats.Kept);
            Assert.Equal(1, stats.NoCandidateId);
            Assert.Equal(1, stats.Duplicates);
        }

        [Fact]
        public void Bad_phones_dates_and_unknown_states_are_counted_but_the_candidate_is_kept()
        {
            var stats = new CandidateImportStats();
            IReadOnlyList<SidhCandidate> result = CandidateImportMapper.Map(new[]
            {
                new CandidateImport { CandidateId = "C-1", Phone = "12345", FirstCertifiedDate = "soon", CandidateState = "Atlantis" },
                new CandidateImport { CandidateId = "C-2", CandidateState = "atlantis" },
            }, States, stats);

            Assert.Equal(2, result.Count);
            Assert.Null(result[0].MobileNumber);
            Assert.Null(result[0].StateId);
            Assert.Equal("Atlantis", result[0].State);
            Assert.Equal(1, stats.BadPhone);
            Assert.Equal(1, stats.BadDate);
            Assert.Equal(2, stats.UnmatchedStates["Atlantis"]);
        }

        [Fact]
        public void The_source_setting_picks_the_database_in_any_case()
        {
            Assert.True(new SidhSettings { Source = " database " }.UsesDatabase);
            Assert.False(new SidhSettings().UsesDatabase);
            Assert.False(new SidhSettings { Source = "Api" }.UsesDatabase);
        }
    }
}
