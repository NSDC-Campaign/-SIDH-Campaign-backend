using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;
using SIDH_Api.Controllers;
using SIDH_Api.DTOs.Webhooks;
using SIDH_Api.Helpers;
using SIDH_Api.Interfaces;
using SIDH_Api.Services;
using SIDH_Api.Services.Providers.WhatsApp;
using Xunit;

namespace SIDH_Api.Tests
{
    /// <summary>
    /// The Tata Tele Omni WhatsApp provider, its webhook parser and controller, tested against a scripted stand-in for
    /// Tata (no account or approved template was available when this was written). Shapes follow Tata's published
    /// OpenAPI file (POST /whatsapp-cloud/messages, GET /templates/template, and the Callbacks and Messages webhooks).
    /// </summary>
    public class TataWhatsAppTests
    {
        private sealed class ScriptedHandler : HttpMessageHandler
        {
            public readonly List<(HttpMethod Method, string PathAndQuery, string Body, string? Authorization)> Calls = new();
            private readonly Func<HttpRequestMessage, HttpResponseMessage> _respond;

            public ScriptedHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) => _respond = respond;

            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                string body = request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken);
                string? auth = request.Headers.TryGetValues("Authorization", out IEnumerable<string>? values) ? values.Single() : null;
                Calls.Add((request.Method, request.RequestUri!.PathAndQuery, body, auth));
                return _respond(request);
            }
        }

        private sealed class Factory : IHttpClientFactory
        {
            private readonly HttpMessageHandler _handler;
            public Factory(HttpMessageHandler handler) => _handler = handler;
            public HttpClient CreateClient(string name) => new(_handler, disposeHandler: false);
        }

        private static HttpResponseMessage Json(string json, HttpStatusCode status = HttpStatusCode.OK) =>
            new(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

        private static string Error(int status, string error, string code, string description) =>
            $$"""{"status":"ERROR","status_code":{{status}},"error":"{{error}}","error_code":"{{code}}","description":"{{description}}"}""";

        private static (TataWhatsAppProvider Provider, ScriptedHandler Handler) Build(
            Func<HttpRequestMessage, HttpResponseMessage> respond, Action<TataWhatsAppSettings>? configure = null)
        {
            var handler = new ScriptedHandler(respond);
            var settings = new TataWhatsAppSettings
            {
                ApiKey = "test-token",
                BaseUrl = "https://tata.test",
                DefaultTemplateName = "pct_survey",
                BodyParameters = new[] { "{{CandidateName}}" },
            };
            configure?.Invoke(settings);
            var provider = new TataWhatsAppProvider(
                Options.Create(settings), new Factory(handler), new TemplateRenderer(), NullLogger<TataWhatsAppProvider>.Instance);
            return (provider, handler);
        }

        private static WhatsAppProviderMessage Message(
            IReadOnlyList<string>? parameters = null, string? formLinkCode = "CODE123", string language = "hi",
            bool withVariables = true) => new()
        {
            MobileNumber = "98765 43210",
            TemplateName = "pct_survey",
            LanguageCode = language,
            Parameters = parameters ?? Array.Empty<string>(),
            ReferenceId = "SIDH001",
            FormLinkCode = formLinkCode,
            CallbackData = "wl:42:1764762000",
            Variables = withVariables
                ? new Dictionary<string, string?> { [TemplateVariables.CandidateName] = "Asha  Devi\nK" }
                : null,
        };

        // ------------------------------------------------------------------ sending

        [Fact]
        public async Task Send_posts_the_template_with_body_values_link_button_language_and_tracking_value()
        {
            var (provider, handler) = Build(_ => Json("""{"id":"bf07a16a-79ed"}"""),
                s => s.LanguageCodes["hi"] = "hi_IN");

            WhatsAppProviderResult result = await provider.SendAsync(Message(), null, TestContext.Current.CancellationToken);

            Assert.True(result.Success);
            Assert.Equal("bf07a16a-79ed", result.ProviderMessageId);
            Assert.Equal(WhatsAppStatus.Sent, result.Status);

            var call = Assert.Single(handler.Calls);
            Assert.Equal(HttpMethod.Post, call.Method);
            Assert.Equal("/whatsapp-cloud/messages", call.PathAndQuery);
            Assert.Equal("test-token", call.Authorization);

            using JsonDocument doc = JsonDocument.Parse(call.Body);
            JsonElement root = doc.RootElement;
            Assert.Equal("+919876543210", root.GetProperty("to").GetString());
            Assert.Equal("template", root.GetProperty("type").GetString());
            Assert.Equal("SIDH", root.GetProperty("source").GetString());
            Assert.Equal("wl:42:1764762000", root.GetProperty("metaData").GetProperty("custom_callback_data").GetString());

            JsonElement template = root.GetProperty("template");
            Assert.Equal("pct_survey", template.GetProperty("name").GetString());
            Assert.Equal("hi_IN", template.GetProperty("language").GetProperty("code").GetString());

            JsonElement[] components = template.GetProperty("components").EnumerateArray().ToArray();
            Assert.Equal(2, components.Length);
            Assert.Equal("body", components[0].GetProperty("type").GetString());
            // Line breaks and double spaces are not allowed in a WhatsApp value, so they become single spaces.
            Assert.Equal("Asha Devi K", components[0].GetProperty("parameters")[0].GetProperty("text").GetString());
            Assert.Equal("button", components[1].GetProperty("type").GetString());
            Assert.Equal("URL", components[1].GetProperty("sub_type").GetString());
            Assert.Equal(0, components[1].GetProperty("index").GetInt32());
            Assert.Equal("CODE123", components[1].GetProperty("parameters")[0].GetProperty("text").GetString());
        }

        [Fact]
        public async Task Send_uses_the_callers_values_when_given()
        {
            var (provider, handler) = Build(_ => Json("""{"id":"x"}"""));

            await provider.SendAsync(Message(parameters: new[] { "One", "" }), null, TestContext.Current.CancellationToken);

            using JsonDocument doc = JsonDocument.Parse(handler.Calls[0].Body);
            JsonElement values = doc.RootElement.GetProperty("template").GetProperty("components")[0].GetProperty("parameters");
            Assert.Equal("One", values[0].GetProperty("text").GetString());
            Assert.Equal("-", values[1].GetProperty("text").GetString()); // WhatsApp refuses an empty value
        }

        [Fact]
        public async Task Send_without_body_values_or_link_button_sends_empty_components()
        {
            var (provider, handler) = Build(_ => Json("""{"id":"x"}"""), s =>
            {
                s.BodyParameters = Array.Empty<string>();
                s.UrlButtonIndex = null;
            });

            WhatsAppProviderResult result = await provider.SendAsync(Message(formLinkCode: null), null, TestContext.Current.CancellationToken);

            Assert.True(result.Success);
            using JsonDocument doc = JsonDocument.Parse(handler.Calls[0].Body);
            Assert.Equal(0, doc.RootElement.GetProperty("template").GetProperty("components").GetArrayLength());
        }

        [Fact]
        public async Task Send_stops_without_a_token_and_calls_nothing()
        {
            var (provider, handler) = Build(_ => Json("{}"), s => s.ApiKey = " ");

            WhatsAppProviderResult result = await provider.SendAsync(Message(), null, TestContext.Current.CancellationToken);

            Assert.False(result.Success);
            Assert.True(result.StopSending);
            Assert.Contains("TataWhatsApp__ApiKey", result.ErrorMessage);
            Assert.Empty(handler.Calls);
        }

        [Fact]
        public async Task Send_rejects_one_message_without_a_form_link_or_without_the_candidates_details()
        {
            var (provider, handler) = Build(_ => Json("""{"id":"x"}"""));

            WhatsAppProviderResult noLink = await provider.SendAsync(Message(formLinkCode: null), null, TestContext.Current.CancellationToken);
            WhatsAppProviderResult noDetails = await provider.SendAsync(Message(withVariables: false), null, TestContext.Current.CancellationToken);

            Assert.False(noLink.Success);
            Assert.False(noLink.StopSending);
            Assert.False(noDetails.Success);
            Assert.False(noDetails.StopSending);
            Assert.Empty(handler.Calls);
        }

        [Theory]
        [InlineData(401, "UNAUTHORIZED", "AUTH_FAILED", true)]
        [InlineData(429, "TOO_MANY_REQUESTS", "RATE", true)]
        [InlineData(400, "BAD_REQUEST", "TEMPLATE_NOT_FOUND", true)]
        [InlineData(400, "BAD_REQUEST", "CREDIT_LIMIT_EXCEEDED", true)]
        [InlineData(400, "BAD_REQUEST", "INVALID_PHONE_NUMBER", false)]
        [InlineData(500, "SERVER_ERROR", "SEND_FAILED", false)]
        public async Task Send_errors_stop_the_run_only_for_token_account_template_or_rate_problems(
            int status, string error, string code, bool stops)
        {
            var (provider, _) = Build(_ => Json(Error(status, error, code, "details here"), (HttpStatusCode)status));

            WhatsAppProviderResult result = await provider.SendAsync(Message(), null, TestContext.Current.CancellationToken);

            Assert.False(result.Success);
            Assert.Equal(WhatsAppStatus.Failed, result.Status);
            Assert.Equal(stops, result.StopSending);
            Assert.False(string.IsNullOrWhiteSpace(result.ErrorMessage));
        }

        [Fact]
        public async Task Send_treats_an_error_body_on_200_as_an_error()
        {
            var (provider, _) = Build(_ => Json(Error(401, "UNAUTHORIZED", "AUTH_FAILED", "JWT - Auth-Token not valid")));

            WhatsAppProviderResult result = await provider.SendAsync(Message(), null, TestContext.Current.CancellationToken);

            Assert.False(result.Success);
            Assert.True(result.StopSending);
            Assert.Contains("access token", result.ErrorMessage);
        }

        [Fact]
        public void ReadError_reads_both_tata_error_shapes()
        {
            Assert.Equal(("AUTH_FAILED", "JWT - Auth-Token not valid"),
                TataWhatsAppProvider.ReadError(Error(401, "UNAUTHORIZED", "AUTH_FAILED", "JWT - Auth-Token not valid")));
            Assert.Equal(("TEMPLATE_NOT_FOUND", "a; b"),
                TataWhatsAppProvider.ReadError("""{"status":"error","error":{"code":"TEMPLATE_NOT_FOUND","message":["a","b"]}}"""));
            Assert.Equal((null, null), TataWhatsAppProvider.ReadError("""{"id":"x"}"""));
            Assert.Equal((null, null), TataWhatsAppProvider.ReadError("not json"));
        }

        // ------------------------------------------------------------------ template check

        [Theory]
        [InlineData("""{"templateFound":true,"data":{"name":"pct_survey","language":"hi","status":"APPROVED"}}""", WhatsAppTemplateCheckOutcome.Approved)]
        [InlineData("""{"templateFound":true,"data":{"status":"PENDING"}}""", WhatsAppTemplateCheckOutcome.NotApproved)]
        [InlineData("""{"templateFound":false}""", WhatsAppTemplateCheckOutcome.NotApproved)]
        public async Task CheckTemplate_reads_the_status(string body, WhatsAppTemplateCheckOutcome expected)
        {
            var (provider, handler) = Build(_ => Json(body));

            WhatsAppTemplateCheck check = await provider.CheckTemplateAsync("pct_survey", "hi", null, TestContext.Current.CancellationToken);

            Assert.Equal(expected, check.Outcome);
            Assert.Equal("/templates/template?name=pct_survey&language=hi", handler.Calls.Single().PathAndQuery);
            Assert.Equal(HttpMethod.Get, handler.Calls[0].Method);
        }

        [Fact]
        public async Task CheckTemplate_halts_on_a_refused_token_and_skips_when_turned_off()
        {
            var (refused, _) = Build(_ => Json(Error(401, "UNAUTHORIZED", "AUTH_FAILED", "bad"), HttpStatusCode.Unauthorized));
            var (off, offHandler) = Build(_ => Json("{}"), s => s.CheckTemplateBeforeRun = false);

            Assert.Equal(WhatsAppTemplateCheckOutcome.Halt, (await refused.CheckTemplateAsync("t", "en", null, TestContext.Current.CancellationToken)).Outcome);
            Assert.Equal(WhatsAppTemplateCheckOutcome.NotChecked, (await off.CheckTemplateAsync("t", "en", null, TestContext.Current.CancellationToken)).Outcome);
            Assert.Empty(offHandler.Calls);
        }

        [Fact]
        public async Task GetTemplates_reports_the_configured_template_or_nothing()
        {
            var (configured, _) = Build(_ => Json("{}"));
            var (empty, _) = Build(_ => Json("{}"), s => s.DefaultTemplateName = "");

            WhatsAppTemplateInfo only = Assert.Single(await configured.GetTemplatesAsync(null, TestContext.Current.CancellationToken));
            Assert.Equal("pct_survey", only.Name);
            Assert.Equal(1, only.ParameterCount);
            Assert.Empty(await empty.GetTemplatesAsync(null, TestContext.Current.CancellationToken));
        }

        // ------------------------------------------------------------------ tracking value

        [Fact]
        public void CallbackData_round_trips_and_rejects_other_values()
        {
            DateTime attempt = new(2026, 12, 3, 10, 0, 0, DateTimeKind.Utc);
            string value = WhatsAppCallbackData.Format(42, attempt);

            Assert.True(WhatsAppCallbackData.TryParse(value, out long id, out long stamp));
            Assert.Equal(42, id);
            Assert.Equal(WhatsAppCallbackData.ToUnixSeconds(attempt), stamp);

            Assert.False(WhatsAppCallbackData.TryParse(null, out _, out _));
            Assert.False(WhatsAppCallbackData.TryParse("<optional_value>", out _, out _));
            Assert.False(WhatsAppCallbackData.TryParse("wl:abc:1", out _, out _));
            Assert.False(WhatsAppCallbackData.TryParse("wl:0:1", out _, out _));
        }

        // ------------------------------------------------------------------ webhook parsing

        private const string Delivered = """
            {"contacts":[{"wa_id":"919999999999"}],
             "statuses":[{"id":"wamid.A","status":"delivered","timestamp":"1729148524","recipient_id":"919999999999",
                          "custom_callback_data":"wl:42:1764762000"}],
             "businessPhoneNumber":"+15551305682","id":"3d1bb5cc"}
            """;

        [Fact]
        public void ParseStatuses_maps_delivered_read_and_failed_by_our_tracking_value()
        {
            string read = Delivered.Replace("\"delivered\"", "\"read\"");
            string failed = """
                {"statuses":[{"id":"wamid.A","status":"failed","timestamp":1729149126,"custom_callback_data":"wl:7:100",
                  "errors":[{"code":131026,"title":"Long Graph text","message":"Message undeliverable","error_data":{"details":"Message Undeliverable."}}]}]}
                """;

            DeliveryReportUpdate d = Assert.Single(TataWhatsAppWebhookParser.ParseStatuses(Delivered, out int u1));
            DeliveryReportUpdate r = Assert.Single(TataWhatsAppWebhookParser.ParseStatuses(read, out _));
            DeliveryReportUpdate f = Assert.Single(TataWhatsAppWebhookParser.ParseStatuses(failed, out _));

            Assert.Equal(0, u1);
            Assert.Equal(42, d.LogId);
            Assert.Equal(1764762000, d.AttemptStamp);
            Assert.Equal(WhatsAppStatus.Delivered, d.Status);
            Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1729148524).UtcDateTime, d.DeliveredDate);

            Assert.Equal(WhatsAppStatus.Read, r.Status);
            Assert.NotNull(r.ReadDate);

            Assert.Equal(WhatsAppStatus.Failed, f.Status);
            Assert.Equal(7, f.LogId);
            Assert.Equal("Tata Tele: Message undeliverable (code 131026)", f.ErrorMessage);
        }

        [Fact]
        public void ParseStatuses_skips_statuses_without_our_tracking_value_and_bad_bodies()
        {
            string foreign = Delivered.Replace("wl:42:1764762000", "<optional_value>");

            Assert.Empty(TataWhatsAppWebhookParser.ParseStatuses(foreign, out int unmatched));
            Assert.Equal(1, unmatched);
            Assert.Empty(TataWhatsAppWebhookParser.ParseStatuses("not json", out _));
            Assert.Empty(TataWhatsAppWebhookParser.ParseStatuses("""{"messages":{"type":"text"}}""", out _));
            Assert.Equal(2, TataWhatsAppWebhookParser.ParseStatuses($"[{Delivered},{Delivered}]", out _).Count);
        }

        [Fact]
        public void ParseReplies_reads_text_buttons_context_and_number()
        {
            const string text = """{"messages":{"from":"919876543210","id":"wamid.B","type":"text","text":{"body":"Stop"}}}""";
            const string button = """
                {"messages":{"from":"919876543210","type":"button","context":{"id":"ae9515b6","wamid":"wamid.C"},
                 "button":{"text":"Stop messages","payload":"STOP"}}}
                """;

            WhatsAppInboundReply t = Assert.Single(TataWhatsAppWebhookParser.ParseReplies(text));
            WhatsAppInboundReply b = Assert.Single(TataWhatsAppWebhookParser.ParseReplies(button));

            Assert.Equal("919876543210", t.FromNumber);
            Assert.Null(t.ContextMessageId);
            Assert.Equal(new[] { "Stop" }, t.Texts);
            Assert.Equal("ae9515b6", b.ContextMessageId);
            Assert.Equal(new[] { "Stop messages", "STOP" }, b.Texts);
        }

        [Theory]
        [InlineData("STOP", true)]
        [InlineData(" stop. ", true)]
        [InlineData("Stop!!", true)]
        [InlineData("stop   all", true)]
        [InlineData("Opt-out", true)]
        [InlineData("please don't stop", false)]
        [InlineData("STOPPED", false)]
        [InlineData("", false)]
        public void IsOptOut_matches_the_whole_reply_only(string reply, bool expected)
        {
            Assert.Equal(expected, TataWhatsAppWebhookParser.IsOptOut(reply, new TataWhatsAppSettings().OptOutKeywords));
        }

        [Fact]
        public void IsOptOut_handles_keywords_in_other_scripts()
        {
            Assert.True(TataWhatsAppWebhookParser.IsOptOut("बंद करें।", new[] { "बंद करें" }));
        }

        // ------------------------------------------------------------------ webhook controller

        private static (TataWhatsAppWebhookController Controller, IWhatsAppService Service) Controller(
            string body, string? secret = "s3cret", string? header = null, string? queryToken = null)
        {
            var service = Substitute.For<IWhatsAppService>();
            service.ApplyDeliveryReportsAsync(Arg.Any<IReadOnlyList<DeliveryReportUpdate>>(), Arg.Any<CancellationToken>())
                .Returns(ci => ci.Arg<IReadOnlyList<DeliveryReportUpdate>>().Count);
            service.ApplyOptOutRepliesAsync(Arg.Any<IReadOnlyList<WhatsAppInboundReply>>(), Arg.Any<CancellationToken>())
                .Returns(ci => ci.Arg<IReadOnlyList<WhatsAppInboundReply>>().Count);

            var context = new DefaultHttpContext();
            context.Request.Body = new MemoryStream(Encoding.UTF8.GetBytes(body));
            if (header is not null)
            {
                context.Request.Headers["X-Webhook-Token"] = header;
            }

            if (queryToken is not null)
            {
                context.Request.QueryString = new QueryString("?token=" + Uri.EscapeDataString(queryToken));
            }

            var controller = new TataWhatsAppWebhookController(
                service, Options.Create(new TataWhatsAppSettings { WebhookSecret = secret }),
                NullLogger<TataWhatsAppWebhookController>.Instance)
            {
                ControllerContext = new ControllerContext { HttpContext = context },
            };
            return (controller, service);
        }

        [Theory]
        [InlineData(null, "s3cret")]   // no secret configured: refused whatever is presented
        [InlineData("s3cret", null)]   // nothing presented
        [InlineData("s3cret", "wrong")]
        public async Task Webhook_refuses_without_the_right_secret(string? secret, string? header)
        {
            var (controller, service) = Controller(Delivered, secret, header);

            IActionResult result = await controller.Receive(CancellationToken.None);

            Assert.IsType<UnauthorizedResult>(result);
            await service.DidNotReceiveWithAnyArgs().ApplyDeliveryReportsAsync(default!, TestContext.Current.CancellationToken);
        }

        [Fact]
        public async Task Webhook_applies_statuses_with_the_header_or_the_url_token()
        {
            var (byHeader, s1) = Controller(Delivered, header: "s3cret");
            var (byQuery, s2) = Controller(Delivered, queryToken: "s3cret");

            Assert.IsType<OkObjectResult>(await byHeader.Receive(CancellationToken.None));
            Assert.IsType<OkObjectResult>(await byQuery.Receive(CancellationToken.None));
            await s1.Received(1).ApplyDeliveryReportsAsync(
                Arg.Is<IReadOnlyList<DeliveryReportUpdate>>(u => u.Count == 1 && u[0].LogId == 42), Arg.Any<CancellationToken>());
            await s2.Received(1).ApplyDeliveryReportsAsync(Arg.Any<IReadOnlyList<DeliveryReportUpdate>>(), Arg.Any<CancellationToken>());
        }

        [Fact]
        public async Task Webhook_opts_out_only_on_a_stop_reply()
        {
            var (stop, stopService) = Controller(
                """{"messages":{"from":"919876543210","type":"text","text":{"body":"STOP"}}}""", header: "s3cret");
            var (hello, helloService) = Controller(
                """{"messages":{"from":"919876543210","type":"text","text":{"body":"Hello, when is the form due?"}}}""", header: "s3cret");

            await stop.Receive(CancellationToken.None);
            await hello.Receive(CancellationToken.None);

            await stopService.Received(1).ApplyOptOutRepliesAsync(
                Arg.Is<IReadOnlyList<WhatsAppInboundReply>>(r => r.Count == 1 && r[0].FromNumber == "919876543210"),
                Arg.Any<CancellationToken>());
            await helloService.DidNotReceiveWithAnyArgs().ApplyOptOutRepliesAsync(default!, TestContext.Current.CancellationToken);
        }
    }
}
