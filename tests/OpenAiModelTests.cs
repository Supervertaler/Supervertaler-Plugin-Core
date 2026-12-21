using System;
using System.Linq;

namespace Supervertaler.Core.Tests
{
    /// <summary>
    /// The OpenAI short list - OpenAI's three current tiers - and what the cost
    /// figures and the tool-using chat rest on, as OpenAI's model pages give them
    /// (checked 2026-10-07; GPT-6.3 Astra, 6.2 Sol and 6.1 Terra 2026-12-12).
    /// </summary>
    [Tests]
    internal static class OpenAiModelTests
    {
        private static void Costs(string model, int regular, int read, int output, decimal expected, string what) =>
            Assert.Equal(expected, TokenEstimator.ComputeActualCost(model, regular, read, 0, output), model + ": " + what);

        public static void TheShortList_IsAstraSolLuna_MostCapableFirst()
        {
            Assert.True(LlmModels.OpenAiModels.Select(m => m.Id).SequenceEqual(new[] { "gpt-6.3-astra", "gpt-6.2-sol", "gpt-6-luna" }),
                "6.3 Astra, 6.2 Sol, Luna: " + string.Join(", ", LlmModels.OpenAiModels.Select(m => m.Id)));
            foreach (var id in new[] { "openai/gpt-6.3-astra", "openai/gpt-6.2-sol", "openai/gpt-6-luna" })
                Assert.True(LlmModels.OpenRouterModels.Any(m => m.Id == id), id + " is on the OpenRouter list");
            Assert.True(!LlmModels.OpenRouterModels.Any(m => m.Id.StartsWith("openai/gpt-5", StringComparison.Ordinal)),
                "no GPT-5 left on the OpenRouter list");
        }

        public static void TheDefault_IsGpt62Sol_AndOnTheList()
        {
            Assert.Equal("gpt-6.2-sol", LlmModels.DefaultOpenAiModelId, "OpenAI default");
            Assert.True(LlmModels.FindModel(LlmModels.DefaultOpenAiModelId) != null, "the default is a listed model");
        }

        public static void DefaultModelId_IsNamedForOpenAiAndClaude_AndTheFirstEntryElsewhere()
        {
            // A provider switch selects this, so for OpenAI it must not be Astra,
            // the first - and dearest - entry.
            Assert.Equal("gpt-6.2-sol", LlmModels.DefaultModelId(LlmModels.ProviderOpenAi), "OpenAI");
            // Claude's list runs cheapest first since 2026-11-18; its default is named too.
            Assert.Equal("claude-sonnet-5-6", LlmModels.DefaultModelId(LlmModels.ProviderClaude), "Claude");
            foreach (var key in LlmModels.AllProviderKeys)
            {
                if (key == LlmModels.ProviderOpenAi || key == LlmModels.ProviderClaude) continue;
                var models = LlmModels.GetModelsForProvider(key);
                Assert.Equal(models.Length > 0 ? models[0].Id : null, LlmModels.DefaultModelId(key), key);
            }
            Assert.Equal(null, LlmModels.DefaultModelId("no-such-provider"), "unknown provider");
        }

        public static void EveryGpt6Entry_IsAReasoningModel_SentNoTemperature()
        {
            foreach (var m in LlmModels.OpenAiModels.Concat(LlmModels.OpenRouterModels.Where(x => x.Id.StartsWith("openai/", StringComparison.Ordinal))))
            {
                Assert.True(m.IsReasoningModel, m.Id + " gets the reasoning timeout");
                Assert.True(!m.SupportsTemperature, m.Id + " is sent no temperature");
            }
        }

        public static void SupersededModels_StayPriced()
        {
            foreach (var model in new[] { "gpt-6-astra", "gpt-6.1-sol", "gpt-6.2-astra", "gpt-6.1-terra", "gpt-5.6-sol", "gpt-5.6-terra", "gpt-5.6-luna", "gpt-5.4-mini" })
                Assert.True(TokenEstimator.HasPricing(model), model + " is still costed for anyone who has it saved");
        }

        public static void TheThree_ArePricedAsPublished()
        {
            Costs("gpt-6-astra", 1_000_000, 0, 0, 10.00m, "input $10/MTok");
            Costs("gpt-6-astra", 0, 0, 1_000_000, 50.00m, "output $50/MTok");
            Costs("gpt-6-astra", 0, 1_000_000, 0, 1.00m, "cached input $1/MTok (0.1x)");
            Costs("gpt-6.1-sol", 1_000_000, 0, 0, 2.00m, "input $2/MTok");
            Costs("gpt-6.1-sol", 0, 0, 1_000_000, 10.00m, "output $10/MTok");
            Costs("gpt-6.1-sol", 0, 1_000_000, 0, 0.10m, "cached input $0.10/MTok (0.05x)");
            Costs("gpt-6-luna", 1_000_000, 0, 0, 0.10m, "input $0.10/MTok");
            Costs("gpt-6-luna", 0, 0, 1_000_000, 0.50m, "output $0.50/MTok");
            Costs("gpt-6-luna", 0, 1_000_000, 0, 0.01m, "cached input $0.01/MTok (0.1x)");

            // Cache writes, which only the Responses API reports (GPT-6.1 Sol's
            // tool chat): 1.25x the input rate (OpenAI's pricing page, 2026-10-19).
            Assert.Equal(2.50m, TokenEstimator.ComputeActualCost("gpt-6.1-sol", 0, 0, 1_000_000, 0), "gpt-6.1-sol: cache write $2.50/MTok");
            Assert.Equal(12.50m, TokenEstimator.ComputeActualCost("gpt-6-astra", 0, 0, 1_000_000, 0), "gpt-6-astra: cache write $12.50/MTok");
            Assert.Equal(0.125m, TokenEstimator.ComputeActualCost("gpt-6-luna", 0, 0, 1_000_000, 0), "gpt-6-luna: cache write $0.125/MTok");
        }

        public static void TheDecemberModels_ArePricedAsPublished()
        {
            // OpenAI's model pages, checked 2026-12-12; prompts up to 272,000 tokens.
            Costs("gpt-6.3-astra", 1_000_000, 0, 0, 8.00m, "input $8/MTok");
            Costs("gpt-6.3-astra", 0, 0, 1_000_000, 40.00m, "output $40/MTok");
            Costs("gpt-6.3-astra", 0, 1_000_000, 0, 0.40m, "cached input $0.40/MTok (0.05x)");
            Costs("gpt-6.2-astra", 0, 1_000_000, 0, 0.40m, "cached input $0.40/MTok (0.05x)");
            Costs("gpt-6.2-sol", 1_000_000, 0, 0, 2.00m, "input $2/MTok");
            Costs("gpt-6.2-sol", 0, 0, 1_000_000, 10.00m, "output $10/MTok");
            Costs("gpt-6.2-sol", 0, 1_000_000, 0, 0.10m, "cached input $0.10/MTok (0.05x)");
            Costs("gpt-6.1-terra", 1_000_000, 0, 0, 1.00m, "input $1/MTok");
            Costs("gpt-6.1-terra", 0, 0, 1_000_000, 5.00m, "output $5/MTok");
            Costs("gpt-6.1-terra", 0, 1_000_000, 0, 0.05m, "cached input $0.05/MTok (0.05x)");
            Assert.Equal(10.00m, TokenEstimator.ComputeActualCost("gpt-6.3-astra", 0, 0, 1_000_000, 0), "gpt-6.3-astra: cache write $10/MTok");
            Assert.Equal(2.50m, TokenEstimator.ComputeActualCost("gpt-6.2-sol", 0, 0, 1_000_000, 0), "gpt-6.2-sol: cache write $2.50/MTok");
            Assert.Equal(1.25m, TokenEstimator.ComputeActualCost("gpt-6.1-terra", 0, 0, 1_000_000, 0), "gpt-6.1-terra: cache write $1.25/MTok");
        }

        public static void Gpt56_IsPricedAsOpenAiListsItNow()
        {
            // Off the short list, but costed for anyone who kept one. Sol's is a
            // promotional price, at least until 21 November 2026.
            Costs("gpt-5.6-sol", 1_000_000, 0, 0, 4.00m, "input $4/MTok");
            Costs("gpt-5.6-sol", 0, 0, 1_000_000, 20.00m, "output $20/MTok");
            Costs("gpt-5.6-sol", 0, 1_000_000, 0, 0.40m, "cached input $0.40/MTok (0.1x)");
            Costs("gpt-5.6-terra", 1_000_000, 0, 0, 2.00m, "input $2/MTok");
            Costs("gpt-5.6-terra", 0, 0, 1_000_000, 12.00m, "output $12/MTok");
            Costs("gpt-5.6-terra", 0, 1_000_000, 0, 0.20m, "cached input $0.20/MTok (0.1x)");
            Costs("gpt-5.6-luna", 1_000_000, 0, 0, 0.20m, "input $0.20/MTok");
            Costs("gpt-5.6-luna", 0, 0, 1_000_000, 1.20m, "output $1.20/MTok");
            Costs("gpt-5.6-luna", 0, 1_000_000, 0, 0.02m, "cached input $0.02/MTok (0.1x)");
        }

        public static void OlderOpenAiModels_KeepTheirHalfPriceCacheReads()
        {
            Costs("gpt-5.4-mini", 0, 1_000_000, 0, 0.375m, "cached input 0.5x of $0.75");
        }

        public static void ToolRules_MatchWhatEachModelAccepts()
        {
            // Not sent as plain chat through another provider, and never sent "none".
            foreach (var id in new[] { "gpt-6-astra", "openai/gpt-6-astra", "gpt-6.3-astra", "openai/gpt-6.3-astra", "gpt-6.2-astra",
                "gpt-6.2-sol", "openai/gpt-6.2-sol", "openai/gpt-6.2-sol-pro", "claude-opus-5-5" })
            {
                Assert.True(!LlmClient.RefusesToolsOnChatCompletions(id), id + " keeps its tools");
                Assert.True(!LlmClient.RequiresReasoningEffortNoneWithTools(id), id + " is not sent reasoning_effort none");
            }
            // Takes tools only with reasoning_effort "none".
            foreach (var id in new[] { "gpt-6-luna", "openai/gpt-6-luna", "gpt-6-sol", "gpt-5.6-sol", "GPT-5.6-Terra" })
            {
                Assert.True(!LlmClient.RefusesToolsOnChatCompletions(id), id + " keeps its tools");
                Assert.True(LlmClient.RequiresReasoningEffortNoneWithTools(id), id + " is sent reasoning_effort none with tools");
            }
            // Takes no tools on Chat Completions, and refuses "none".
            foreach (var id in new[] { "gpt-6.1-sol", "openai/gpt-6.1-sol", "openai/gpt-6.1-sol-pro", "gpt-6.1-terra", "openai/gpt-6.1-terra" })
            {
                Assert.True(LlmClient.RefusesToolsOnChatCompletions(id), id + " takes no tools on Chat Completions (Responses API for OpenAI direct, plain chat elsewhere)");
                Assert.True(!LlmClient.RequiresReasoningEffortNoneWithTools(id), id + " is never sent reasoning_effort none");
            }
            // On OpenAI direct: tools only on /v1/responses.
            foreach (var id in new[] { "gpt-6-astra", "gpt-6.1-sol", "gpt-6.1-terra", "gpt-6.2-sol", "gpt-6.2-astra", "gpt-6.3-astra", "GPT-6.3-Astra", "gpt-6.4-sol" })
                Assert.True(LlmClient.NeedsResponsesForTools(id), id + " sends its tools to /v1/responses");
            foreach (var id in new[] { "gpt-6-luna", "gpt-6-sol", "gpt-5.6-sol", "gpt-5.5", "gpt-4.1", "o4-mini", "", null })
                Assert.True(!LlmClient.NeedsResponsesForTools(id), (id ?? "null") + " stays on Chat Completions");
            // Every OpenAI model on the list has a way to use tools: the Responses
            // API, or effort "none". A new entry with neither fails on every chat.
            foreach (var m in LlmModels.OpenAiModels)
                Assert.True(LlmClient.NeedsResponsesForTools(m.Id) != LlmClient.RequiresReasoningEffortNoneWithTools(m.Id),
                    m.Id + " has exactly one way to use tools");
            Assert.True(!LlmClient.RefusesToolsOnChatCompletions(null), "no model, no change");
            Assert.True(!LlmClient.RequiresReasoningEffortNoneWithTools(null), "no model, no change");
        }
    }
}
