using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Web.Script.Serialization;
using Supervertaler.Core.Models;

namespace Supervertaler.Core.Tests
{
    /// <summary>
    /// Prompt caching for Claude through a custom OpenAI-compatible gateway
    /// (Cortecs, LiteLLM and the like): a model id that names Claude gets the
    /// same cache_control markers as Claude through OpenRouter, on every path
    /// (single prompt, chat, tool chat). A gateway that refuses them as a bad
    /// request is asked again without them, once, and this client stops
    /// sending them; a failure the markers did not cause is not retried and
    /// does not switch caching off.
    /// </summary>
    [Tests]
    internal static class CustomGatewayCachingTests
    {
        private const string Cortecs = "claude-sonnet-5:latest";
        private const string System = "You translate patents from Dutch into English.\n\n# TERMS\nklep = valve\n";

        private static List<ChatMessage> Chat() => new List<ChatMessage>
        {
            new ChatMessage { Role = ChatRole.User, Content = "What is klep?" },
            new ChatMessage { Role = ChatRole.Assistant, Content = "Valve." },
            new ChatMessage { Role = ChatRole.User, Content = "And huis?" },
        };

        private static LlmClient Gateway(string model, string url = "http://127.0.0.1:9/v1") =>
            new LlmClient(LlmModels.ProviderCustomOpenAi, model, "k", url);

        // ── what goes out ─────────────────────────────────────────────────

        public static void AClaudeModel_OnACustomGateway_IsMarked_OnEveryPath()
        {
            foreach (var model in new[] { Cortecs, "Claude-Opus-5-5", "bedrock/anthropic.claude-sonnet-5", "anthropic/claude-sonnet-5.5" })
            {
                var client = Gateway(model);

                var prompt = client.BuildOpenAiPromptBody("Translate: de klep", System, 4096, true);
                Assert.Equal(1, Markers(prompt), model + ": single prompt, the system prompt marked");
                Assert.True(!prompt.Contains("\"ttl\""), model + ": five minutes by default");
                var system = Array(Obj(Array(Parse(prompt)["messages"])[0])["content"]);
                Assert.Equal(System, (string)Obj(system[0])["text"], model + ": system text unchanged");

                var chat = client.BuildOpenAiChatBody(Chat(), System, 4096, true, null);
                Assert.Equal(2, Markers(chat), model + ": chat, system and last message");
                Parse(chat);

                var turns = client.OpenAiToolConversation(Chat(), System, true, null);
                Assert.True(turns[0].ContentJson.Contains("cache_control"), model + ": tool chat, system marked");
                Assert.True(turns[3].ContentJson.Contains("cache_control"), model + ": tool chat, last message marked");

                var hour = client.BuildOpenAiPromptBody("x", System, 4096, true, longCache: true);
                Assert.True(hour.Contains("\"ttl\":\"1h\""), model + ": the one-hour cache when asked for");
            }
        }

        public static void WithoutCaching_AClaudeModel_GetsThePlainRequest()
        {
            var client = Gateway(Cortecs);
            Assert.Equal(0, Markers(client.BuildOpenAiPromptBody("x", System, 4096, false)), "single prompt");
            Assert.Equal(0, Markers(client.BuildOpenAiChatBody(Chat(), System, 4096, false, null)), "chat");
        }

        public static void OtherModels_OnACustomGateway_AreNotMarked()
        {
            foreach (var model in new[] { "qwen3-32b", "gpt-6-luna", "mistral-large-latest", "deepseek-v4-pro", "llama-4-maverick" })
            {
                var client = Gateway(model);
                Assert.Equal(client.BuildOpenAiPromptBody("x", System, 4096, false),
                    client.BuildOpenAiPromptBody("x", System, 4096, true, longCache: true), model + ": prompt unchanged");
                Assert.Equal(client.BuildOpenAiChatBody(Chat(), System, 4096, false, null),
                    client.BuildOpenAiChatBody(Chat(), System, 4096, true, null), model + ": chat unchanged");
            }
        }

        public static void TheUsersOwnText_CannotLookLikeAMarker()
        {
            var client = Gateway("qwen3-32b");
            var body = client.BuildOpenAiPromptBody("Explain \"cache_control\": {\"type\":\"ephemeral\"}", System, 4096, true);
            Assert.True(!LlmClient.CarriesCacheMarker(body), "a quoted cache_control in the text is not a marker");
            Assert.True(LlmClient.CarriesCacheMarker(Gateway(Cortecs).BuildOpenAiPromptBody("x", System, 4096, true)), "a real one is");
            Assert.True(!LlmClient.CarriesCacheMarker(null), "no body, no marker");
        }

        // ── end to end: a gateway that takes the markers ──────────────────

        public static void AGatewayThatTakesThem_GetsOneRequest_AndItsCacheIsCounted()
        {
            // Cortecs reports writes as cache_write_tokens, or by the alias
            // cache_creation_tokens; reads as cached_tokens.
            foreach (var writes in new[] { "cache_write_tokens", "cache_creation_tokens" })
            {
                var reply = "{\"choices\":[{\"message\":{\"role\":\"assistant\",\"content\":\"valve\"},\"finish_reason\":\"stop\"}],"
                    + "\"usage\":{\"prompt_tokens\":30000,\"completion_tokens\":5,"
                    + "\"prompt_tokens_details\":{\"cached_tokens\":20000,\"" + writes + "\":9000}}}";
                using (var server = new LocalServerTests.FakeJsonServer(_ => reply))
                using (var client = Gateway(Cortecs, server.Url + "/v1"))
                {
                    var text = client.SendPromptAsync("x", System, enablePromptCaching: true).GetAwaiter().GetResult();
                    Assert.Equal("valve", text, writes + ": the reply");
                    Assert.Equal(1, server.Requests, writes + ": one request");
                    Assert.Equal(1, Markers(server.LastBody), writes + ": with its marker");
                    Assert.Equal(20000, client.LastUsage.CacheReadTokens, writes + ": reads counted");
                    Assert.Equal(9000, client.LastUsage.CacheWriteTokens, writes + ": writes counted");
                    Assert.Equal(1000, client.LastUsage.RegularInputTokens, writes + ": the rest at the full rate");
                }
            }
        }

        // ── end to end: a gateway that refuses them ───────────────────────

        public static void AGatewayThatRefusesThem_IsAskedAgainWithout_OnceForTheClient()
        {
            // Refuses any request carrying a marker with a 400, as a strict
            // OpenAI-compatible server refuses a field it does not know.
            Func<string, int> strict = body => LlmClient.CarriesCacheMarker(body) ? 400 : 200;
            using (var server = new LocalServerTests.FakeJsonServer(_ => OpenAiReply("hi"), strict))
            using (var client = Gateway(Cortecs, server.Url + "/v1"))
            {
                var text = client.SendPromptAsync("x", System, enablePromptCaching: true, longCache: true).GetAwaiter().GetResult();
                Assert.Equal("hi", text, "single prompt: answered");
                Assert.Equal(2, server.Requests, "refused once, then sent plain");
                Assert.Equal(0, Markers(server.LastBody), "the second without a marker");
                Assert.Equal(0, client.LastUsage.CacheWrite1hTokens, "nothing priced as an hour-long write");

                client.SendPromptAsync("y", System, enablePromptCaching: true).GetAwaiter().GetResult();
                Assert.Equal(3, server.Requests, "the next request goes plain at once");

                client.SendChatAsync(Chat(), System, enablePromptCaching: true).GetAwaiter().GetResult();
                Assert.Equal(4, server.Requests, "so does a chat on the same client");
            }

            using (var server = new LocalServerTests.FakeJsonServer(_ => OpenAiReply("hi"), strict))
            using (var client = Gateway(Cortecs, server.Url + "/v1"))
            {
                client.SendChatAsync(Chat(), System, enablePromptCaching: true).GetAwaiter().GetResult();
                Assert.Equal(2, server.Requests, "chat: refused once, then sent plain");
                Assert.Equal(0, Markers(server.LastBody), "chat: without markers");
            }

            using (var server = new LocalServerTests.FakeJsonServer(_ => OpenAiReply("hi"), strict))
            using (var client = Gateway(Cortecs, server.Url + "/v1"))
            {
                var text = client.SendChatWithToolsAsync(Chat(), System, "[]", (n, i) => "", enablePromptCaching: true)
                    .GetAwaiter().GetResult();
                Assert.Equal("hi", text, "tool chat: answered");
                Assert.Equal(2, server.Requests, "tool chat: refused once, then sent plain");
                Assert.Equal(0, Markers(server.LastBody), "tool chat: without markers");

                client.SendChatWithToolsAsync(Chat(), System, "[]", (n, i) => "", enablePromptCaching: true)
                    .GetAwaiter().GetResult();
                Assert.Equal(3, server.Requests, "tool chat: the next goes plain at once");
            }
        }

        public static void AFailureTheMarkersDidNotCause_IsNotRetried_AndKeepsCachingOn()
        {
            // 400 to everything (an over-long prompt, say): one plain retry, which
            // fails too, so the error stands and the markers are not blamed.
            var refuseAll = true;
            using (var server = new LocalServerTests.FakeJsonServer(_ => refuseAll ? "{\"error\":{\"message\":\"context too long\"}}" : OpenAiReply("hi"),
                _ => refuseAll ? 400 : 200))
            using (var client = Gateway(Cortecs, server.Url + "/v1"))
            {
                Throws<HttpRequestException>(() => client.SendPromptAsync("x", System, enablePromptCaching: true).GetAwaiter().GetResult());
                Assert.Equal(2, server.Requests, "one plain retry, no more");

                refuseAll = false;
                client.SendPromptAsync("x", System, enablePromptCaching: true).GetAwaiter().GetResult();
                Assert.Equal(1, Markers(server.LastBody), "the next request is still marked");
            }

            // A refusal of the key, the model or the rate is never retried.
            foreach (var status in new[] { 401, 403, 404, 429, 500 })
            {
                using (var server = new LocalServerTests.FakeJsonServer(_ => "{\"error\":{\"message\":\"no\"}}", _ => status))
                using (var client = Gateway(Cortecs, server.Url + "/v1"))
                {
                    Throws<HttpRequestException>(() => client.SendPromptAsync("x", System, enablePromptCaching: true).GetAwaiter().GetResult());
                    Assert.Equal(1, server.Requests, status + ": not retried");
                }
            }

            // A 400 to a request that carried no marker is not retried either.
            using (var server = new LocalServerTests.FakeJsonServer(_ => "{\"error\":{\"message\":\"no\"}}", _ => 400))
            using (var client = Gateway("qwen3-32b", server.Url + "/v1"))
            {
                Throws<HttpRequestException>(() => client.SendPromptAsync("x", System, enablePromptCaching: true).GetAwaiter().GetResult());
                Assert.Equal(1, server.Requests, "no marker, no retry");
            }
        }

        // ── helpers ───────────────────────────────────────────────────────

        private static string OpenAiReply(string content) =>
            "{\"choices\":[{\"message\":{\"role\":\"assistant\",\"content\":\"" + content + "\"},\"finish_reason\":\"stop\"}],"
            + "\"usage\":{\"prompt_tokens\":100,\"completion_tokens\":5}}";

        private static int Markers(string json) =>
            json == null ? 0 : (json.Length - json.Replace("\"cache_control\"", "").Length) / "\"cache_control\"".Length;

        private static Dictionary<string, object> Parse(string json) =>
            Obj(new JavaScriptSerializer { MaxJsonLength = int.MaxValue }.DeserializeObject(json));

        private static Dictionary<string, object> Obj(object o) => (Dictionary<string, object>)o;
        private static object[] Array(object o) => (object[])o;

        private static void Throws<T>(Action action) where T : Exception
        {
            try { action(); }
            catch (T) { return; }
            catch (Exception ex) { throw new AssertFailed("expected " + typeof(T).Name + ", got " + ex.GetType().Name + ": " + ex.Message); }
            throw new AssertFailed("expected " + typeof(T).Name + ", nothing was thrown");
        }
    }
}
