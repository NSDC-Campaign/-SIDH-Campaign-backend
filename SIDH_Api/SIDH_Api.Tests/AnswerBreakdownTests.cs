using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using NSubstitute;
using SIDH_Api.Controllers;
using SIDH_Api.DTOs;
using SIDH_Api.DTOs.Common;
using SIDH_Api.DTOs.FormResponses;
using SIDH_Api.Helpers;
using SIDH_Api.Interfaces;
using Xunit;

namespace SIDH_Api.Tests
{
    /// <summary>The "Breakdown by question" view. Every name, number and email here is made up.</summary>
    public class AnswerBreakdownTests
    {
        private static readonly FormQuestion[] Questions =
        {
            new("IsCandidate", false), new("StatedJobRole", true), new("CurrentStatus", false),
        };

        [Fact]
        public void Questions_are_read_in_form_order_and_typed_ones_are_marked()
        {
            const string html = """
                <!-- <input type="text" name="Removed"> -->
                <input type="radio" name="IsCandidate" value="Yes"><input type="radio" name="IsCandidate" value="No">
                <input class="form-control" data-name="x" id="a"
                       name="StatedJobRole" data-maxlength="120" />
                <select name='CurrentStatus'><option>Employed</option></select>
                <input type="hidden" name="Token"><input type="checkbox" name="Consent"><input type="email" name="Email">
                <textarea name="Remarks"></textarea><input type="submit" value="Send">
                <script>var s = '<input type="text" name="FromScript">';</script>
                """;

            Assert.Equal(new FormQuestion[]
            {
                new("IsCandidate", false), new("StatedJobRole", true), new("CurrentStatus", false), new("Token", false),
                new("Consent", false), new("Email", true), new("Remarks", true),
            }, FormQuestions.Read(html));
            Assert.Empty(FormQuestions.Read(null));
        }

        [Fact]
        public void The_live_form_has_exactly_three_typed_questions()
        {
            string? dir = AppContext.BaseDirectory;
            while (dir is not null && !Directory.Exists(Path.Combine(dir, "SIDH_Api", "wwwroot", "forms")))
            {
                dir = Path.GetDirectoryName(dir);
            }

            string html = File.ReadAllText(Path.Combine(dir!, "SIDH_Api", "wwwroot", "forms", "PostCertificationTracking.html"));
            IReadOnlyList<FormQuestion> questions = FormQuestions.Read(html);

            Assert.Equal("IsCandidate", questions[0].Field);
            Assert.Equal(new[] { "StatedJobRole", "CertificateReasonOther", "CurrentStatusOther" },
                questions.Where(q => q.Typed).Select(q => q.Field));

            // Every question that is not typed has its wording, and no reason is left as a bare code.
            Dictionary<string, Dictionary<string, string>> choices = FormQuestions.Choices(html);
            Assert.Equal(questions.Where(q => !q.Typed).Select(q => q.Field).Order(), choices.Keys.Order());
            Dictionary<string, string> reasons = choices["CertificateNotReceivedReason"];
            Assert.Equal(new[] { "1", "2", "3", "4", "5", "6", "88" }, reasons.Keys);
            Assert.All(reasons.Values, wording => Assert.Matches("^[A-Z][a-z]", wording));
        }

        [Fact]
        public void The_wording_of_each_choice_is_read_from_the_form()
        {
            const string html = """
                <select name="Reason"><option value="">Select…</option>
                  <option value="1" data-i18n-hi="क > ख">Centre did not
                     give it</option><option value='88'>Other &amp; more</option><option>No code</option></select>
                <input type="radio" name="Rating" id="r1" value="1"><label for="r1" data-i18n-hi="१">1 — <b>Not</b> satisfied</label>
                <input type="radio" name="Rating" id="r2" value="2">
                <label for="job">Job</label><input type="text" name="Job" id="job" value="x">
                """;

            Dictionary<string, Dictionary<string, string>> choices = FormQuestions.Choices(html);

            Assert.Equal(new[] { "Reason", "Rating" }, choices.Keys);
            Assert.Equal(new Dictionary<string, string> { ["1"] = "Centre did not give it", ["88"] = "Other & more" }, choices["Reason"]);
            Assert.Equal(new Dictionary<string, string> { ["1"] = "1 — Not satisfied" }, choices["Rating"]);
            Assert.Empty(FormQuestions.Choices(null));
        }

        [Fact]
        public void A_typed_question_sends_its_top_five_and_the_true_totals()
        {
            var answers = Enumerable.Range(1, 300).Select(i => new AnswerCount("StatedJobRole", $"Role {i:000}", i))
                .Append(new AnswerCount("CurrentStatus", "Employed", 7))
                .Append(new AnswerCount("CurrentStatus", "Studying", 9))
                .Append(new AnswerCount("IsCandidate", "Yes", 16))
                .ToList();

            List<FieldBreakdown> fields = AnswerBreakdown.Build(answers, Questions);

            Assert.Equal(new[] { "IsCandidate", "StatedJobRole", "CurrentStatus" }, fields.Select(f => f.Field));
            Assert.True(fields[1].Typed);
            Assert.Equal(300, fields[1].Distinct);
            Assert.Equal(300 * 301 / 2, fields[1].Answers);
            Assert.Equal(new[] { "Role 300", "Role 299", "Role 298", "Role 297", "Role 296" }, fields[1].Values.Select(v => v.Value));
            Assert.False(fields[2].Typed);
            Assert.Equal(new[] { "Studying", "Employed" }, fields[2].Values.Select(v => v.Value));
            Assert.Equal(16, fields[2].Answers);
        }

        [Fact]
        public void A_question_missing_from_the_form_goes_last_and_is_typed_only_when_its_answers_are_many()
        {
            var answers = Enumerable.Range(1, 13).Select(i => new AnswerCount("OldNotes", $"Note {i}", 1))
                .Concat(Enumerable.Range(1, 12).Select(i => new AnswerCount("OldChoice", $"Choice {i}", 1)))
                .Append(new AnswerCount("IsCandidate", "Yes", 1));

            List<FieldBreakdown> fields = AnswerBreakdown.Build(answers, Questions);

            Assert.Equal(new[] { "IsCandidate", "OldChoice", "OldNotes" }, fields.Select(f => f.Field));
            Assert.Equal(new[] { false, false, true }, fields.Select(f => f.Typed));
            Assert.Equal(12, fields[1].Values.Count);
        }

        [Fact]
        public void See_all_pages_through_every_answer_and_can_search()
        {
            var answers = Enumerable.Range(1, 250).Select(i => new AnswerCount("StatedJobRole", $"Role {i:000}", 251 - i)).ToList();

            PagedResult<FieldValueCount> last = AnswerBreakdown.Find(answers, null, 3, 100);
            Assert.Equal(250, last.TotalCount);
            Assert.Equal(50, last.Items.Count);
            Assert.Equal("Role 250", last.Items[^1].Value);

            PagedResult<FieldValueCount> found = AnswerBreakdown.Find(answers, " role 01 ", 1, 100);
            Assert.Equal(10, found.TotalCount);
            Assert.Empty(AnswerBreakdown.Find(answers, null, int.MaxValue, 100).Items);
        }

        [Fact]
        public void Hidden_numbers_are_merged_and_cannot_be_searched_for()
        {
            var answers = new[]
            {
                new AnswerCount("StatedJobRole", "Tailor 9000000001", 1),
                new AnswerCount("StatedJobRole", "tailor 9000000002 ", 2),
                new AnswerCount("StatedJobRole", "Tailor", 1),
            };

            PagedResult<FieldValueCount> all = AnswerBreakdown.Find(answers, null, 1, 20);
            Assert.Equal(new[] { 3, 1 }, all.Items.Select(v => v.Count));
            Assert.Equal("Tailor [number hidden]", all.Items[0].Value);
            Assert.Equal(0, AnswerBreakdown.Find(answers, "90000", 1, 20).TotalCount);
            Assert.DoesNotContain(AnswerBreakdown.Build(answers, Questions)[0].Values, v => v.Value.Contains("90000"));
        }

        [Theory]
        [InlineData("call me 9000000001", "call me [number hidden]")]
        [InlineData("+91 90000-00001 please", "[number hidden] please")]
        [InlineData("90000 00001", "[number hidden]")]
        [InlineData("(011) 2345-6789", "([number hidden]")]
        [InlineData("मेरा नंबर ९०००००००१२ है", "मेरा नंबर [number hidden] है")]
        [InlineData("1234 5678 9012", "[number hidden]")]
        [InlineData("write to made.up+1@example.com, thanks", "write to [email hidden], thanks")]
        [InlineData("made.up @ example.com", "[email hidden]")]
        [InlineData("madeup@upi", "[email hidden]")]
        public void Phone_numbers_and_emails_are_hidden_inside_an_answer(string typed, string shown) =>
            Assert.Equal(shown, PiiMasking.HideContacts(typed));

        [Theory]
        [InlineData("Data Entry Operator")]
        [InlineData("Salary 10000-15000")]
        [InlineData("Batch 2023-2024")]
        [InlineData("Joined 15-06-2024")]
        [InlineData("₹ 1,50,000 a year")]
        [InlineData("Helper @ a shop")]
        [InlineData("डेटा एंट्री ऑपरेटर")]
        [InlineData("")]
        [InlineData(null)]
        public void Ordinary_answers_are_left_alone(string? typed) => Assert.Equal(typed, PiiMasking.HideContacts(typed));

        [Fact]
        public async Task Looking_at_all_answers_is_audited_without_the_search_text()
        {
            var responses = Substitute.For<IFormResponseService>();
            var audit = Substitute.For<IAuditService>();
            responses.GetAnswersAsync(5, Arg.Any<FormAnswersRequest>(), Arg.Any<CancellationToken>())
                .Returns(ServiceResult<PagedResult<FieldValueCount>>.Ok(new PagedResult<FieldValueCount>(new List<FieldValueCount>(), 1, 100, 42)));
            var controller = new FormResponsesController(responses, audit, Substitute.For<SIDH_Api.Services.Exports.IListExporter>())
            {
                ControllerContext = new ControllerContext
                {
                    HttpContext = new DefaultHttpContext
                    {
                        User = new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim(ClaimTypes.NameIdentifier, "9") })),
                    },
                },
            };

            await controller.Answers(5, new FormAnswersRequest { Field = "StatedJobRole", Find = "asha" }, CancellationToken.None);

            await audit.Received(1).LogAsync(9, "ViewFormAnswers", "Form", "5", CancellationToken.None,
                Arg.Is<string?>(d => d == "page 1; 0 of 42 rows; text search"));
        }
    }
}
