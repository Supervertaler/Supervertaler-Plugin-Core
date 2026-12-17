using System;
using System.Linq;

namespace Supervertaler.Core.Tests
{
    /// <summary>
    /// A saved model the provider has shut down must turn into its replacement,
    /// never an error (LlmModels.RetiredModels, checked against the providers'
    /// pages on 2026-12-12) - and nothing else may be rewritten.
    /// </summary>
    [Tests]
    internal static class RetiredModelTests
    {
        public static void EachRetiredId_MovesToTheProvidersReplacement()
        {
            Assert.Equal("gemini-3.8-flash", LlmModels.CurrentModelId(LlmModels.ProviderGemini, "gemini-2.5-pro"), "2.5 Pro");
            Assert.Equal("gemini-3.5-flash-lite", LlmModels.CurrentModelId(LlmModels.ProviderGemini, "gemini-2.5-flash"), "2.5 Flash");
            Assert.Equal("gemini-4-carbon", LlmModels.CurrentModelId(LlmModels.ProviderGemini, "gemini-4-argon"), "4 Argon");
            Assert.Equal("gpt-6.2-sol", LlmModels.CurrentModelId(LlmModels.ProviderOpenAi, "gpt-5"), "GPT-5");
            Assert.Equal("gpt-6.1-terra", LlmModels.CurrentModelId(LlmModels.ProviderOpenAi, "gpt-5-mini"), "GPT-5 Mini");
            Assert.Equal("deepseek-flash", LlmModels.CurrentModelId(LlmModels.ProviderDeepSeek, "deepseek-v4-flash"), "DeepSeek V4 Flash");
            Assert.Equal("google/gemini-4-carbon", LlmModels.CurrentModelId(LlmModels.ProviderOpenRouter, "google/gemini-4-argon"), "OpenRouter Argon");
            Assert.Equal("gpt-5.6-terra", LlmModels.CurrentModelId(LlmModels.ProviderOpenAi, "o4-mini"), "o4-mini");
            foreach (var id in new[] { "gpt-4.1", "gpt-4.1-mini", "gpt-4o", "gpt-4o-mini" })
                Assert.Equal("gpt-6-luna", LlmModels.CurrentModelId(LlmModels.ProviderOpenAi, id), id);
            foreach (var id in new[] { "claude-sonnet-4-5", "claude-sonnet-4-5-20250929" })
                Assert.Equal("claude-sonnet-5-5", LlmModels.CurrentModelId(LlmModels.ProviderClaude, id), id);
            foreach (var id in new[] { "claude-opus-4-5", "claude-opus-4-5-20251101" })
                Assert.Equal("claude-opus-5-5", LlmModels.CurrentModelId(LlmModels.ProviderClaude, id), id);
            Assert.Equal("gemini-3.8-flash", LlmModels.CurrentModelId(LlmModels.ProviderGemini, "gemini-3.7-flash"), "3.7 Flash");
            Assert.Equal("gemini-3.6-flash", LlmModels.CurrentModelId(LlmModels.ProviderGemini, "gemini-3-flash-preview"), "3 Flash Preview");
            Assert.Equal("mistral-large", LlmModels.CurrentModelId(LlmModels.ProviderMistral, "mistral-large-latest"), "Mistral Large alias");
            Assert.Equal("gemini-4-carbon", LlmModels.CurrentModelId(LlmModels.ProviderGemini, " GEMINI-4-ARGON "), "case and spaces as a settings file may hold them");
        }

        public static void ModelsStillServed_AreLeftAlone()
        {
            // Superseded but still answering: they keep working as they are.
            foreach (var id in new[] { "gpt-6.1-sol", "gpt-6-astra", "gpt-5.6-sol", "gemini-3.1-pro-preview", "deepseek-v4-pro", "claude-sonnet-5", "deepseek/deepseek-v4-flash",
                "deepseek/deepseek-v4.1-flash-1017", "gemini-3.1-flash-lite", "mistral-small-latest", "claude-haiku-4-5-20251001" })
                Assert.Equal(id, LlmModels.CurrentModelId(LlmModels.ProviderOpenAi, id), id);
            Assert.Equal(null, LlmModels.CurrentModelId(LlmModels.ProviderOpenAi, null), "null");
            Assert.Equal("", LlmModels.CurrentModelId(LlmModels.ProviderOpenAi, ""), "empty");
        }

        public static void AUsersOwnServer_IsNeverRewritten()
        {
            // An Azure deployment or a local alias may well be called "gpt-5".
            Assert.Equal("gpt-5", LlmModels.CurrentModelId(LlmModels.ProviderCustomOpenAi, "gpt-5"), "custom endpoint");
            Assert.Equal("gemini-2.5-flash", LlmModels.CurrentModelId(LlmModels.ProviderOllama, "gemini-2.5-flash"), "Ollama");
            using (var server = new LocalServerTests.FakeJsonServer(_ =>
                "{\"choices\":[{\"message\":{\"role\":\"assistant\",\"content\":\"ok\"},\"finish_reason\":\"stop\"}],\"usage\":{\"prompt_tokens\":1,\"completion_tokens\":1}}"))
            using (var client = new LlmClient(LlmModels.ProviderCustomOpenAi, "gpt-5", "", server.Url + "/v1"))
            {
                Assert.Equal("gpt-5", client.Model, "the client keeps it");
                client.SendPromptAsync("x", "y").GetAwaiter().GetResult();
                Assert.True(server.LastBody.Contains("\"model\":\"gpt-5\""), "and sends it: " + server.LastBody);
            }
        }

        public static void TheClient_SendsTheReplacement()
        {
            using (var client = new LlmClient(LlmModels.ProviderOpenAi, "gpt-5-mini", "test-key"))
                Assert.Equal("gpt-6.1-terra", client.Model, "OpenAI");
            using (var client = new LlmClient(LlmModels.ProviderDeepSeek, "deepseek-v4-flash", "test-key"))
                Assert.Equal("deepseek-flash", client.Model, "DeepSeek");
        }

        public static void NoListedModel_IsRetired_AndNoReplacementIsRetiredItself()
        {
            var listed = LlmModels.AllProviderKeys.SelectMany(LlmModels.GetModelsForProvider).Select(m => m.Id).ToList();
            foreach (var id in listed)
                Assert.True(!LlmModels.RetiredModels.ContainsKey(id), id + " is offered and retired at once");
            foreach (var kv in LlmModels.RetiredModels)
                Assert.True(!LlmModels.RetiredModels.ContainsKey(kv.Value), kv.Key + " moves to " + kv.Value + ", itself retired");
        }

        public static void EveryReplacement_IsCosted()
        {
            // Core's own safety-net prices; the plugins' pricing.json has them too.
            foreach (var id in new[] { "gemini-3.8-flash", "gemini-3.5-flash-lite", "gemini-4-carbon", "gpt-6.2-sol", "gpt-6.1-terra",
                "gpt-6-luna", "gpt-5.6-terra", "claude-sonnet-5-5", "claude-opus-5-5", "gemini-3.6-flash" })
                Assert.True(TokenEstimator.HasPricing(id), id + " is costed");
        }

        public static void Gemini35Flash_StaysWithItsThinkingLevel()
        {
            // Michael, 2026-12-17: Google routes 3.5 Flash to 3.6 Flash, but
            // moving the setting there lost the "minimal" level 3.5 is sent.
            Assert.Equal("gemini-3.5-flash", LlmModels.CurrentModelId(LlmModels.ProviderGemini, "gemini-3.5-flash"), "3.5 Flash is not moved");
            Assert.True(!LlmModels.RetiredModels.ContainsKey("google/gemini-3.5-flash"), "nor on OpenRouter");
            using (var client = new LlmClient(LlmModels.ProviderGemini, "gemini-3.5-flash", "test-key"))
                Assert.Equal("gemini-3.5-flash", client.Model, "the client keeps it");
            Assert.Equal("minimal", LlmClient.GeminiThinkingLevelFor("gemini-3.5-flash"), "and it is sent minimal");
            // Google bills it as 3.6 Flash, which it routes to.
            Assert.True(PricingTable.TryGet("gemini-3.5-flash", out var p35) && PricingTable.TryGet("gemini-3.6-flash", out var p36)
                && p35 == p36, "3.5 Flash is costed at 3.6 Flash's rates");
            // 3 Flash Preview is still moved: it is sent no level either way.
            Assert.Equal(null, LlmClient.GeminiThinkingLevelFor("gemini-3-flash-preview"), "3 Flash Preview had no level");
            Assert.Equal(null, LlmClient.GeminiThinkingLevelFor("gemini-3.6-flash"), "and 3.6 Flash has none");
        }

        public static void TheFreeQwen_IsNotMovedToThePaidOne()
        {
            // Michael, 2026-12-17: the paid route costs money the user never
            // agreed to, so the id stays as it is and its error says what to do.
            const string free = "qwen/qwen3.8-27b:free";
            Assert.Equal(free, LlmModels.CurrentModelId(LlmModels.ProviderOpenRouter, free), "not moved");
            var notice = LlmModels.WithdrawnModelNotice(LlmModels.ProviderOpenRouter, " QWEN/QWEN3.8-27B:FREE ");
            Assert.True(notice != null && notice.Contains("withdrawn") && notice.Contains("choose another model"), "explained: " + notice);
            Assert.Equal(null, LlmModels.WithdrawnModelNotice(LlmModels.ProviderOpenRouter, "qwen/qwen3.8-27b"), "the paid one is not withdrawn");
            Assert.Equal(null, LlmModels.WithdrawnModelNotice(LlmModels.ProviderCustomOpenAi, free), "a user's own server is never second-guessed");
            Assert.Equal(null, LlmModels.WithdrawnModelNotice(LlmModels.ProviderOpenRouter, null), "null");
            foreach (var id in LlmModels.AllProviderKeys.SelectMany(LlmModels.GetModelsForProvider).Select(m => m.Id))
                Assert.True(!LlmModels.WithdrawnModels.ContainsKey(id), id + " is offered and withdrawn at once");
        }

        public static void AFailedRequestForAWithdrawnModel_SaysWhatToDo()
        {
            // Whatever the provider answers, the explanation comes first; the
            // provider's own words stay below it. OpenRouter's address is fixed,
            // so the message is built here as every failed request builds it.
            const string body = "{\"error\":{\"message\":\"qwen/qwen3.8-27b:free is not a valid model ID\",\"code\":400}}";
            using (var client = new LlmClient(LlmModels.ProviderOpenRouter, "qwen/qwen3.8-27b:free", "test-key"))
            {
                Assert.Equal("qwen/qwen3.8-27b:free", client.Model, "the client keeps the id");
                var message = client.EnrichErrorMessage("OpenRouter", 400, body, client.Model);
                Assert.True(message.StartsWith("OpenRouter has withdrawn the free Qwen") && message.Contains("choose another model")
                    && message.Contains("not a valid model ID"), "explained first, provider's words kept: " + message);
                // Any status: a 404 or a 401 for it gets the same lead.
                Assert.True(client.EnrichErrorMessage("OpenRouter", 404, "", client.Model).Contains("choose another model"), "404");
            }
            using (var client = new LlmClient(LlmModels.ProviderOpenRouter, "qwen/qwen3.8-27b", "test-key"))
                Assert.True(!client.EnrichErrorMessage("OpenRouter", 400, body, client.Model).Contains("withdrawn"), "the paid model's errors are its own");
            using (var client = new LlmClient(LlmModels.ProviderCustomOpenAi, "qwen/qwen3.8-27b:free", "", "http://localhost:1/v1"))
                Assert.True(!client.EnrichErrorMessage("Custom", 400, body, client.Model).Contains("withdrawn"), "a user's own server is never second-guessed");
        }

        public static void TheNewFlash_KeepsWhatV4FlashHad()
        {
            var info = LlmModels.FindModel("deepseek-flash");
            Assert.True(info != null, "deepseek-flash is listed");
            Assert.True(info.SupportsTemperature && !info.IsReasoningModel, "sent what V4 Flash was");
        }
    }
}
