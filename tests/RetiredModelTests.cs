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
            Assert.Equal("qwen/qwen3.8-27b", LlmModels.CurrentModelId(LlmModels.ProviderOpenRouter, "qwen/qwen3.8-27b:free"), "OpenRouter Qwen free");
            Assert.Equal("gemini-4-carbon", LlmModels.CurrentModelId(LlmModels.ProviderGemini, " GEMINI-4-ARGON "), "case and spaces as a settings file may hold them");
        }

        public static void ModelsStillServed_AreLeftAlone()
        {
            // Superseded but still answering: they keep working as they are.
            foreach (var id in new[] { "gpt-6.1-sol", "gpt-6-astra", "gpt-5.6-sol", "gemini-3.1-pro-preview", "deepseek-v4-pro", "claude-sonnet-5", "deepseek/deepseek-v4-flash" })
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
            foreach (var id in new[] { "gemini-3.8-flash", "gemini-3.5-flash-lite", "gemini-4-carbon", "gpt-6.2-sol", "gpt-6.1-terra" })
                Assert.True(TokenEstimator.HasPricing(id), id + " is costed");
        }

        public static void TheNewFlash_KeepsWhatV4FlashHad()
        {
            var info = LlmModels.FindModel("deepseek-flash");
            Assert.True(info != null, "deepseek-flash is listed");
            Assert.True(info.SupportsTemperature && !info.IsReasoningModel, "sent what V4 Flash was");
        }
    }
}
