using System;
using System.Linq;

namespace Supervertaler.Core.Tests
{
    /// <summary>
    /// The Gemini short list and its prices, as Google's pages give them (Argon
    /// checked 2026-10-29; Carbon, Argon's retirement and 3.8 Flash's January
    /// price 2026-12-12). Where a price is about to rise, the list carries the
    /// later one, so the figures err high.
    /// </summary>
    [Tests]
    internal static class GeminiPricingTests
    {
        private static void Costs(string model, int regular, int read, int write, int output, decimal expected, string what) =>
            Assert.Equal(expected, TokenEstimator.ComputeActualCost(model, regular, read, write, output), model + ": " + what);

        public static void TheShortList_IsFlashFlashLiteAndCarbon()
        {
            Assert.True(LlmModels.GeminiModels.Select(m => m.Id).SequenceEqual(new[] { "gemini-3.8-flash", "gemini-3.5-flash-lite", "gemini-4-carbon" }),
                "3.8 Flash, 3.5 Flash-Lite, 4 Carbon: " + string.Join(", ", LlmModels.GeminiModels.Select(m => m.Id)));
            Assert.Equal("gemini-3.8-flash", LlmModels.DefaultModelId(LlmModels.ProviderGemini), "the default stays 3.8 Flash");
            Assert.True(LlmModels.OpenRouterModels.Any(m => m.Id == "google/gemini-4-carbon"), "Carbon is on the OpenRouter list");
            Assert.True(!LlmModels.OpenRouterModels.Any(m => m.Id == "google/gemini-4-argon"), "Argon has left the OpenRouter list");
            Assert.True(!LlmModels.OpenRouterModels.Any(m => m.Id == "google/gemini-3.1-pro-preview"), "3.1 Pro has left the OpenRouter list");
        }

        public static void Gemini31Pro_StaysPriced()
        {
            Assert.True(TokenEstimator.HasPricing("gemini-3.1-pro-preview"), "gemini-3.1-pro-preview is still costed for anyone who has it saved");
        }

        public static void Carbon_IsPricedAsPublished()
        {
            Costs("gemini-4-carbon", 1_000_000, 0, 0, 0, 4.00m, "input $4/MTok");
            Costs("gemini-4-carbon", 0, 0, 0, 1_000_000, 20.00m, "output $20/MTok");
            Costs("gemini-4-carbon", 0, 1_000_000, 0, 0, 0.20m, "cache read $0.20/MTok (0.05x)");
        }

        public static void Flash38_IsPricedAtItsJanuaryRate()
        {
            // $0.75/$3.75 until 31 Dec 2026, $1.50/$7.50 from 1 Jan 2027.
            Costs("gemini-3.8-flash", 1_000_000, 0, 0, 0, 1.50m, "input $1.50/MTok");
            Costs("gemini-3.8-flash", 0, 0, 0, 1_000_000, 7.50m, "output $7.50/MTok");
        }

        public static void Argon_IsPricedAtItsDecemberRate()
        {
            Costs("gemini-4-argon", 1_000_000, 0, 0, 0, 4.00m, "input $4/MTok");
            Costs("gemini-4-argon", 0, 0, 0, 1_000_000, 20.00m, "output $20/MTok");
        }

        public static void ArgonCacheReads_AreCostedAt95PercentOff()
        {
            // Google: $0.10 against $2 now, $0.20 against $4 from 1 Dec - 0.05x either way.
            Costs("gemini-4-argon", 0, 1_000_000, 0, 0, 0.20m, "cache read $0.20/MTok (0.05x)");
        }

        public static void Gemini3CacheReads_AreCostedAtATenth()
        {
            // Google's pricing page, checked 2026-11-15: context caching at a tenth of input.
            Costs("gemini-3.8-flash", 0, 1_000_000, 0, 0, 0.15m, "3.8 Flash cache read $0.15/MTok from 1 Jan 2027 (0.1x)");
            Costs("gemini-3.5-flash-lite", 0, 1_000_000, 0, 0, 0.03m, "3.5 Flash-Lite cache read $0.03/MTok (0.1x)");
            Costs("gemini-3.1-flash-lite", 0, 1_000_000, 0, 0, 0.025m, "3.1 Flash-Lite cache read $0.025/MTok (0.1x)");
            Costs("gemini-3.1-pro-preview", 0, 1_000_000, 0, 0, 0.20m, "3.1 Pro cache read $0.20/MTok (0.1x)");
        }
    }
}
