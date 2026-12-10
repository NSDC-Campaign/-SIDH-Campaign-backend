using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using SIDH_Api.Controllers;
using SIDH_Api.Helpers;
using SIDH_Api.Integrations.Dialer;
using SIDH_Api.Integrations.Smartflo;
using SIDH_Api.Interfaces;
using SIDH_Api.Services;
using Xunit;

namespace SIDH_Api.Tests
{
    /// <summary>
    /// The Smartflo dialer integration, tested against a scripted stand-in for Smartflo (no account was available when it
    /// was written). What is covered: the sign-in and token reuse, the lead-list lookup and creation, the shape of the
    /// bulk upload, the rate-limit wait, and the reading of webhook events. Real response bodies are undocumented by
    /// Smartflo, so the reading is deliberately tolerant and is checked against several plausible shapes.
    /// </summary>
    public class SmartfloTests
    {
        private sealed class ScriptedHandler : HttpMessageHandler
        {
            public readonly List<(HttpMethod Method, string Path, string Body, string? Auth)> Calls = new();
            private readonly Func<HttpMethod, string, string, HttpResponseMessage> _respond;

            public ScriptedHandler(Func<HttpMethod, string, string, HttpResponseMessage> respond) => _respond = respond;

            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                string body = request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken);
                string path = request.RequestUri!.AbsolutePath;
                Calls.Add((request.Method, path, body, request.Headers.Authorization?.Parameter));
                return _respond(request.Method, path, body);
            }
        }

        private static HttpResponseMessage Json(string json, HttpStatusCode status = HttpStatusCode.OK) =>
            new(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

        private static (SmartfloDialerClient Client, ScriptedHandler Handler) Build(
            Func<HttpMethod, string, string, HttpResponseMessage> respond, Action<SmartfloSettings>? configure = null)
        {
            var settings = new SmartfloSettings { Email = "ops@example.org", Password = "not-a-real-password", RequestsPerSecond = 1000 };
            configure?.Invoke(settings);

            var handler = new ScriptedHandler(respond);
            var http = new HttpClient(handler) { BaseAddress = new Uri("https://smartflo.test/") };
            var api = new SmartfloApi(http, Options.Create(settings), new SmartfloTokenCache(), NullLogger<SmartfloApi>.Instance);
            return (new SmartfloDialerClient(api, Options.Create(settings), NullLogger<SmartfloDialerClient>.Instance), handler);
        }

        private static DialerBatch Batch(int campaignId = 77, int leads = 2) => new()
        {
            CampaignId = campaignId,
            CampaignName = "Post training survey",
            ProviderCampaign = "dialer-9",
            Leads = Enumerable.Range(1, leads).Select(i => new DialerLead
            {
                ReferenceId = "SIDH00" + i,
                PhoneNumber = "98765432" + (10 + i),
                CandidateUrl = "cand" + i,
                AgentUrl = "agent" + i,
            }).ToList(),
            FormLinkBase = "https://spa.test/form/",
        };

        private const string LoginOk = """{"success":true,"access_token":"tok-1","token_type":"bearer","expires_in":3600}""";

        // ------------------------------------------------------------------ dialer campaign picker

        private static (SmartfloDialerCampaigns Directory, ScriptedHandler Handler) BuildDirectory(
            Func<HttpMethod, string, string, HttpResponseMessage> respond, bool configured = true)
        {
            var settings = configured ? new SmartfloSettings { ApiToken = "test-token" } : new SmartfloSettings();
            var handler = new ScriptedHandler(respond);
            var http = new HttpClient(handler) { BaseAddress = new Uri("https://smartflo.test/") };
            var api = new SmartfloApi(http, Options.Create(settings), new SmartfloTokenCache(), NullLogger<SmartfloApi>.Instance);
            var cache = new Microsoft.Extensions.Caching.Memory.MemoryCache(new Microsoft.Extensions.Caching.Memory.MemoryCacheOptions());
            return (new SmartfloDialerCampaigns(api, Options.Create(settings), cache, NullLogger<SmartfloDialerCampaigns>.Instance), handler);
        }

        [Fact]
        public async Task Dialer_campaigns_are_listed_with_id_and_name_only_and_kept_for_a_few_minutes()
        {
            // The shape a real account returned (values changed): agent and group IDs come too and must be dropped.
            const string body = """{"success":true,"data":[{"id":600002,"name":"Zeta survey","shared_with_agent":"1,2","shared_with_agent_group":"3","created_by":1,"added_by":1},{"id":600001,"name":"Alpha calls","created_by":1}]}""";
            (SmartfloDialerCampaigns directory, ScriptedHandler handler) = BuildDirectory((_, _, _) => Json(body));

            DialerCampaignList first = await directory.ListAsync(refresh: false, CancellationToken.None);
            DialerCampaignList second = await directory.ListAsync(refresh: false, CancellationToken.None);

            Assert.True(first.Available);
            Assert.Equal(new[] { new DialerCampaignOption("600001", "Alpha calls"), new DialerCampaignOption("600002", "Zeta survey") }, first.Campaigns);
            Assert.Same(first, second);
            Assert.Single(handler.Calls);
            Assert.Equal("/v1/dialer/campaign", handler.Calls[0].Path);
            Assert.Equal("test-token", handler.Calls[0].Auth);

            await directory.ListAsync(refresh: true, CancellationToken.None);
            Assert.Equal(2, handler.Calls.Count);
        }

        [Fact]
        public async Task Dialer_campaign_list_falls_back_when_Smartflo_is_not_set_up_or_refuses()
        {
            (SmartfloDialerCampaigns notSetUp, ScriptedHandler unused) = BuildDirectory((_, _, _) => Json("{}"), configured: false);
            DialerCampaignList none = await notSetUp.ListAsync(false, CancellationToken.None);
            Assert.False(none.Available);
            Assert.Empty(none.Campaigns);
            Assert.Empty(unused.Calls);

            (SmartfloDialerCampaigns refusing, ScriptedHandler handler) = BuildDirectory(
                (_, _, _) => Json("""{"success":false,"message":"Unauthenticated."}""", HttpStatusCode.Unauthorized));
            DialerCampaignList refused = await refusing.ListAsync(false, CancellationToken.None);
            Assert.False(refused.Available);
            Assert.Contains("Unauthenticated.", refused.Reason);

            // A failure is not kept: the next request asks again.
            await refusing.ListAsync(false, CancellationToken.None);
            Assert.Equal(2, handler.Calls.Count);
        }

        [Theory]
        [InlineData("""[{"campaign_id":"7","campaign_name":"Bare array"}]""", "7", "Bare array")]
        [InlineData("""{"data":{"data":[{"id":8,"name":"Paged"}]}}""", "8", "Paged")]
        [InlineData("""{"data":[{"id":9}]}""", "9", "Campaign 9")]
        public void Dialer_campaign_reading_tolerates_other_shapes(string body, string id, string name)
        {
            Assert.Equal(new[] { new DialerCampaignOption(id, name) }, SmartfloDialerCampaigns.Parse(body));
        }

        // ------------------------------------------------------------------ refusals carry Smartflo's reasons

        [Theory]
        [InlineData("""{"errors":{"name":["The name has already been taken."]}}""", "HTTP 422: name: The name has already been taken.")]
        [InlineData("""{"success":false,"message":"The given data was invalid.","errors":{"field.1":["Invalid field."]}}""", "HTTP 422: The given data was invalid.; field.1: Invalid field.")]
        [InlineData("""{"success":false,"error":{"message":"Lead 9876543210 is invalid"}}""", "HTTP 422: Lead ******3210 is invalid")]
        [InlineData("", "HTTP 422")]
        [InlineData("<html>Unprocessable</html>", "HTTP 422")]
        [InlineData("plain refusal for dialer 603065", "HTTP 422: plain refusal for dialer 603065")]
        // The answer a real account gave for "SIDH-C1153" (Smartflo HTML-escapes its text).
        [InlineData("""{"success":false,"errors":{"name":["The name should not have special characters ( !@#$%^&amp;()_-+=:;\\,.&gt;&lt;/?|{}[]*)"]}}""",
            "HTTP 422: name: The name should not have special characters ( !@#$%^&()_-+=:;\\,.></?|{}[]*)")]
        public void A_validation_refusal_is_described_with_its_reasons_and_no_phone_number(string body, string expected)
        {
            Assert.Equal(expected, new SmartfloResponse(HttpStatusCode.UnprocessableEntity, body).Describe());
        }

        [Theory]
        [InlineData(null, "SIDHC1153")]
        [InlineData("SIDH-C", "SIDHC1153")]
        [InlineData("SIDH_Campaign ", "SIDHCampaign1153")]
        public void Lead_list_names_carry_no_special_characters_Smartflo_refuses(string? prefix, string expected)
        {
            (SmartfloDialerClient client, _) = Build((_, _, _) => Json("{}"), s => { if (prefix is not null) s.ListNamePrefix = prefix; });
            Assert.Equal(expected, client.ListNameFor(1153));
            Assert.Matches("^[A-Za-z0-9]+$", client.ListNameFor(1153));
        }

        // ------------------------------------------------------------------ sign-in and the upload

        [Fact]
        public async Task A_push_signs_in_finds_the_list_uploads_the_leads_and_tells_the_operator_what_is_left_to_do()
        {
            (SmartfloDialerClient client, ScriptedHandler handler) = Build((m, path, _) => path switch
            {
                "/v1/auth/login" => Json(LoginOk),
                "/v1/broadcast/lists" => Json("""{"success":true,"data":[{"id":41,"name":"SIDHC77"},{"id":42,"name":"Other"}]}"""),
                "/v1/broadcast/leads/41" => Json("""{"success":true,"message":"ok","batch_id":"b-9"}"""),
                _ => Json("{}", HttpStatusCode.NotFound),
            });

            DialerUploadResult result = await client.UploadBatchAsync(Batch(), TestContext.Current.CancellationToken);

            Assert.True(result.Success);
            Assert.Equal("b-9", result.TransactionId);
            // Smartflo never reports back on a batch, so even with a batch id the upload is complete at once (not "Queued").
            Assert.Contains("attached to dialer campaign dialer-9", result.Note);
            Assert.DoesNotContain(handler.Calls, c => c.Path == "/v1/broadcast/list");      // the list already existed: not created again
            Assert.DoesNotContain(handler.Calls, c => c.Method == HttpMethod.Put);          // the campaign could not be read (404 here), so it is not changed
        }

        [Fact]
        public async Task The_bulk_upload_carries_the_number_the_reference_and_the_two_links_and_nothing_else()
        {
            (SmartfloDialerClient client, ScriptedHandler handler) = Build((m, path, _) => path switch
            {
                "/v1/auth/login" => Json(LoginOk),
                "/v1/broadcast/lists" => Json("""[{"id":"41","name":"sidhc77"}]"""),
                "/v1/broadcast/leads/41" => Json("""{"success":true}"""),
                _ => Json("{}", HttpStatusCode.NotFound),
            });

            await client.UploadBatchAsync(Batch(), TestContext.Current.CancellationToken);

            var upload = handler.Calls.Single(c => c.Path == "/v1/broadcast/leads/41");
            using JsonDocument doc = JsonDocument.Parse(upload.Body);
            Assert.Equal("skip", doc.RootElement.GetProperty("duplicate_option").GetString());
            JsonElement first = doc.RootElement.GetProperty("data")[0];
            Assert.Equal(new[] { "field_0", "field_5", "field_6", "field_7", "field_8" }, first.EnumerateObject().Select(p => p.Name).OrderBy(n => n));
            Assert.Equal("SIDH001", first.GetProperty("field_5").GetString());
            // Only the link codes: the dialer campaign's Screen Pop-Up URL in the portal adds https://<site>/form/.
            Assert.Equal("cand1", first.GetProperty("field_6").GetString());
            Assert.Equal("agent1", first.GetProperty("field_7").GetString());
            // The SIDH campaign number, so a call event names its SIDH campaign exactly.
            Assert.Equal("77", first.GetProperty("field_8").GetString());
            Assert.Equal("tok-1", upload.Auth);
        }

        [Fact]
        public async Task A_missing_list_is_created_with_the_campaign_s_name_and_then_found_by_listing_again()
        {
            int listCalls = 0;
            (SmartfloDialerClient client, ScriptedHandler handler) = Build((m, path, _) => path switch
            {
                "/v1/auth/login" => Json(LoginOk),
                "/v1/broadcast/lists" => ++listCalls == 1
                    ? Json("""{"success":true,"data":[]}""")
                    : Json("""{"success":true,"data":[{"id":55,"name":"SIDHC77"}]}"""),
                "/v1/broadcast/list" => Json("""{"Success":true,"Message":"created"}"""),
                "/v1/broadcast/leads/55" => Json("""{"success":true}"""),
                _ => Json("{}", HttpStatusCode.NotFound),
            });

            DialerUploadResult result = await client.UploadBatchAsync(Batch(), TestContext.Current.CancellationToken);

            Assert.True(result.Success);
            var create = handler.Calls.Single(c => c.Path == "/v1/broadcast/list");
            using JsonDocument doc = JsonDocument.Parse(create.Body);
            Assert.Equal("SIDHC77", doc.RootElement.GetProperty("name").GetString());
            // Only the custom fields (they become field_5 to field_8); the built-in name/e-mail/address/company
            // fields must not be repeated, or every value lands one column off (seen on a real account).
            Assert.Equal(new[] { "ReferenceId", "CandidateForm", "AgentForm", "SidhCampaign" },
                doc.RootElement.GetProperty("field").EnumerateArray().Select(e => e.GetString()));
        }

        private static (SmartfloDialerClient Client, ScriptedHandler Handler) BuildForUpload(Action<SmartfloSettings>? configure = null) =>
            Build((m, path, _) => path switch
            {
                "/v1/auth/login" => Json(LoginOk),
                "/v1/broadcast/lists" => Json("""[{"id":"41","name":"sidhc77"}]"""),
                "/v1/broadcast/leads/41" => Json("""{"success":true}"""),
                _ => Json("{}", HttpStatusCode.NotFound),
            }, configure);

        private static JsonElement FirstLead(ScriptedHandler handler) =>
            JsonDocument.Parse(handler.Calls.Single(c => c.Path == "/v1/broadcast/leads/41").Body).RootElement.GetProperty("data")[0];

        [Fact]
        public async Task With_full_links_switched_on_the_fields_carry_whole_links()
        {
            (SmartfloDialerClient client, ScriptedHandler handler) = BuildForUpload(s => s.SendFullFormLinks = true);

            await client.UploadBatchAsync(Batch(), TestContext.Current.CancellationToken);

            JsonElement first = FirstLead(handler);
            Assert.Equal("https://spa.test/form/cand1", first.GetProperty("field_6").GetString());
            Assert.Equal("https://spa.test/form/agent1", first.GetProperty("field_7").GetString());
        }

        [Fact]
        public async Task With_the_candidate_field_emptied_only_the_agent_code_is_sent()
        {
            (SmartfloDialerClient client, ScriptedHandler handler) = BuildForUpload(s => s.CandidateUrlField = "");

            await client.UploadBatchAsync(Batch(), TestContext.Current.CancellationToken);

            JsonElement first = FirstLead(handler);
            Assert.Equal(new[] { "field_0", "field_5", "field_7", "field_8" }, first.EnumerateObject().Select(p => p.Name).OrderBy(n => n));
            Assert.Equal("agent1", first.GetProperty("field_7").GetString());
        }

        [Fact]
        public async Task Codes_only_do_not_need_the_public_base_url()
        {
            (SmartfloDialerClient client, ScriptedHandler handler) = BuildForUpload();
            DialerBatch batch = Batch();

            DialerUploadResult result = await client.UploadBatchAsync(new DialerBatch
            {
                CampaignId = batch.CampaignId,
                CampaignName = batch.CampaignName,
                ProviderCampaign = batch.ProviderCampaign,
                Leads = batch.Leads,
                FormLinkBase = null,
            }, TestContext.Current.CancellationToken);

            Assert.True(result.Success);
            Assert.Equal("agent1", FirstLead(handler).GetProperty("field_7").GetString());
        }

        [Fact]
        public async Task With_full_links_and_no_public_base_url_nothing_is_sent_because_the_links_cannot_be_built()
        {
            (SmartfloDialerClient client, ScriptedHandler handler) = Build((_, _, _) => Json("{}"), s => s.SendFullFormLinks = true);
            DialerBatch batch = Batch();

            DialerUploadResult result = await client.UploadBatchAsync(new DialerBatch
            {
                CampaignId = batch.CampaignId,
                CampaignName = batch.CampaignName,
                ProviderCampaign = batch.ProviderCampaign,
                Leads = batch.Leads,
                FormLinkBase = null,
            }, TestContext.Current.CancellationToken);

            Assert.False(result.Success);
            Assert.Contains("PublicBaseUrl", result.ErrorMessage);
            Assert.Empty(handler.Calls);
        }

        [Fact]
        public async Task The_list_id_in_the_create_response_is_used_when_there_is_one()
        {
            (SmartfloDialerClient client, ScriptedHandler handler) = Build((m, path, _) => path switch
            {
                "/v1/auth/login" => Json(LoginOk),
                "/v1/broadcast/lists" => Json("""{"success":true,"data":[]}"""),
                "/v1/broadcast/list" => Json("""{"success":true,"data":{"list_id":"88"}}"""),
                "/v1/broadcast/leads/88" => Json("""{"success":true}"""),
                _ => Json("{}", HttpStatusCode.NotFound),
            });

            Assert.True((await client.UploadBatchAsync(Batch(), TestContext.Current.CancellationToken)).Success);
            Assert.Equal(1, handler.Calls.Count(c => c.Path == "/v1/broadcast/lists"));
        }

        [Fact]
        public async Task A_list_that_cannot_be_found_after_creating_it_is_reported_not_guessed()
        {
            (SmartfloDialerClient client, _) = Build((m, path, _) => path switch
            {
                "/v1/auth/login" => Json(LoginOk),
                "/v1/broadcast/lists" => Json("""{"success":true,"data":[]}"""),
                "/v1/broadcast/list" => Json("""{"success":true}"""),
                _ => Json("{}", HttpStatusCode.NotFound),
            });

            DialerUploadResult result = await client.UploadBatchAsync(Batch(), TestContext.Current.CancellationToken);

            Assert.False(result.Success);
            Assert.Contains("id could not be found", result.ErrorMessage);
        }

        [Fact]
        public async Task A_rejected_upload_says_why_without_echoing_the_numbers_sent()
        {
            (SmartfloDialerClient client, _) = Build((m, path, _) => path switch
            {
                "/v1/auth/login" => Json(LoginOk),
                "/v1/broadcast/lists" => Json("""{"data":[{"id":41,"name":"SIDHC77"}]}"""),
                "/v1/broadcast/leads/41" => Json("""{"success":false,"message":"Invalid number 9876543211"}""", HttpStatusCode.BadRequest),
                _ => Json("{}", HttpStatusCode.NotFound),
            });

            DialerUploadResult result = await client.UploadBatchAsync(Batch(), TestContext.Current.CancellationToken);

            Assert.False(result.Success);
            Assert.Contains("HTTP 400", result.ErrorMessage);
        }

        [Fact]
        public async Task A_wrong_password_stops_before_anything_is_sent_and_the_password_is_not_in_the_message()
        {
            (SmartfloDialerClient client, ScriptedHandler handler) = Build((m, path, _) =>
                Json("""{"success":false,"message":"The username or password is incorrect."}""", HttpStatusCode.Unauthorized));

            DialerUploadResult result = await client.UploadBatchAsync(Batch(), TestContext.Current.CancellationToken);

            Assert.False(result.Success);
            Assert.Contains("sign-in failed", result.ErrorMessage);
            Assert.DoesNotContain("not-a-real-password", result.ErrorMessage);
            Assert.All(handler.Calls, c => Assert.Equal("/v1/auth/login", c.Path));
        }

        [Fact]
        public async Task Without_credentials_nothing_is_attempted()
        {
            (SmartfloDialerClient client, ScriptedHandler handler) = Build((m, p, b) => Json("{}"), s => { s.Email = null; s.Password = null; });

            Assert.False(client.IsConfigured);
            DialerUploadResult result = await client.UploadBatchAsync(Batch(), TestContext.Current.CancellationToken);

            Assert.False(result.Success);
            Assert.Empty(handler.Calls);
        }

        // ------------------------------------------------------------------ the token

        [Fact]
        public async Task The_login_token_is_reused_and_renewed_once_when_it_is_refused()
        {
            int logins = 0;
            int uploads = 0;
            (SmartfloDialerClient client, ScriptedHandler handler) = Build((m, path, _) => path switch
            {
                "/v1/auth/login" => Json($$"""{"success":true,"access_token":"tok-{{++logins}}","expires_in":3600}"""),
                "/v1/broadcast/lists" => Json("""{"data":[{"id":41,"name":"SIDHC77"}]}"""),
                "/v1/broadcast/leads/41" => ++uploads == 1 ? Json("{}", HttpStatusCode.Unauthorized) : Json("""{"success":true}"""),
                _ => Json("{}", HttpStatusCode.NotFound),
            });

            Assert.True((await client.UploadBatchAsync(Batch(), TestContext.Current.CancellationToken)).Success);
            Assert.Equal(2, logins);   // one to start, one after the 401
            Assert.Equal("tok-2", handler.Calls.Last(c => c.Path == "/v1/broadcast/leads/41").Auth);

            // A second push reuses the renewed token.
            Assert.True((await client.UploadBatchAsync(Batch(), TestContext.Current.CancellationToken)).Success);
            Assert.Equal(2, logins);
        }

        [Fact]
        public async Task A_portal_api_token_is_used_as_it_is_and_no_login_is_made()
        {
            (SmartfloDialerClient client, ScriptedHandler handler) = Build((m, path, _) => path switch
            {
                "/v1/broadcast/lists" => Json("""{"data":[{"id":41,"name":"SIDHC77"}]}"""),
                "/v1/broadcast/leads/41" => Json("""{"success":true}"""),
                _ => Json("{}", HttpStatusCode.NotFound),
            }, s => { s.ApiToken = "portal-token"; s.Email = null; s.Password = null; });

            Assert.True((await client.UploadBatchAsync(Batch(), TestContext.Current.CancellationToken)).Success);
            Assert.DoesNotContain(handler.Calls, c => c.Path == "/v1/auth/login");
            Assert.All(handler.Calls, c => Assert.Equal("portal-token", c.Auth));
        }

        [Fact]
        public async Task The_account_rate_limit_is_waited_out_and_the_request_repeated()
        {
            int uploads = 0;
            (SmartfloDialerClient client, _) = Build((m, path, _) => path switch
            {
                "/v1/auth/login" => Json(LoginOk),
                "/v1/broadcast/lists" => Json("""{"data":[{"id":41,"name":"SIDHC77"}]}"""),
                "/v1/broadcast/leads/41" => ++uploads == 1 ? Json("""{"success":"false","message":"Too many requests."}""", HttpStatusCode.TooManyRequests) : Json("""{"success":true}"""),
                _ => Json("{}", HttpStatusCode.NotFound),
            });

            Assert.True((await client.UploadBatchAsync(Batch(), TestContext.Current.CancellationToken)).Success);
            Assert.Equal(2, uploads);
        }

        // ------------------------------------------------------------------ attaching the list

        /// <summary>
        /// A scripted Smartflo whose dialer campaign "dialer-9" holds <paramref name="campaignJson"/> until a PUT arrives,
        /// then whatever <paramref name="afterPut"/> builds from the PUT body (default: the same campaign with the sent map).
        /// </summary>
        private static (SmartfloDialerClient Client, ScriptedHandler Handler) BuildWithCampaign(
            string campaignJson, Func<string, string>? afterPut = null, HttpStatusCode putStatus = HttpStatusCode.OK,
            Action<SmartfloSettings>? configure = null)
        {
            string current = campaignJson;
            return Build((m, path, body) =>
            {
                switch (path)
                {
                    case "/v1/auth/login": return Json(LoginOk);
                    case "/v1/broadcast/lists": return Json("""{"data":[{"id":41,"name":"SIDHC77"}]}""");
                    case "/v1/broadcast/leads/41": return Json("""{"success":true}""");
                    case "/v1/dialer/campaign/dialer-9" when m == HttpMethod.Get: return Json(current);
                    case "/v1/dialer/campaign/dialer-9" when m == HttpMethod.Put:
                        if (putStatus != HttpStatusCode.OK)
                        {
                            return Json("""{"success":false,"message":"no"}""", putStatus);
                        }

                        current = afterPut is not null ? afterPut(body) : WithMap(campaignJson, body);
                        return Json("""{"success":true,"message":"updated"}""");
                    default: return Json("{}", HttpStatusCode.NotFound);
                }
            }, configure);
        }

        /// <summary>The campaign JSON with its lead_list_map replaced by the one in a PUT body.</summary>
        private static string WithMap(string campaignJson, string putBody)
        {
            var campaign = System.Text.Json.Nodes.JsonNode.Parse(campaignJson)!.AsObject();
            var data = campaign["data"]!.AsObject();
            data["lead_list_map"] = System.Text.Json.Nodes.JsonNode.Parse(putBody)!["lead_list_map"]!.DeepClone();
            return campaign.ToJsonString();
        }

        private const string CampaignWithOneList =
            """{"success":true,"data":{"id":"dialer-9","name":"test dialer","dial_method":"1","agent":[1,2],"lead_list_map":[{"list_id":30,"list_status":1}],"updated_at":"x"}}""";

        [Fact]
        public async Task The_list_is_attached_keeping_the_campaign_s_other_lists_and_sending_nothing_else()
        {
            (SmartfloDialerClient client, ScriptedHandler handler) = BuildWithCampaign(CampaignWithOneList);

            DialerUploadResult result = await client.UploadBatchAsync(Batch(), TestContext.Current.CancellationToken);

            Assert.True(result.Success);
            Assert.Contains("was attached to dialer campaign dialer-9", result.Note);
            var put = handler.Calls.Single(c => c.Method == HttpMethod.Put);
            using JsonDocument doc = JsonDocument.Parse(put.Body);
            // Only the name (which the update needs) and the lead lists: no other setting is sent.
            Assert.Equal(new[] { "lead_list_map", "name" }, doc.RootElement.EnumerateObject().Select(p => p.Name).OrderBy(n => n));
            Assert.Equal("test dialer", doc.RootElement.GetProperty("name").GetString());
            JsonElement map = doc.RootElement.GetProperty("lead_list_map");
            Assert.Equal(2, map.GetArrayLength());
            Assert.Equal(30, map[0].GetProperty("list_id").GetInt32());     // the list already there is kept
            Assert.Equal(41, map[1].GetProperty("list_id").GetInt32());     // ours is added, switched on
            Assert.Equal(1, map[1].GetProperty("list_status").GetInt32());
            // Read before and after the update.
            Assert.Equal(2, handler.Calls.Count(c => c.Method == HttpMethod.Get && c.Path == "/v1/dialer/campaign/dialer-9"));
        }

        [Fact]
        public async Task A_list_already_attached_is_left_alone()
        {
            (SmartfloDialerClient client, ScriptedHandler handler) = BuildWithCampaign(
                """{"data":{"name":"test dialer","lead_list_map":[{"list_id":"41","list_status":"1"}]}}""");

            DialerUploadResult result = await client.UploadBatchAsync(Batch(), TestContext.Current.CancellationToken);

            Assert.Contains("is attached to dialer campaign dialer-9", result.Note);
            Assert.DoesNotContain(handler.Calls, c => c.Method == HttpMethod.Put);
        }

        [Fact]
        public async Task Nothing_is_changed_when_the_campaign_s_current_lists_cannot_be_read()
        {
            // No lead_list_map in the answer: sending only ours could drop lists we cannot see.
            (SmartfloDialerClient client, ScriptedHandler handler) = BuildWithCampaign("""{"data":{"name":"test dialer"}}""");

            DialerUploadResult result = await client.UploadBatchAsync(Batch(), TestContext.Current.CancellationToken);

            Assert.True(result.Success);
            Assert.Contains("could not be read, so nothing was changed", result.Note);
            Assert.Contains("In the Smartflo portal", result.Note);
            Assert.DoesNotContain(handler.Calls, c => c.Method == HttpMethod.Put);
        }

        [Fact]
        public async Task A_campaign_with_three_active_lists_is_not_given_a_fourth()
        {
            (SmartfloDialerClient client, ScriptedHandler handler) = BuildWithCampaign(
                """{"data":{"name":"test dialer","lead_list_map":[{"list_id":1,"list_status":1},{"list_id":2,"list_status":1},{"list_id":3,"list_status":1},{"list_id":4,"list_status":0}]}}""");

            DialerUploadResult result = await client.UploadBatchAsync(Batch(), TestContext.Current.CancellationToken);

            Assert.Contains("maximum is 3", result.Note);
            Assert.DoesNotContain(handler.Calls, c => c.Method == HttpMethod.Put);
        }

        [Fact]
        public async Task If_the_update_changes_other_settings_the_operator_is_told_which()
        {
            // Smartflo does not document whether its PUT keeps the fields it is not sent; here it resets dial_method.
            (SmartfloDialerClient client, _) = BuildWithCampaign(
                CampaignWithOneList,
                afterPut: body => WithMap(CampaignWithOneList, body).Replace("\"dial_method\":\"1\"", "\"dial_method\":null"));

            DialerUploadResult result = await client.UploadBatchAsync(Batch(), TestContext.Current.CancellationToken);

            Assert.True(result.Success);
            Assert.Contains("also changed these campaign settings: dial_method", result.Note);
        }

        [Fact]
        public async Task If_attaching_fails_the_push_still_succeeds_and_the_operator_is_told_to_attach_it_by_hand()
        {
            (SmartfloDialerClient client, _) = BuildWithCampaign(CampaignWithOneList, putStatus: HttpStatusCode.BadRequest);

            DialerUploadResult result = await client.UploadBatchAsync(Batch(), TestContext.Current.CancellationToken);

            Assert.True(result.Success);
            Assert.Contains("would not attach", result.Note);
            Assert.Contains("In the Smartflo portal", result.Note);
        }

        [Fact]
        public async Task With_auto_attach_off_the_campaign_is_not_touched()
        {
            (SmartfloDialerClient client, ScriptedHandler handler) = BuildWithCampaign(CampaignWithOneList, configure: s => s.AutoAttachList = false);

            DialerUploadResult result = await client.UploadBatchAsync(Batch(), TestContext.Current.CancellationToken);

            Assert.Contains("In the Smartflo portal", result.Note);
            Assert.DoesNotContain(handler.Calls, c => c.Path.StartsWith("/v1/dialer/campaign"));
        }

        [Fact]
        public async Task Within_one_push_call_the_list_is_found_and_attached_once_not_for_every_batch()
        {
            (SmartfloDialerClient client, ScriptedHandler handler) = BuildWithCampaign(CampaignWithOneList);

            DialerUploadResult first = await client.UploadBatchAsync(Batch(), TestContext.Current.CancellationToken);
            int listLookups = handler.Calls.Count(c => c.Path == "/v1/broadcast/lists");
            int campaignCalls = handler.Calls.Count(c => c.Path.StartsWith("/v1/dialer/campaign"));

            DialerUploadResult second = await client.UploadBatchAsync(Batch(), TestContext.Current.CancellationToken);
            DialerUploadResult third = await client.UploadBatchAsync(Batch(), TestContext.Current.CancellationToken);

            // Three uploads, but the list was looked up and the campaign checked only for the first.
            Assert.Equal(3, handler.Calls.Count(c => c.Path.StartsWith("/v1/broadcast/leads/")));
            Assert.Equal(listLookups, handler.Calls.Count(c => c.Path == "/v1/broadcast/lists"));
            Assert.Equal(campaignCalls, handler.Calls.Count(c => c.Path.StartsWith("/v1/dialer/campaign")));
            Assert.Equal(first.Note, second.Note);
            Assert.Equal(first.Note, third.Note);
        }

        // ------------------------------------------------------------------ webhook events

        private static readonly SmartfloSettings Defaults = new();

        [Fact]
        public void A_json_hangup_event_is_read_with_the_reference_from_the_lead_fields_object()
        {
            const string body = """
            {"call_id":"c-1","uuid":"u-1","call_status":"answered","answer_stamp":"2026-10-28 10:00:05","start_stamp":"2026-10-28 10:00:00",
             "end_stamp":"2026-10-28 10:02:00","billsec":"115","campaign_id":"dialer-9","campaign_name":"Survey",
             "disposition":"Interested","recording_url":"https://rec.example/1",
             "lead_fields":{"field_0":"9876543211","field_5":"SIDH001"}}
            """;

            SmartfloCallEvent? e = SmartfloWebhookParser.Parse(body, "application/json", Defaults);

            Assert.NotNull(e);
            Assert.Equal("c-1", e!.CallId);
            Assert.Equal("SIDH001", e.ReferenceId);
            Assert.Equal(IvrsCallStatus.Completed, e.Status);
            Assert.True(e.Answered);
            Assert.Equal(115, e.DurationSeconds);
            Assert.Equal("dialer-9", e.CampaignId);
            Assert.Equal("Interested", e.Disposition);
            Assert.Equal(new DateTime(2026, 10, 28, 10, 0, 0, DateTimeKind.Utc), e.StartedOn);
        }

        [Theory]
        [InlineData("""{"call_id":"c","lead_fields":[{"name":"ReferenceId","value":"SIDH002"}]}""")]
        [InlineData("""{"call_id":"c","lead_fields":{"ReferenceId":"SIDH002"}}""")]
        [InlineData("""{"call_id":"c","broadcast_lead_fields":{"field_5":"SIDH002"}}""")]
        [InlineData("""{"call_id":"c","lead_fields":"{\"field_5\":\"SIDH002\"}"}""")]
        [InlineData("""{"call_id":"c","field_5":"SIDH002"}""")]
        public void The_reference_id_is_found_in_the_shapes_Smartflo_may_use(string body)
        {
            Assert.Equal("SIDH002", SmartfloWebhookParser.Parse(body, "application/json", Defaults)?.ReferenceId);
        }

        [Fact]
        public void A_form_encoded_event_is_read_too()
        {
            const string body = "call_id=c-2&call_status=missed&hangup_cause=19&campaign_name=Survey&field_5=SIDH003&billsec=0";

            SmartfloCallEvent? e = SmartfloWebhookParser.Parse(body, "application/x-www-form-urlencoded", Defaults);

            Assert.NotNull(e);
            Assert.Equal("SIDH003", e!.ReferenceId);
            Assert.Equal(IvrsCallStatus.NoAnswer, e.Status);
            Assert.False(e.Answered);
        }

        [Fact]
        public void An_event_without_a_call_id_or_with_an_unreadable_body_is_ignored()
        {
            Assert.Null(SmartfloWebhookParser.Parse("""{"call_status":"answered"}""", "application/json", Defaults));
            Assert.Null(SmartfloWebhookParser.Parse("not json and no equals sign", "text/plain", Defaults));
            Assert.Null(SmartfloWebhookParser.Parse("", "application/json", Defaults));
        }

        [Fact]
        public void A_reference_that_is_absurdly_long_is_not_trusted()
        {
            string body = "{\"call_id\":\"c\",\"field_5\":\"" + new string('X', 500) + "\"}";

            Assert.Null(SmartfloWebhookParser.Parse(body, "application/json", Defaults)?.ReferenceId);
        }

        [Theory]
        [InlineData("answered", null, true, IvrsCallStatus.Completed)]
        [InlineData("missed", "19", false, IvrsCallStatus.NoAnswer)]
        [InlineData("missed", "17", false, IvrsCallStatus.NoAnswer)]
        [InlineData(null, "17", false, IvrsCallStatus.Busy)]
        [InlineData("busy", null, false, IvrsCallStatus.Busy)]
        [InlineData(null, "18 - NO_USER_RESPONSE", false, IvrsCallStatus.NoAnswer)]
        [InlineData(null, "38", false, IvrsCallStatus.Failed)]
        [InlineData("failed", null, false, IvrsCallStatus.Failed)]
        [InlineData(null, null, false, IvrsCallStatus.NoAnswer)]
        public void Outcomes_map_to_the_applications_call_statuses(string? status, string? cause, bool answered, string expected)
        {
            Assert.Equal(expected, SmartfloCallStatus.Map(status, cause, answered));
        }

        [Fact]
        public void A_late_missed_event_cannot_overwrite_a_completed_call()
        {
            Assert.False(SmartfloCallStatus.ShouldReplace(IvrsCallStatus.Completed, IvrsCallStatus.NoAnswer));
            Assert.True(SmartfloCallStatus.ShouldReplace(IvrsCallStatus.Ringing, IvrsCallStatus.Completed));
            Assert.True(SmartfloCallStatus.ShouldReplace(null, IvrsCallStatus.NoAnswer));
            Assert.True(SmartfloCallStatus.ShouldReplace(IvrsCallStatus.NoAnswer, IvrsCallStatus.Completed));
        }

        // The two webhooks the portal offers for dialer calls, with Smartflo's own variable names (bodies as configured,
        // values as Smartflo fills them in). The candidate's number is sent by Smartflo but never read.
        private const string HangupEvent = """
        {"call_id":"1731000000.123","uuid":"ab-12","campaign_id":"603065","campaign_name":"test dialer",
         "broadcast_lead_fields":"{\"field_0\":\"9876543211\",\"field_5\":\"SIDH001\",\"field_8\":\"1153\"}",
         "call_status":"missed","call_connected":"false","start_stamp":"2026-11-11 10:00:00","answer_stamp":"",
         "end_stamp":"2026-11-11 10:00:30","billsec":"0","hangup_cause_code":"17","hangup_cause_key":"USER_BUSY",
         "agent":"$agent","customer_no_with_prefix":"+919876543211"}
        """;

        private const string DispositionEvent = """
        {"call_id":"1731000000.123","campaign_id":"603065","campaign_name":"test dialer",
         "lead_fields":{"field_5":"SIDH001","field_8":1153},"disposition":"Wrong Number","sub_disposition":"$sub_disposition",
         "agent":"852057","call_status":"answered"}
        """;

        [Fact]
        public void A_hangup_event_reads_the_hangup_cause_code_the_reference_and_the_SIDH_campaign()
        {
            SmartfloCallEvent? e = SmartfloWebhookParser.Parse(HangupEvent, "application/json", Defaults);

            Assert.NotNull(e);
            Assert.Equal("SIDH001", e!.ReferenceId);
            Assert.Equal(1153, e.SidhCampaignId);
            Assert.Equal("603065", e.CampaignId);
            Assert.Equal("17", e.HangupCause);
            Assert.True(e.HasOutcome);
            Assert.False(e.Answered);
            Assert.Null(e.Disposition);
            // An unfilled template variable is not a value.
            Assert.Null(e.Agent);
        }

        [Fact]
        public void A_disposition_event_reads_the_disposition_and_agent_and_ignores_unfilled_variables()
        {
            SmartfloCallEvent? e = SmartfloWebhookParser.Parse(DispositionEvent, "application/json", Defaults);

            Assert.NotNull(e);
            Assert.Equal("SIDH001", e!.ReferenceId);
            Assert.Equal(1153, e.SidhCampaignId);
            Assert.Equal("Wrong Number", e.Disposition);
            Assert.Null(e.SubDisposition);
            Assert.Equal("852057", e.Agent);
        }

        [Fact]
        public void A_disposition_event_without_any_outcome_says_so_so_it_cannot_overwrite_the_hangup()
        {
            const string body = """{"call_id":"c-9","lead_fields":{"field_5":"SIDH001"},"disposition":"Wrong Number"}""";

            SmartfloCallEvent? e = SmartfloWebhookParser.Parse(body, "application/json", Defaults);

            Assert.NotNull(e);
            Assert.False(e!.HasOutcome);
        }

        [Theory]
        [InlineData("""{"call_id":"c","field_8":"abc","field_5":"R"}""")]
        [InlineData("""{"call_id":"c","field_8":"-4","field_5":"R"}""")]
        [InlineData("""{"call_id":"c","field_5":"R"}""")]
        public void A_missing_or_unusable_SIDH_campaign_number_is_left_empty(string body)
        {
            Assert.Null(SmartfloWebhookParser.Parse(body, "application/json", Defaults)?.SidhCampaignId);
        }

        [Theory]
        [InlineData("1", IvrsCallStatus.Failed)]
        [InlineData("28", IvrsCallStatus.Failed)]
        [InlineData("22", IvrsCallStatus.Failed)]
        [InlineData("USER_BUSY", IvrsCallStatus.Busy)]
        [InlineData("NO_ANSWER", IvrsCallStatus.NoAnswer)]
        public void Network_reasons_for_an_unreachable_number_are_recorded_as_failed_calls(string cause, string expected)
        {
            Assert.Equal(expected, SmartfloCallStatus.Map(null, cause, answered: false));
        }

        [Fact]
        public void The_dispositions_set_up_in_the_portal_are_the_defaults()
        {
            var s = new SmartfloSettings();

            Assert.Equal(DispositionMeaning.WrongNumber, Classify(s, "Wrong Number"));
            Assert.Equal(DispositionMeaning.WrongNumber, Classify(s, "WNu"));
            Assert.Equal(DispositionMeaning.InvalidNumber, Classify(s, "Invalid Num"));
            Assert.Equal(DispositionMeaning.InvalidNumber, Classify(s, "INNUM"));
            Assert.Equal(DispositionMeaning.NumberWorks, Classify(s, "Answered"));
            Assert.Equal(DispositionMeaning.NumberWorks, Classify(s, "INTRESTED"));
            Assert.Equal(DispositionMeaning.NumberWorks, Classify(s, "Call Back Later"));
            // Not Reachable can be a phone that is switched off: recorded, but it says nothing about the number.
            Assert.Equal(DispositionMeaning.None, Classify(s, "Not Reachable"));
            Assert.Equal(DispositionMeaning.None, Classify(s, "NRN"));
            Assert.Equal(DispositionMeaning.None, Classify(s, null));
        }

        [Theory]
        [InlineData("wrong number")]
        [InlineData("  WRONG NUMBER  ")]
        [InlineData("wnu")]
        public void Dispositions_match_whatever_the_case_and_spacing(string value)
        {
            Assert.Equal(DispositionMeaning.WrongNumber, Classify(new SmartfloSettings(), value));
        }

        [Fact]
        public void A_value_listed_both_as_wrong_and_as_working_errs_on_the_side_of_not_contacting_a_stranger()
        {
            Assert.Equal(DispositionMeaning.WrongNumber,
                DispositionRules.Classify("Odd", new[] { "Odd" }, Array.Empty<string>(), new[] { "Odd" }));
        }

        private static DispositionMeaning Classify(SmartfloSettings s, string? value) =>
            DispositionRules.Classify(value, s.WrongNumberDispositions, s.InvalidNumberDispositions, s.NumberWorksDispositions);

        // ------------------------------------------------------------------ wiring

        [Fact]
        public void The_webhook_is_anonymous_but_listed_as_exempt_from_the_role_table_and_has_a_secret_to_check()
        {
            Assert.Contains("SmartfloWebhook", RoleAccessConvention.Exempt);
            Assert.Contains(typeof(SmartfloWebhookController).GetConstructors().Single().GetParameters(),
                p => p.ParameterType == typeof(IOptions<SmartfloSettings>));
            Assert.True(typeof(ISmartfloCallEventService).IsAssignableFrom(typeof(SmartfloCallEventService)));
            Assert.Null(new SmartfloSettings().WebhookSecret);
        }

        [Fact]
        public void The_shipped_settings_carry_no_Smartflo_credentials()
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

            JsonElement smartflo = doc.RootElement.GetProperty("Smartflo");
            foreach (string secret in new[] { "ApiToken", "Email", "Password", "WebhookSecret" })
            {
                Assert.False(smartflo.TryGetProperty(secret, out _), $"{secret} must not be in appsettings.json");
            }
        }
    }
}
