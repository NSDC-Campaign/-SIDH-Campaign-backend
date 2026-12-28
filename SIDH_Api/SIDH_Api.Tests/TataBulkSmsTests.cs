using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Xml.Linq;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using SIDH_Api.Entities;
using SIDH_Api.Helpers;
using SIDH_Api.Integrations.Sidh;
using SIDH_Api.Interfaces;
using SIDH_Api.Services;
using SIDH_Api.Services.Providers.Sms;
using Xunit;

namespace SIDH_Api.Tests
{
    /// <summary>
    /// Tata Tele bulk SMS by Excel file, against a scripted stand-in for Tata Tele. What matters most here: an upload
    /// that may have been received is never reported as "not sent", because that would send people the SMS twice.
    /// </summary>
    public class TataBulkSmsTests
    {
        private const string DltId = "1077061740026954321";
        private const string TataText = "Dear Candidate, Congratulations on completing PMKVY training! Share your feedback:  $1 ";

        private static readonly BulkSmsTemplate Template = new(DltId, TataText, "en");

        private sealed record Call(string Path, string Body, string? Token);

        private sealed class Handler : HttpMessageHandler
        {
            public readonly List<Call> Calls = new();
            public Func<Call, HttpResponseMessage>? Upload;
            public Func<HttpResponseMessage>? Login;
            public Func<HttpResponseMessage>? Templates;
            private int _logins;

            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                string body = request.Content is null ? string.Empty : Encoding.Latin1.GetString(await request.Content.ReadAsByteArrayAsync(cancellationToken));
                var call = new Call(request.RequestUri!.AbsolutePath.TrimStart('/'), body, request.Headers.Authorization?.Parameter);
                Calls.Add(call);
                return call.Path switch
                {
                    TataBulkSmsProvider.LoginPath => Login?.Invoke() ?? Json($$"""{"access_token":"token-{{++_logins}}","refresh_token":"r"}"""),
                    TataBulkSmsProvider.TemplatesPath => Templates?.Invoke() ?? Json(TemplateList()),
                    _ => Upload?.Invoke(call) ?? Json("""{"campaignId":"524dd42e","jobId":"524dd42e","cusTmId":"1","username":"X"}"""),
                };
            }

            public int Count(string path) => Calls.Count(c => c.Path == path);
        }

        private sealed class Factory(HttpMessageHandler handler) : IHttpClientFactory
        {
            public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
        }

        private static HttpResponseMessage Json(string json, HttpStatusCode status = HttpStatusCode.OK) =>
            new(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

        private static string TemplateList(string text = TataText, int total = 1) =>
            $$"""{"rows":[{"msgId":1,"name":"T","defaultLanguage":"en","dltTemplateId":"{{DltId}}","TemplateMsgs":[{"language":"en","message":"{{text}}"}]}],"pageSize":10,"pageIndex":0,"totalTemplates":{{total}}}""";

        private static (TataBulkSmsProvider Provider, Handler Handler) Build(string? secret = "p", int uploadTimeout = 300)
        {
            var handler = new Handler();
            var settings = new TataBulkSmsSettings
            {
                BaseUrl = "https://tata.test", ClientId = "u", Secret = secret, SenderAddr = "PMKVY", PeId = "110165",
                UploadTimeoutSeconds = uploadTimeout,
            };
            return (new TataBulkSmsProvider(Options.Create(settings), new Factory(handler), new TataBulkTokenCache(),
                NullLogger<TataBulkSmsProvider>.Instance), handler);
        }

        private static CancellationToken Ct => TestContext.Current.CancellationToken;

        // ------------------------------------------------------------------ upload

        [Fact]
        public async Task Upload_sends_the_form_fields_tata_asks_for_and_returns_its_id()
        {
            var (provider, handler) = Build();

            BulkSmsResult result = await provider.SendFileAsync(Template, "PKxx"u8.ToArray(), "campaign-7-file-1.xlsx", Ct);

            Assert.Equal(BulkSmsOutcome.Accepted, result.Outcome);
            Assert.Equal("524dd42e", result.ProviderCampaignId);
            Call call = handler.Calls.Single(c => c.Path == TataBulkSmsProvider.SendPath);
            Assert.Equal("token-1", call.Token);
            Assert.Matches("name=\"SenderAddr\"\r\n\r\nPMKVY\r\n", call.Body);
            Assert.Contains($"name=\"msg\"\r\n\r\n{TataText}\r\n", call.Body);
            Assert.Contains($"name=\"cusTemplateId\"\r\n\r\n{DltId}\r\n", call.Body);
            Assert.Contains("name=\"peId\"\r\n\r\n110165\r\n", call.Body);
            Assert.Contains("name=\"dataFile\"; filename=\"campaign-7-file-1.xlsx\"", call.Body);
            Assert.Contains("PKxx", call.Body);
        }

        [Theory]
        [InlineData("access_token")]
        [InlineData("accessToken")]
        public async Task Login_posts_the_client_id_and_secret_to_v2_and_uses_its_token(string tokenName)
        {
            var (provider, handler) = Build();
            handler.Login = () => Json($$"""{"{{tokenName}}":"abc"}""");

            await provider.SendFileAsync(Template, new byte[1], "a.xlsx", Ct);

            Assert.Equal("api/v2/accounts/users/login", handler.Calls[0].Path);
            Assert.Equal("""{"clientId":"u","secret":"p"}""", handler.Calls[0].Body);
            Assert.Null(handler.Calls[0].Token);
            Assert.Equal("abc", handler.Calls[1].Token);
        }

        [Fact]
        public async Task Token_is_reused_and_replaced_once_when_refused()
        {
            var (provider, handler) = Build();
            await provider.SendFileAsync(Template, new byte[1], "a.xlsx", Ct);
            await provider.SendFileAsync(Template, new byte[1], "b.xlsx", Ct);
            Assert.Equal(1, handler.Count(TataBulkSmsProvider.LoginPath));

            handler.Upload = c => c.Token == "token-1" ? Json("{}", HttpStatusCode.Unauthorized) : Json("""{"campaignId":"c2"}""");
            BulkSmsResult result = await provider.SendFileAsync(Template, new byte[1], "c.xlsx", Ct);

            Assert.Equal(BulkSmsOutcome.Accepted, result.Outcome);
            Assert.Equal(2, handler.Count(TataBulkSmsProvider.LoginPath));
            Assert.Equal(4, handler.Count(TataBulkSmsProvider.SendPath));
        }

        [Fact]
        public async Task A_token_refused_twice_is_not_sent_and_not_tried_for_ever()
        {
            var (provider, handler) = Build();
            handler.Upload = _ => Json("{}", HttpStatusCode.Unauthorized);

            BulkSmsResult result = await provider.SendFileAsync(Template, new byte[1], "a.xlsx", Ct);

            Assert.Equal(BulkSmsOutcome.NotSent, result.Outcome);
            Assert.Equal(2, handler.Count(TataBulkSmsProvider.SendPath));
        }

        [Theory]
        [InlineData(HttpStatusCode.InternalServerError)]
        [InlineData(HttpStatusCode.BadGateway)]
        [InlineData(HttpStatusCode.GatewayTimeout)]
        [InlineData(HttpStatusCode.RequestTimeout)]
        public async Task An_error_that_can_follow_a_received_file_is_unknown_and_sent_only_once(HttpStatusCode status)
        {
            var (provider, handler) = Build();
            handler.Upload = _ => Json("{}", status);

            BulkSmsResult result = await provider.SendFileAsync(Template, new byte[1], "a.xlsx", Ct);

            Assert.Equal(BulkSmsOutcome.Unknown, result.Outcome);
            Assert.Equal(1, handler.Count(TataBulkSmsProvider.SendPath));
        }

        [Theory]
        [InlineData("""{"status":"ok"}""")]
        [InlineData("<html>")]
        [InlineData("")]
        public async Task Success_without_an_id_is_unknown(string body)
        {
            var (provider, handler) = Build();
            handler.Upload = _ => Json(body);
            Assert.Equal(BulkSmsOutcome.Unknown, (await provider.SendFileAsync(Template, new byte[1], "a.xlsx", Ct)).Outcome);
        }

        [Fact]
        public async Task A_connection_lost_during_the_upload_is_unknown_but_one_never_made_is_not_sent()
        {
            var (provider, handler) = Build();
            handler.Upload = _ => throw new HttpRequestException("reset", new IOException());
            Assert.Equal(BulkSmsOutcome.Unknown, (await provider.SendFileAsync(Template, new byte[1], "a.xlsx", Ct)).Outcome);

            handler.Upload = _ => throw new HttpRequestException(HttpRequestError.ConnectionError, "refused", new SocketException());
            Assert.Equal(BulkSmsOutcome.NotSent, (await provider.SendFileAsync(Template, new byte[1], "a.xlsx", Ct)).Outcome);
        }

        [Fact]
        public async Task A_refused_file_is_not_sent_and_says_why()
        {
            var (provider, handler) = Build();
            handler.Upload = _ => Json("""{"message":"Insufficient balance"}""", HttpStatusCode.BadRequest);

            BulkSmsResult result = await provider.SendFileAsync(Template, new byte[1], "a.xlsx", Ct);

            Assert.Equal(BulkSmsOutcome.NotSent, result.Outcome);
            Assert.Contains("Insufficient balance", result.Error);
        }

        [Fact]
        public async Task The_upload_names_the_file_once_and_plainly_as_postman_does()
        {
            var (provider, handler) = Build();
            await provider.SendFileAsync(Template, new byte[1], "campaign-7-file-1.xlsx", Ct);

            string body = handler.Calls.Single(c => c.Path == TataBulkSmsProvider.SendPath).Body;
            // .NET's own filename* carried the quote marks inside it: a server then saw .xlsx" and refused the file.
            Assert.DoesNotContain("filename*", body);
            Assert.Contains("; filename=\"campaign-7-file-1.xlsx\"\r\n", body);
            Assert.DoesNotContain("text/plain", body);
        }

        [Theory]
        [InlineData("""{"message":"Insufficient balance"}""", "Insufficient balance")]
        [InlineData("""{"statusCode":400,"message":["dataFile must be xlsx"],"error":"Bad Request"}""", "dataFile must be xlsx")]
        [InlineData("""{"errors":[{"code":"E12","reason":"peId is wrong"}]}""", "peId is wrong")]
        [InlineData("Only xlsx files are allowed", "Only xlsx files are allowed")]
        [InlineData("{}", null)]
        [InlineData("", null)]
        public void A_refusal_shows_tatas_own_reason_whatever_its_form(string body, string? reason)
        {
            if (reason is null)
            {
                Assert.Null(TataBulkSmsProvider.Reason(body));
            }
            else
            {
                Assert.Contains(reason, TataBulkSmsProvider.Reason(body));
            }
        }

        [Fact]
        public void A_refusal_never_keeps_a_persons_number_or_link()
        {
            string reason = TataBulkSmsProvider.Reason("""{"message":"Row 3: 919876543210 https://www.nsdcpmkvy4.in/form/k7m2xq9bh4tw is not allowed for template 1077061740026954321"}""")!;

            Assert.DoesNotContain("9876543210", reason);
            Assert.DoesNotContain("k7m2xq9bh4tw", reason);
            Assert.Contains("1077061740026954321", reason);
        }

        [Fact]
        public async Task A_failed_login_uploads_nothing_and_never_shows_the_secret()
        {
            var (provider, handler) = Build(secret: "s3cret-value");
            handler.Login = () => Json("""{"message":"bad s3cret-value"}""", HttpStatusCode.Unauthorized);

            BulkSmsResult result = await provider.SendFileAsync(Template, new byte[1], "a.xlsx", Ct);

            Assert.Equal(BulkSmsOutcome.NotSent, result.Outcome);
            Assert.DoesNotContain("s3cret-value", result.Error);
            Assert.Equal(0, handler.Count(TataBulkSmsProvider.SendPath));
        }

        [Fact]
        public async Task Missing_settings_are_named_and_nothing_is_called()
        {
            var (provider, handler) = Build(secret: " ");
            Assert.Contains("TataBulkSms__Secret", provider.SetupProblem);
            Assert.Equal(BulkSmsOutcome.NotSent, (await provider.SendFileAsync(Template, new byte[1], "a.xlsx", Ct)).Outcome);
            Assert.Empty(handler.Calls);
        }

        // ------------------------------------------------------------------ template list for the campaign form

        [Fact]
        public async Task The_template_list_is_read_from_tata_with_its_dlt_id()
        {
            var (provider, handler) = Build();
            // Tata's own sample answer, shortened.
            handler.Templates = () => Json("""{"rows":[{"msgId":"a7","name":"Training PMKVY-Eng","defaultLanguage":"en","type":"p","status":1,"dltTemplateId":"1077061740026954321","TemplateMsgs":[{"language":"en","message":"Share your feedback:  $1 "}]}],"pageSize":1,"pageIndex":1,"totalTemplates":1}""");

            (TataTemplates? list, string? error) = await provider.ListTemplatesAsync(Ct);

            Assert.Null(error);
            Assert.True(list!.Complete);
            Assert.Equal(new TataTemplate("1077061740026954321", "en", "Training PMKVY-Eng", "Share your feedback:  $1 "), Assert.Single(list.Templates));
        }

        [Fact]
        public void Unapproved_templates_and_ones_without_a_dlt_id_are_left_out_and_a_part_list_is_known()
        {
            TataTemplates list = TataBulkSmsProvider.ReadTemplates("""{"rows":[{"name":"P","status":0,"dltTemplateId":"1","TemplateMsgs":[{"language":"en","message":"a $1"}]},{"name":"N","status":1,"TemplateMsgs":[{"language":"en","message":"a $1"}]},{"name":"H-Hin","status":1,"dltTemplateId":"3","defaultLanguage":"en","TemplateMsgs":[{"language":"en","message":"नमस्ते $1"}]}],"totalTemplates":7}""")!;

            Assert.Equal(("3", "hi"), (Assert.Single(list.Templates).DltTemplateId, list.Templates[0].Language));
            Assert.False(list.Complete);
            Assert.Equal(7, list.Total);
            Assert.Null(TataBulkSmsProvider.ReadTemplates("""{"message":"x"}"""));
            Assert.Null(TataBulkSmsProvider.ReadTemplates("<html>"));
        }

        [Fact]
        public async Task A_failed_template_list_says_why()
        {
            var (provider, handler) = Build();
            handler.Templates = () => Json("{}", HttpStatusCode.BadGateway);
            Assert.Contains("HTTP 502", (await provider.ListTemplatesAsync(Ct)).Error);
            Assert.Contains("TataBulkSms__Secret", (await Build(secret: "").Provider.ListTemplatesAsync(Ct)).Error);
        }

        [Theory]
        [InlineData("Share your feedback:  $1 ", "Share your feedback:  {{FormLink}}", null)]
        [InlineData("Dear $1, see $2", "Dear $1, see $2", "2 values")]
        [InlineData("Thank you", "Thank you", "no place for the form link")]
        public void Tatas_one_value_becomes_the_form_link_and_other_texts_are_not_guessed(string tata, string ours, string? problem)
        {
            Assert.Equal(ours, TataBulkSmsProvider.ToOurText(tata));
            Assert.True(TataBulkSmsProvider.SameText(TataBulkSmsProvider.ToTataText(ours), tata));
            if (problem is null)
            {
                Assert.Null(TataBulkSmsProvider.TextProblem(ours, "en"));
            }
            else
            {
                Assert.Contains(problem, TataBulkSmsProvider.TextProblem(ours, "en"));
            }
        }

        // ------------------------------------------------------------------ the language of a template: its name, not Tata's label

        [Theory]
        [InlineData("Training PMKVY-Asaami", "as", "প্ৰিয় প্ৰশিক্ষাৰ্থী, PMKVY প্ৰশিক্ষণ")]
        [InlineData("Training PMKVY-Bang", "bn", "প্রিয় প্রার্থী, পিএমকেভিওয়াই")]
        [InlineData("Training PMKVY-Eng", "en", "Dear Candidate, Share your feedback:")]
        [InlineData("Training PMKVY-Guj", "gu", "પ્રિય ઉમેદવાર, PMKVY તાલીમ")]
        [InlineData("Training PMKVY-Hin", "hi", "प्रिय अभ्यर्थी, PMKVY प्रशिक्षण")]
        [InlineData("Training PMKVY-Kannada", "kn", "ಆತ್ಮೀಯ ಅಭ್ಯರ್ಥಿ, PMKVY")]
        [InlineData("Training PMKVY-Malyalam", "ml", "പ്രിയ ഉദ്യോഗാർത്ഥി, PMKVY")]
        [InlineData("Training PMKVY-Marathi", "mr", "प्रिय उमेदवार, PMKVY प्रशिक्षण")]
        [InlineData("Training PMKVY-Odia", "or", "ପ୍ରିୟ ପ୍ରାର୍ଥୀ, ପିଏମକେଭିୱାଇ")]
        [InlineData("Training PMKVY-Punj", "pa", "ਪਿਆਰੇ ਉਮੀਦਵਾਰ ਜੀ, PMKVY। ਧੰਨਵਾਦ")]
        [InlineData("Training PMKVY-Tamil", "ta", "அன்புள்ள பயிற்சியாளரே, PMKVY")]
        [InlineData("Training PMKVY-Telugu", "te", "ప్రియమైన అభ్యర్థీ, PMKVY")]
        public void The_name_gives_the_language_although_tata_says_en(string name, string language, string text)
        {
            TataTemplate template = Assert.Single(TataBulkSmsProvider.ReadTemplates(
                $$"""{"rows":[{"name":"{{name}}","defaultLanguage":"en","status":1,"dltTemplateId":"9","TemplateMsgs":[{"language":"en","message":"{{text}} $1"}]}]}""")!.Templates);

            Assert.Equal(language, template.Language);
            Assert.Null(TataBulkSmsProvider.TextProblem(TataBulkSmsProvider.ToOurText(template.Text), language));
        }

        [Theory]
        [InlineData("Placement-Hindi", "hi")]
        [InlineData("Placement - odia ", "or")]
        [InlineData("PM-KVY-Tamil", "ta")]
        [InlineData("Training PMKVY", null)]
        [InlineData("Training Hindi", null)]
        [InlineData("Training PMKVY-", null)]
        [InlineData("Training PMKVY-Reminder", null)]
        [InlineData("Training-Eng old", null)]
        [InlineData("", null)]
        [InlineData(null, null)]
        public void A_name_without_a_known_language_at_its_end_is_never_taken_as_english(string? name, string? language) =>
            Assert.Equal(language, SmsTemplateLanguageRule.FromName(name));

        [Theory]
        [InlineData("ta", "ప్రియమైన అభ్యర్థీ {{FormLink}}", "Tamil letters")]
        [InlineData("en", "ప్రియమైన అభ్యర్థీ, PMKVY {{FormLink}}", "English letters")]
        [InlineData("hi", "Dear Candidate {{FormLink}}", "Hindi letters")]
        [InlineData("hi", "प्रिय ప్రియ {{FormLink}}", "Hindi letters")]
        [InlineData("en", "123 {{FormLink}}", "English letters")]
        [InlineData("xx", "Dear {{FormLink}}", "not known")]
        public void A_text_in_other_letters_than_its_language_cannot_be_used(string language, string text, string problem) =>
            Assert.Contains(problem, TataBulkSmsProvider.TextProblem(text, language));

        [Fact]
        public async Task A_single_sms_in_the_wrong_letters_is_not_sent()
        {
            var (provider, handler) = Build();
            SmsProviderResult result = await provider.SendAsync(new SmsProviderMessage
            {
                MobileNumber = "9876543210", Message = "x", Language = "en", DltTemplateId = DltId,
                TemplateText = "ప్రియమైన {{FormLink}}", TemplateValues = new[] { "https://x" },
            }, null, Ct);

            Assert.False(result.Success);
            Assert.Contains("English letters", result.ErrorMessage);
            Assert.Empty(handler.Calls);
        }

        // ------------------------------------------------------------------ one campaign, several languages

        [Theory]
        [InlineData("Hindi", "Goa", "hi")]          // preferred language has a tab
        [InlineData(null, "Goa", "en")]             // none given: their state's
        [InlineData("Tamil", "Goa", "en")]          // preferred has no tab: their state's
        [InlineData("Tamil", "Kerala", null)]       // neither has one: no SMS they cannot read
        public void Each_person_gets_their_preferred_language_else_their_states(string? preferred, string state, string? expected)
        {
            var states = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase) { ["Goa"] = "en", ["Bihar"] = "hi", ["Kerala"] = "ml" };
            var person = new SidhCandidate { ReferenceId = "R1", State = state, LanguagePreference = preferred };

            Assert.Equal(expected, SmsLanguage.For(person, new[] { "en", "hi" }, states));
        }

        [Fact]
        public void A_campaign_in_one_language_sends_it_to_everyone()
        {
            var states = new Dictionary<string, string?> { ["Bihar"] = "hi" };
            var person = new SidhCandidate { ReferenceId = "R1", State = "Bihar", LanguagePreference = "English" };

            Assert.Equal("hi", SmsLanguage.For(person, new[] { "hi" }, states));
        }

        [Fact]
        public void Every_language_not_begun_needs_a_file_of_its_own()
        {
            CampaignSmsFile File(string language, string status, int people) =>
                new() { Language = language, Status = status, PeopleCount = people, DltTemplateId = "1" };

            Assert.Equal(3, CampaignRunService.ExpectedFiles(Array.Empty<CampaignSmsFile>(), 60, 100, 3));
            Assert.Equal(3, CampaignRunService.ExpectedFiles(new[] { File("en", SmsFileStatus.Submitted, 20) }, 40, 100, 3));
            Assert.Equal(1, CampaignRunService.ExpectedFiles(new[] { File("en", SmsFileStatus.Submitted, 20) }, 0, 100, 2));
            Assert.Equal(4, CampaignRunService.ExpectedFiles(Array.Empty<CampaignSmsFile>(), 400, 100, 2));
        }

        [Fact]
        public void Small_states_share_a_file_by_language_then_big_states_go_from_smallest_to_biggest()
        {
            var groups = SmsFileGroups.Order(new SmsStateCount[]
            {
                new("hi", "UTTAR PRADESH", 400_000), new("hi", "BIHAR", 77_000), new("hi", "DELHI", 8_400), new("as", "ASSAM", 52_000),
                new("hi", "CHANDIGARH", 1_200), new("en", "GOA", 126), new("hi", "GOA", 0), new("en", "BIHAR", 40), new("te", "TELANGANA", 10_000),
            }, 10_000);

            Assert.Equal(new[]
            {
                "en: BIHAR, GOA = 166 in 1", "hi: CHANDIGARH, DELHI = 9600 in 1", "te: TELANGANA = 10000 in 1",
                "as: ASSAM = 52000 in 1", "hi: BIHAR = 77000 in 1", "hi: UTTAR PRADESH = 400000 in 3",
            }, groups.Select(g => $"{g.Language}: {string.Join(", ", g.States.Select(s => s.State))} = {g.People} in {g.Files(150_000)}"));
        }

        [Fact]
        public void A_small_state_limit_of_zero_gives_every_state_its_own_file()
        {
            var groups = SmsFileGroups.Order(new SmsStateCount[] { new("hi", "DELHI", 5), new("hi", "BIHAR", 3) }, 0);

            Assert.Equal(new[] { "BIHAR", "DELHI" }, groups.Select(g => Assert.Single(g.States).State));
            Assert.Empty(SmsFileGroups.Order(Array.Empty<SmsStateCount>(), 0));
        }

        [Fact]
        public void The_planned_files_are_kept_beside_the_operators_choices()
        {
            var web = new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web);
            string choices = System.Text.Json.JsonSerializer.Serialize(
                new SIDH_Api.DTOs.Campaigns.ExecuteCampaignRequest { ReferenceIds = new List<string> { "R1" }, IncludeAllPending = true }, web);
            Assert.Null(PlannedSmsFiles.Read(choices));

            string kept = PlannedSmsFiles.Write(PlannedSmsFiles.Write(choices, 7), 9);

            Assert.Equal(9, PlannedSmsFiles.Read(kept));
            var back = System.Text.Json.JsonSerializer.Deserialize<SIDH_Api.DTOs.Campaigns.ExecuteCampaignRequest>(kept, web)!;
            Assert.Equal(new[] { "R1" }, back.ReferenceIds);
            Assert.True(back.IncludeAllPending);
        }

        [Fact]
        public void A_run_expects_the_planned_files_once_they_are_known()
        {
            var run = new CampaignRun { Status = CampaignRunStatus.Running, Channel = "SMS", Total = 150, Sent = 100 };
            var files = new[] { File(SmsFileStatus.Submitted, 100), File(SmsFileStatus.Failed, 50) };

            Assert.Equal(20, CampaignRunService.ToResponse(run, new SmsFileProgress(files, 100, Planned: 20)).FilesExpected);
            Assert.Equal(1, CampaignRunService.ToResponse(run, new SmsFileProgress(files, 100, Planned: 0)).FilesExpected);
        }

        [Fact]
        public async Task Too_many_campaigns_at_tata_is_shown_as_busy_with_the_original_error()
        {
            const string tatas = "Maximum Limit Of 3 Active Campaigns Reached. Please Try Again After Some Time.";
            var (provider, handler) = Build();
            handler.Upload = _ => Json($"{{\"message\":\"{tatas}\"}}", (HttpStatusCode)429);

            BulkSmsResult file = await provider.SendFileAsync(Template, new byte[] { 1 }, "f.xlsx", Ct);
            Assert.Equal(BulkSmsOutcome.NotSent, file.Outcome);
            Assert.True(SmsGatewayBusy.Is(file.Error));

            SmsProviderResult single = await provider.SendAsync(One(), null, Ct);
            Assert.StartsWith("Tata Tele is busy", single.ErrorMessage);
            Assert.Contains(tatas, single.ErrorMessage);

            var run = new CampaignRun { Status = CampaignRunStatus.Halted, Channel = "SMS", StoppedReason = $"File 4 was not sent. {file.Error}" };
            Assert.True(CampaignRunService.ToResponse(run).GatewayBusy);
            Assert.Contains(tatas, CampaignRunService.ToResponse(run).StoppedReason);

            // Resumed, stopped for good, or stopped for another reason: not busy.
            run.Status = CampaignRunStatus.Stopped;
            Assert.False(CampaignRunService.ToResponse(run).GatewayBusy);
            Assert.False(SmsGatewayBusy.Is("Tata Tele refused the file (HTTP 400): Insufficient balance"));
            Assert.Equal("Insufficient balance", SmsGatewayBusy.Explain("Insufficient balance"));
            Assert.False(SmsGatewayBusy.Is(null));
        }

        [Fact]
        public void Each_language_has_its_own_test_recipient()
        {
            Assert.NotEqual(TestRecipient.For("hi"), TestRecipient.For("en"));
            Assert.True(TestRecipient.Is(TestRecipient.For("hi")));
            Assert.True(TestRecipient.Is("TEST-SMS"));
            Assert.False(TestRecipient.Is("UP0000001"));
        }

        // ------------------------------------------------------------------ template check

        [Fact]
        public async Task Template_check_uses_tatas_exact_text_and_ignores_only_spacing()
        {
            var (provider, _) = Build();
            var ours = Template with { Text = "Dear Candidate, Congratulations on completing PMKVY training!\nShare your feedback: $1" };

            var (template, error) = await provider.CheckTemplateAsync(ours, Ct);

            Assert.Null(error);
            Assert.Equal(TataText, template!.Text);
        }

        [Fact]
        public async Task Template_check_stops_on_other_words_or_an_unknown_id()
        {
            var (provider, handler) = Build();
            Assert.Null((await provider.CheckTemplateAsync(Template with { Text = "Hello $1" }, Ct)).Template);
            Assert.Null((await provider.CheckTemplateAsync(Template with { DltTemplateId = "999" }, Ct)).Template);

            // Only part of the list came back: not proof that the template is missing.
            handler.Templates = () => Json(TemplateList(total: 40));
            Assert.NotNull((await provider.CheckTemplateAsync(Template with { DltTemplateId = "999" }, Ct)).Template);
        }

        // ------------------------------------------------------------------ one message

        private static SmsProviderMessage One(string number = "9876543210", string value = "https://x/f/abc") => new()
        {
            MobileNumber = number, Message = "m", ReferenceId = "R1", TemplateValues = new[] { value }, Language = "en", DltTemplateId = DltId,
            TemplateText = "Dear Candidate, Congratulations on completing PMKVY training! Share your feedback: {{FormLink}}",
        };

        [Fact]
        public async Task Single_send_goes_as_a_file_and_an_unclear_answer_is_not_called_failed()
        {
            var (provider, handler) = Build();
            SmsProviderResult ok = await provider.SendAsync(One(), null, Ct);
            Assert.True(ok.Success);
            Assert.Equal("524dd42e", ok.ProviderMessageId);

            handler.Upload = _ => Json("{}", HttpStatusCode.BadGateway);
            SmsProviderResult unclear = await provider.SendAsync(One(), null, Ct);
            Assert.True(unclear.MayHaveBeenSent);
            Assert.False(SmsStatus.IsRetryable(unclear.Status));
        }

        [Theory]
        [InlineData("12345", "https://x")]
        [InlineData("9876543210", " ")]
        public async Task Single_send_refuses_a_bad_number_or_an_empty_value(string number, string value)
        {
            var (provider, handler) = Build();
            Assert.False((await provider.SendAsync(One(number, value), null, Ct)).Success);
            Assert.Empty(handler.Calls);
        }

        // ------------------------------------------------------------------ helpers

        [Theory]
        [InlineData("9876543210", "919876543210")]
        [InlineData("+91 98765-43210", "919876543210")]
        [InlineData("09876543210", "919876543210")]
        [InlineData("919876543210", "919876543210")]
        [InlineData("9198765432", "919198765432")] // ten digits that happen to start with 91
        [InlineData("5876543210", null)]
        [InlineData("98765", null)]
        [InlineData("", null)]
        [InlineData(null, null)]
        public void Numbers_become_twelve_digits_or_nothing(string? number, string? expected) =>
            Assert.Equal(expected, TataBulkSmsProvider.ToBulkNumber(number));

        [Fact]
        public void Variables_become_numbered_in_order() =>
            Assert.Equal("Hi $1 of $2: $3", TataBulkSmsProvider.ToTataText("Hi {{CandidateName}} of {{ State }}: {{FormLink}}"));

        // ------------------------------------------------------------------ the Excel file

        private static XDocument Part(byte[] file, string name)
        {
            using var zip = new ZipArchive(new MemoryStream(file), ZipArchiveMode.Read);
            using Stream s = zip.GetEntry(name)!.Open();
            return XDocument.Load(s);
        }

        [Fact]
        public void File_has_the_number_and_the_values_in_order_with_no_header()
        {
            using var writer = new SmsFileWriter();
            writer.AddRow("919876543210", new[] { "Asha & <Co>\u0001", "https://nsdcpmkvy4.in/f/abc" });
            writer.AddRow("919876543211", new[] { "रवि 😀", "https://nsdcpmkvy4.in/f/def" });
            byte[] file = writer.Finish();

            XNamespace ns = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
            List<string> strings = Part(file, "xl/sharedStrings.xml").Root!.Elements(ns + "si").Select(e => e.Value).ToList();
            List<List<(string Ref, string Value)>> rows = Part(file, "xl/worksheets/sheet1.xml").Descendants(ns + "row")
                .Select(r => r.Elements(ns + "c").Select(c => ((string)c.Attribute("r")!,
                    (string?)c.Attribute("t") == "s" ? strings[int.Parse(c.Value)] : c.Value)).ToList()).ToList();

            Assert.Equal(new[] { ("A1", "919876543210"), ("B1", "Asha & <Co>"), ("C1", "https://nsdcpmkvy4.in/f/abc") }, rows[0]);
            Assert.Equal(new[] { ("A2", "919876543211"), ("B2", "रवि 😀"), ("C2", "https://nsdcpmkvy4.in/f/def") }, rows[1]);
        }

        [Fact]
        public void A_full_file_of_150000_people_stays_under_the_limit()
        {
            using var writer = new SmsFileWriter();
            for (int i = 0; i < 150_000; i++)
            {
                writer.AddRow("91" + (9_000_000_000 + Random.Shared.NextInt64(999_999_999)), new[] { "https://nsdcpmkvy4.in/f/" + ShortLinkCode.New() });
            }

            long before = writer.Size;
            byte[] file = writer.Finish();
            Assert.True(file.Length < new TataBulkSmsSettings().EffectiveMaxFileBytes, $"{file.Length} bytes");
            Assert.InRange(file.Length - before, 0, 100_000); // the running size is close enough to stop in time
        }

        // ------------------------------------------------------------------ progress

        private static CampaignSmsFile File(string status, int people, bool uploading = false) => new()
        {
            Status = status, PeopleCount = people, UploadStartedDate = uploading || status != SmsFileStatus.Preparing ? DateTime.UtcNow : null,
        };

        [Fact]
        public void Expected_files_count_what_is_done_and_what_is_left()
        {
            Assert.Equal(1, CampaignRunService.ExpectedFiles(Array.Empty<CampaignSmsFile>(), 150_000, 150_000));
            Assert.Equal(2, CampaignRunService.ExpectedFiles(Array.Empty<CampaignSmsFile>(), 150_001, 150_000));
            Assert.Equal(3, CampaignRunService.ExpectedFiles(new[] { File(SmsFileStatus.Submitted, 100), File(SmsFileStatus.Preparing, 40) }, 150, 100));
            Assert.Equal(2, CampaignRunService.ExpectedFiles(new[] { File(SmsFileStatus.Submitted, 100), File(SmsFileStatus.Preparing, 50, true) }, 50, 100));
            // A refused file does not count; its people are still left.
            Assert.Equal(1, CampaignRunService.ExpectedFiles(new[] { File(SmsFileStatus.Failed, 100) }, 100, 100));
        }

        [Fact]
        public void A_run_shows_its_files_and_marks_one_being_uploaded()
        {
            var run = new CampaignRun { Status = CampaignRunStatus.Running, Channel = "SMS", Total = 150, Sent = 100 };
            var progress = new SmsFileProgress(new[] { File(SmsFileStatus.Submitted, 100), File(SmsFileStatus.Preparing, 50, true) }, 100);

            var response = CampaignRunService.ToResponse(run, progress);

            Assert.True(response.ByFile);
            Assert.Equal(1, response.FilesSubmitted);
            Assert.Equal(2, response.FilesExpected);
            Assert.Equal("Uploading", response.Files[1].Status);
        }
    }
}
