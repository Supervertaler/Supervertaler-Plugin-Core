using System;
using System.Net;
using System.Net.Http;

namespace Supervertaler.Core.Tests
{
    /// <summary>
    /// A provider's refusal comes out as plain sentences and a details line,
    /// never as the JSON it arrived in (ProviderErrorMessage). The canned bodies
    /// follow each provider's documentation (checked 2026-12-18); no provider is
    /// called. The Trados plugin's tools\provider_error_message_test.ps1 covers
    /// every provider and case; this is the part that must hold in any product.
    /// </summary>
    [Tests]
    internal static class ProviderErrorMessageTests
    {
        private const string AnthropicCredit =
            "{\"type\":\"error\",\"error\":{\"type\":\"invalid_request_error\",\"message\":\"Your credit balance is too low to access the Anthropic API. Please go to Plans & Billing to upgrade or purchase credits.\"},\"request_id\":\"req_011CSHoEeqs5C35K2UUqR7Fy\"}";

        public static void TheReportedCase_IsASentenceAndADetailsLine()
        {
            var e = ProviderErrorMessage.Explain("Claude", 400, AnthropicCredit);
            Assert.Equal(ProviderErrorKind.NoCredit, e.Kind, "kind");
            Assert.Equal("Anthropic refused the request because your account has no credit left. Add credit on the Billing page "
                + "of the Claude Console (platform.claude.com/spending/billing), then try again.", e.Message, "message");
            Assert.Equal("Claude, HTTP 400, invalid_request_error, request req_011CSHoEeqs5C35K2UUqR7Fy", e.Details, "details");
            Assert.True(!e.Text.Contains("{\"") && !e.LogLine.Contains("{\""), "no JSON anywhere");
        }

        public static void EachKind_IsRecognisedFromStatusAndBody()
        {
            void Kind(ProviderErrorKind want, string provider, int status, string body, string what) =>
                Assert.Equal(want, ProviderErrorMessage.Explain(provider, status, body).Kind, what);

            Kind(ProviderErrorKind.NoCredit, "OpenAI", 429, "{\"error\":{\"message\":\"You exceeded your current quota\",\"type\":\"insufficient_quota\",\"code\":\"insufficient_quota\"}}", "OpenAI insufficient_quota is not a rate limit");
            Kind(ProviderErrorKind.NoCredit, "OpenRouter", 402, "{\"error\":{\"code\":402,\"message\":\"Insufficient credits\"}}", "OpenRouter 402");
            Kind(ProviderErrorKind.BadKey, "Gemini", 400, "{\"error\":{\"code\":400,\"message\":\"API key not valid. Please pass a valid API key.\",\"status\":\"INVALID_ARGUMENT\"}}", "Gemini's 400 for a bad key");
            Kind(ProviderErrorKind.BadKey, "Claude", 401, "", "any 401");
            Kind(ProviderErrorKind.NotAllowed, "Claude", 403, "{\"type\":\"error\",\"error\":{\"type\":\"permission_error\",\"message\":\"no\"}}", "403");
            Kind(ProviderErrorKind.RateLimited, "Claude", 429, "{\"type\":\"error\",\"error\":{\"type\":\"rate_limit_error\",\"message\":\"slow down\"}}", "429");
            Kind(ProviderErrorKind.Overloaded, "Claude", 529, "{\"type\":\"error\",\"error\":{\"type\":\"overloaded_error\",\"message\":\"Overloaded\"}}", "529");
            Kind(ProviderErrorKind.Overloaded, "OpenAI", 500, null, "a 500 with no body");
            Kind(ProviderErrorKind.ModelNotFound, "OpenAI", 404, "{\"error\":{\"message\":\"The model does not exist\",\"code\":\"model_not_found\"}}", "404");
            Kind(ProviderErrorKind.LocalModelMissing, "Ollama", 404, "{\"error\":\"model 'x' not found\"}", "Ollama without the model");
            Kind(ProviderErrorKind.RequestTooLarge, "Claude", 413, "", "413");
            Kind(ProviderErrorKind.RequestTooLarge, "OpenAI", 400, "{\"error\":{\"message\":\"too long\",\"code\":\"context_length_exceeded\"}}", "context_length_exceeded");
            Kind(ProviderErrorKind.ContentBlocked, "Gemini", 200, "{\"promptFeedback\":{\"blockReason\":\"SAFETY\"}}", "a safety block in a 200");
            Kind(ProviderErrorKind.TimedOut, "Claude", 504, "", "504");
            Kind(ProviderErrorKind.Unknown, "OpenAI", 400, "{\"error\":{\"message\":\"Unsupported value: temperature\"}}", "another 400");
            // Never a size refusal, whatever the text says.
            Kind(ProviderErrorKind.BadKey, "Claude", 401, "{\"error\":{\"message\":\"prompt is too long\"}}", "a 401 about size is a 401");
            Kind(ProviderErrorKind.RateLimited, "Claude", 429, "rate limit, context window", "a 429 about size is a 429");
        }

        public static void TheWait_ComesFromTheHeaderTheBodyOrTheSentence()
        {
            const string limit = "{\"type\":\"error\",\"error\":{\"type\":\"rate_limit_error\",\"message\":\"slow down\"}}";
            Assert.Equal(20, ProviderErrorMessage.Explain("Claude", 429, limit, retryAfter: "20").RetryAfterSeconds, "retry-after header");
            Assert.Equal(28, ProviderErrorMessage.Explain("Gemini", 429,
                "{\"error\":{\"code\":429,\"message\":\"quota\",\"status\":\"RESOURCE_EXHAUSTED\",\"details\":[{\"@type\":\"type.googleapis.com/google.rpc.RetryInfo\",\"retryDelay\":\"28s\"}]}}").RetryAfterSeconds, "Gemini retryDelay");
            Assert.Equal(3, ProviderErrorMessage.Explain("OpenAI", 429,
                "{\"error\":{\"message\":\"Rate limit reached. Please try again in 2.4s.\",\"code\":\"rate_limit_exceeded\"}}").RetryAfterSeconds, "OpenAI's sentence");
            Assert.Equal(null, ProviderErrorMessage.Explain("Claude", 429, limit, retryAfter: "soon").RetryAfterSeconds, "a header that is no number");
            Assert.Equal(null, ProviderErrorMessage.Explain("Claude", 429, limit).RetryAfterSeconds, "no wait given, none promised");
            Assert.True(ProviderErrorMessage.Explain("Claude", 429, limit, retryAfter: "20").Message.Contains("Try again in 20 seconds."), "said");
        }

        public static void HostileBodies_NeverThrowAndNeverLeak()
        {
            const string key = "sk-ant-api03-EXAMPLEnotARealKEY-000000000000000000000000AA";
            var bodies = new[]
            {
                null, "", "   ", "null", "[]", "{}", "42", "}{", "{\"error\":null}", "{\"error\":{\"message\":{\"a\":1}}}",
                "<html><head><title>502 Bad Gateway</title></head><body>nginx</body></html>",
                "{\"type\":\"error\",\"error\":{\"type\":\"overloaded_error\",\"message\":\"Overloa",
                "{\"error\":{\"message\":\"header " + key + " is malformed\"}}",
                "{\"error\":{\"message\":\"Provider returned error {\\\"error\\\":{\\\"message\\\":\\\"x\\\"}}\"}}",
                "{\"error\":{\"message\":\"" + new string('x', 50000) + "\"}}",
                "{\"error\":{\"message\":\"busy\",\"pad\":\"" + new string('x', 3000000) + "\"}}",
            };
            foreach (var status in new[] { 0, 200, 400, 403, 404, 429, 500, 502 })
                foreach (var body in bodies)
                {
                    var e = ProviderErrorMessage.Explain("OpenAI", status, body, "{\"model\"}", "req\n{\"x\"}", "x", key);
                    var shown = body == null ? "(null)" : body.Substring(0, Math.Min(40, body.Length));
                    Assert.True(e.Message.Length >= 20 && e.Text.Length <= 900, status + " says something of a sane length: " + shown);
                    foreach (var text in new[] { e.Text, e.LogLine })
                    {
                        Assert.True(!text.Contains("{\"") && !text.Contains("<html"), status + " holds no JSON or HTML: " + text);
                        Assert.True(!text.Contains("EXAMPLEnotARealKEY"), status + " holds no key: " + text);
                    }
                }
        }

        public static void NoReply_SaysWhatIsNotRunningOrNotReachable()
        {
            HttpRequestException Failure(WebExceptionStatus status) =>
                new HttpRequestException("An error occurred while sending the request.", new WebException("x", null, status, null));

            var e = ProviderErrorMessage.ExplainNoReply("Ollama", Failure(WebExceptionStatus.ConnectFailure), "http://localhost:11434");
            Assert.Equal(ProviderErrorKind.LocalServerNotRunning, e.Kind, "Ollama not running");
            Assert.True(e.Message.StartsWith("Ollama is not answering at http://localhost:11434."), e.Message);

            e = ProviderErrorMessage.ExplainNoReply("Claude", Failure(WebExceptionStatus.NameResolutionFailure));
            Assert.Equal(ProviderErrorKind.NoConnection, e.Kind, "no network");
            Assert.True(e.Message.StartsWith("Could not reach Anthropic."), e.Message);

            e = ProviderErrorMessage.ExplainNoReply(null, null, "not a url?key=secret");
            Assert.True(e.Message.Length > 20 && !e.Text.Contains("secret"), "nothing to go on: " + e.Text);
        }

        public static void WhatLlmClientThrows_IsStillAnHttpRequestException()
        {
            using (var client = new LlmClient(LlmModels.ProviderClaude, "claude-sonnet-5-5", "test-key-QWERTY-1234567890"))
            {
                var text = client.EnrichErrorMessage("Claude", 400, AnthropicCredit, client.Model);
                Assert.True(text.StartsWith("Anthropic refused the request because your account has no credit left.")
                    && text.Contains("\n\nDetails: Claude, HTTP 400, invalid_request_error, request req_011CSHoEeqs5C35K2UUqR7Fy"), text);
                text = client.EnrichErrorMessage("Claude", 400,
                    "{\"type\":\"error\",\"error\":{\"type\":\"invalid_request_error\",\"message\":\"bad key test-key-QWERTY-1234567890\"}}", client.Model);
                Assert.True(text.Contains("[API key]") && !text.Contains("QWERTY"), "the client's own key is never repeated: " + text);
            }
            Exception thrown = new LlmApiException(ProviderErrorMessage.Explain("Claude", 529, ""));
            Assert.True(thrown is HttpRequestException, "an LlmApiException is caught wherever an HttpRequestException was");
        }
    }
}
