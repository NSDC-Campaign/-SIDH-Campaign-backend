using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using SIDH_Api.Helpers;
using SIDH_Api.Services;
using SIDH_Api.Services.Providers.Sms;
using Xunit;

namespace SIDH_Api.Tests
{
    /// <summary>
    /// The Tata Tele Omni SMS provider and its delivery webhook, tested against a scripted stand-in for Tata (no account
    /// or template was available when this was written). Request and response shapes follow Tata's published OpenAPI
    /// file for the SMS API (POST /public/sms/messages and the SMS callbacks).
    /// </summary>
    public class TataSmsTests
    {
        private sealed class ScriptedHandler : HttpMessageHandler
        {
            public readonly List<(HttpMethod Method, string Path, string Body, string? Scheme, string? Key)> Calls = new();
            private readonly Func<string, HttpResponseMessage> _respond;

            public ScriptedHandler(Func<string, HttpResponseMessage> respond) => _respond = respond;

            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                string body = request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken);
                Calls.Add((request.Method, request.RequestUri!.AbsolutePath, body,
                    request.Headers.Authorization?.Scheme, request.Headers.Authorization?.Parameter));
                return _respond(body);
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

        private static string Error(string code, string message) =>
            $$"""{"status":"error","error":{"code":"{{code}}","message":"{{message}}"},"traceId":"t-1"}""";

        private static (TataSmsProvider Provider, ScriptedHandler Handler) Build(
            Func<string, HttpResponseMessage> respond, string? apiKey = "test-key")
        {
            var handler = new ScriptedHandler(respond);
            var settings = new TataSmsSettings { ApiKey = apiKey, BaseUrl = "https://tata.test" };
            return (new TataSmsProvider(Options.Create(settings), new Factory(handler), NullLogger<TataSmsProvider>.Instance), handler);
        }

        private static SmsProviderMessage Message(
            string? templateName = "pct_survey_en", IReadOnlyList<string>? values = null, string number = "98765 43210") => new()
        {
            MobileNumber = number,
            Message = "rendered text, never sent to Tata",
            ReferenceId = "SIDH001",
            ProviderTemplateName = templateName,
            TemplateValues = values ?? new[] { "Asha", "https://spa.test/form/tok1" },
            Language = "hi",
        };

        // ------------------------------------------------------------------ sending

        [Fact]
        public async Task Send_posts_the_template_by_name_with_values_in_order()
        {
            var (provider, handler) = Build(_ => Json("""{"id":"8d2f6c1a-4b3e"}"""));

            SmsProviderResult result = await provider.SendAsync(Message(), null, TestContext.Current.CancellationToken);

            Assert.True(result.Success);
            Assert.Equal("8d2f6c1a-4b3e", result.ProviderMessageId);
            Assert.Equal(SmsStatus.Sent, result.Status);

            var call = Assert.Single(handler.Calls);
            Assert.Equal(HttpMethod.Post, call.Method);
            Assert.Equal("/public/sms/messages", call.Path);
            Assert.Equal("Bearer", call.Scheme);
            Assert.Equal("test-key", call.Key);

            using JsonDocument doc = JsonDocument.Parse(call.Body);
            JsonElement root = doc.RootElement;
            Assert.Equal("+919876543210", root.GetProperty("to").GetString());
            Assert.Equal("pct_survey_en", root.GetProperty("template").GetProperty("name").GetString());
            Assert.Equal(new[] { "Asha", "https://spa.test/form/tok1" },
                root.GetProperty("template").GetProperty("variables").EnumerateArray().Select(v => v.GetString()).ToArray());
            Assert.Equal("SIDH", root.GetProperty("source").GetString());
            Assert.False(root.TryGetProperty("message", out _));   // the rendered text never leaves
        }

        [Fact]
        public async Task A_template_without_variables_sends_no_variables_field()
        {
            var (provider, handler) = Build(_ => Json("""{"id":"m-2"}"""));

            SmsProviderResult result = await provider.SendAsync(Message(values: Array.Empty<string>()), null, TestContext.Current.CancellationToken);

            Assert.True(result.Success);
            using JsonDocument doc = JsonDocument.Parse(Assert.Single(handler.Calls).Body);
            Assert.False(doc.RootElement.GetProperty("template").TryGetProperty("variables", out _));
        }

        [Fact]
        public async Task No_api_key_stops_sending_without_calling_Tata()
        {
            var (provider, handler) = Build(_ => Json("{}"), apiKey: null);

            SmsProviderResult result = await provider.SendAsync(Message(), null, TestContext.Current.CancellationToken);

            Assert.False(result.Success);
            Assert.True(result.StopSending);
            Assert.Contains("TataSms__ApiKey", result.ErrorMessage);
            Assert.Empty(handler.Calls);
        }

        [Fact]
        public async Task Free_text_without_a_campaign_template_stops_sending()
        {
            var (provider, handler) = Build(_ => Json("{}"));
            var message = new SmsProviderMessage { MobileNumber = "9876543210", Message = "hello" };

            SmsProviderResult result = await provider.SendAsync(message, null, TestContext.Current.CancellationToken);

            Assert.True(result.StopSending);
            Assert.Empty(handler.Calls);
        }

        [Fact]
        public async Task A_language_without_a_Tata_template_name_stops_sending_and_names_the_language()
        {
            var (provider, handler) = Build(_ => Json("{}"));

            SmsProviderResult result = await provider.SendAsync(Message(templateName: "  "), null, TestContext.Current.CancellationToken);

            Assert.True(result.StopSending);
            Assert.Contains("'hi'", result.ErrorMessage);
            Assert.Empty(handler.Calls);
        }

        [Fact]
        public async Task A_value_over_200_characters_fails_only_that_message()
        {
            var (provider, handler) = Build(_ => Json("{}"));

            SmsProviderResult result = await provider.SendAsync(Message(values: new[] { new string('a', 201) }), null, TestContext.Current.CancellationToken);

            Assert.False(result.Success);
            Assert.False(result.StopSending);
            Assert.Empty(handler.Calls);
        }

        [Theory]
        [InlineData(HttpStatusCode.UnprocessableEntity, "TEMPLATE_NOT_ACTIVE", true, "is not active")]
        [InlineData(HttpStatusCode.UnprocessableEntity, "CREDIT_LIMIT_EXCEEDED", true, "credit limit")]
        [InlineData(HttpStatusCode.UnprocessableEntity, "VARIABLES_MISMATCH", true, "2 value(s)")]
        [InlineData(HttpStatusCode.Unauthorized, "UNAUTHORIZED", true, "API key")]
        [InlineData(HttpStatusCode.Forbidden, "BOT_VALIDITY_EXPIRED", true, "cannot send")]
        [InlineData(HttpStatusCode.NotFound, "TEMPLATE_NOT_FOUND", true, "no SMS template named 'pct_survey_en'")]
        [InlineData(HttpStatusCode.BadRequest, "SMS_NOT_ENABLED", true, "not enabled")]
        [InlineData(HttpStatusCode.BadRequest, "INVALID_PHONE_NUMBER", false, "Invalid phone number")]
        [InlineData(HttpStatusCode.InternalServerError, "SEND_SMS_FAILED", false, "can be retried")]
        public async Task Tata_errors_are_described_and_only_account_or_template_errors_stop_sending(
            HttpStatusCode status, string code, bool stops, string expected)
        {
            var (provider, _) = Build(_ => Json(Error(code, "from Tata"), status));

            SmsProviderResult result = await provider.SendAsync(Message(), null, TestContext.Current.CancellationToken);

            Assert.False(result.Success);
            Assert.Equal(SmsStatus.Failed, result.Status);
            Assert.Equal(stops, result.StopSending);
            Assert.Contains(expected, result.ErrorMessage);
        }

        [Fact]
        public void A_list_of_validation_messages_is_joined()
        {
            (string? code, string? message, string? trace) = TataSmsProvider.ReadError(
                """{"status":"error","error":{"code":"BAD_REQUEST","message":["to must be a string","template must be an object"]},"traceId":"x"}""");

            Assert.Equal("BAD_REQUEST", code);
            Assert.Equal("to must be a string; template must be an object", message);
            Assert.Equal("x", trace);
        }

        [Fact]
        public async Task A_success_without_an_id_is_a_failure()
        {
            var (provider, _) = Build(_ => Json("{}"));

            SmsProviderResult result = await provider.SendAsync(Message(), null, TestContext.Current.CancellationToken);

            Assert.False(result.Success);
            Assert.False(result.StopSending);
        }

        [Theory]
        [InlineData("9876543210", "+919876543210")]
        [InlineData("09876543210", "+919876543210")]
        [InlineData("919876543210", "+919876543210")]
        [InlineData("+91 98765-43210", "+919876543210")]
        [InlineData("+1 415 555 0100", "+14155550100")]
        [InlineData("12345", null)]
        [InlineData("", null)]
        public void Numbers_are_sent_with_the_country_code(string input, string? expected) =>
            Assert.Equal(expected, TataSmsProvider.ToInternational(input, "91"));

        [Fact]
        public async Task Templates_cannot_be_registered_through_the_API()
        {
            var (provider, _) = Build(_ => Json("{}"));

            SmsProviderTemplateResult result = await provider.CreateTemplateAsync(new SmsProviderTemplateDraft { Name = "x", Content = "y" }, null, TestContext.Current.CancellationToken);

            Assert.False(result.Success);
            Assert.Contains("Template Manager", result.ErrorMessage);
        }

        // ------------------------------------------------------------------ variable order

        [Fact]
        public void Variables_are_listed_in_the_order_they_appear_repeats_included()
        {
            IReadOnlyList<string> names = TemplateRenderer.VariablesInOrder(
                "Dear {{CandidateName}}, fill {{ FormLink }} by today. Ref {{ReferenceId}}. {{CandidateName}}");

            Assert.Equal(new[] { "CandidateName", "FormLink", "ReferenceId", "CandidateName" }, names);
            Assert.Empty(TemplateRenderer.VariablesInOrder("No variables here."));
        }

        // ------------------------------------------------------------------ webhook

        [Fact]
        public void A_delivered_callback_marks_the_message_delivered_at_Tatas_time()
        {
            var updates = TataSmsWebhookParser.Parse(
                """{"botId":"b1","event":"delivered","messageId":"m-1","recipient":"+91xxxxxxxxxx","timestamp":"2026-10-28T09:15:42.000Z","template":{"name":"t","id":"d"},"umid":"u"}""");

            var update = Assert.Single(updates);
            Assert.Equal("m-1", update.ProviderMessageId);
            Assert.Equal(SmsStatus.Delivered, update.Status);
            Assert.Equal(new DateTime(2026, 10, 28, 9, 15, 42, DateTimeKind.Utc), update.DeliveredDate);
            Assert.Equal(DateTimeKind.Utc, update.DeliveredDate!.Value.Kind);
        }

        [Fact]
        public void A_failed_callback_carries_Tatas_reason()
        {
            var updates = TataSmsWebhookParser.Parse(
                """{"event":"failed","messageId":"m-2","timestamp":"2026-10-28T09:15:42.000Z","error":{"code":"403","description":"SMS channel is disabled for this bot"}}""");

            var update = Assert.Single(updates);
            Assert.Equal(SmsStatus.Failed, update.Status);
            Assert.Equal("Tata Tele: SMS channel is disabled for this bot (code 403)", update.ErrorMessage);
        }

        [Theory]
        [InlineData("""{"event":"read","messageId":"m-3"}""")]
        [InlineData("""{"event":"delivered"}""")]
        [InlineData("not json")]
        [InlineData("")]
        public void Unknown_or_unreadable_callbacks_change_nothing(string body) =>
            Assert.Empty(TataSmsWebhookParser.Parse(body));

        [Fact]
        public void A_list_of_callbacks_is_read_too()
        {
            var updates = TataSmsWebhookParser.Parse(
                """[{"event":"delivered","messageId":"a"},{"event":"failed","messageId":"b"}]""");

            Assert.Equal(new[] { "a", "b" }, updates.Select(u => u.ProviderMessageId).ToArray());
            Assert.Equal("Tata Tele: Not delivered", updates[1].ErrorMessage);
        }
    }
}
