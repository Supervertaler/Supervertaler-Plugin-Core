using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;

namespace Supervertaler.Core
{
    /// <summary>
    /// The canonical LLM price list (USD per 1,000,000 tokens), shared verbatim
    /// with Supervertaler Workbench. Resolution order:
    ///   1. &lt;home&gt;/Supervertaler/pricing.json — the shared user override.
    ///      Edit this one file to re-price BOTH Supervertaler products at once.
    ///   2. the pricing.json embedded in this assembly (bundled default).
    ///   3. a minimal hardcoded table — used only if both above fail to load,
    ///      so cost estimation never throws.
    /// Loaded once on first use. Cache-discount multipliers live in
    /// TokenEstimator (they are per-provider, not per-model).
    ///
    /// <para>The same file may carry an <c>"mt"</c> section: machine-translation
    /// engines' list prices, USD per 1,000,000 CHARACTERS, not tokens
    /// (<see cref="MtPerMillion"/>). Workbench reads only <c>"models"</c> and
    /// ignores it.</para>
    /// </summary>
    public static class PricingTable
    {
        [DataContract]
        private class PricingFile
        {
            [DataMember(Name = "version")] public string Version { get; set; }
            [DataMember(Name = "models")] public Dictionary<string, ModelPrice> Models { get; set; }
            [DataMember(Name = "mt")] public Dictionary<string, decimal> Mt { get; set; }
        }

        [DataContract]
        private class ModelPrice
        {
            [DataMember(Name = "input")] public decimal Input { get; set; }
            [DataMember(Name = "output")] public decimal Output { get; set; }
        }

        private static readonly Dictionary<string, (decimal input, decimal output)> _prices = Load();

        /// <summary>
        /// The dearest input rate and the dearest output rate in the list, per
        /// 1M tokens - taken separately, so they may come from two models. What
        /// a model missing from the list is priced at when only an upper bound
        /// can be given (<see cref="TokenEstimator.CostCeiling"/>).
        /// </summary>
        public static (decimal input, decimal output) Dearest { get; } = FindDearest(_prices);

        private static (decimal, decimal) FindDearest(Dictionary<string, (decimal input, decimal output)> prices)
        {
            decimal input = 0m, output = 0m;
            foreach (var rates in prices.Values)
            {
                if (rates.input > input) input = rates.input;
                if (rates.output > output) output = rates.output;
            }
            return (input, output);
        }

        /// <summary>Look up (input, output) per-1M rates for a model id. False if unknown.</summary>
        public static bool TryGet(string model, out (decimal input, decimal output) rates)
        {
            if (!string.IsNullOrEmpty(model) && _prices.TryGetValue(model, out rates))
                return true;
            rates = (0m, 0m);
            return false;
        }

        private static readonly Dictionary<string, decimal> _mtPrices = LoadMt();

        /// <summary>
        /// A machine-translation engine's list price, USD per million characters; 0
        /// for anything else. The first file with an <c>"mt"</c> section decides
        /// (override, then bundled); without one, the prices below.
        /// </summary>
        public static decimal MtPerMillion(string engine) =>
            !string.IsNullOrEmpty(engine) && _mtPrices.TryGetValue(engine.Trim(), out var price) ? price : 0m;

        private static Dictionary<string, decimal> LoadMt()
        {
            foreach (var open in new Func<Stream>[] { OpenOverride, OpenBundled })
            {
                try
                {
                    using (var s = open())
                    {
                        var file = Read(s);
                        if (file?.Mt != null && file.Mt.Count > 0)
                            return new Dictionary<string, decimal>(file.Mt, StringComparer.OrdinalIgnoreCase);
                    }
                }
                catch { /* the next one */ }
            }

            // Read from the vendors' pages on 30 Oct 2026 (docs/design/mt-engines.md
            // §11): DeepL's Growth price for characters beyond the plan, Google's NMT
            // above its free 500,000 a month, Microsoft's S1 standard translation.
            return new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase)
            {
                { MachineTranslation.DeepL, 27.50m },
                { MachineTranslation.Google, 20.00m },
                { MachineTranslation.Microsoft, 10.00m },
            };
        }

        private static Stream OpenOverride()
        {
            var path = Path.Combine(SupervertalerPaths.Root, "pricing.json");
            return File.Exists(path) ? File.OpenRead(path) : null;
        }

        private static Stream OpenBundled()
        {
            var asm = Assembly.GetExecutingAssembly();
            foreach (var n in asm.GetManifestResourceNames())
                if (n.EndsWith("pricing.json", StringComparison.OrdinalIgnoreCase))
                    return asm.GetManifestResourceStream(n);
            return null;
        }

        private static PricingFile Read(Stream s)
        {
            if (s == null) return null;
            var serSettings = new DataContractJsonSerializerSettings { UseSimpleDictionaryFormat = true };
            return (PricingFile)new DataContractJsonSerializer(typeof(PricingFile), serSettings).ReadObject(s);
        }

        private static Dictionary<string, (decimal, decimal)> Load()
        {
            // 1. Shared user override (re-prices Trados AND Workbench in one place).
            try
            {
                var overridePath = Path.Combine(SupervertalerPaths.Root, "pricing.json");
                if (File.Exists(overridePath))
                {
                    using (var fs = File.OpenRead(overridePath))
                    {
                        var parsed = Parse(fs);
                        if (parsed != null && parsed.Count > 0) return parsed;
                    }
                }
            }
            catch { /* fall through to bundled */ }

            // 2. Bundled embedded resource (the default canonical list).
            try
            {
                var asm = Assembly.GetExecutingAssembly();
                string resName = null;
                foreach (var n in asm.GetManifestResourceNames())
                {
                    if (n.EndsWith("pricing.json", StringComparison.OrdinalIgnoreCase)) { resName = n; break; }
                }
                if (resName != null)
                {
                    using (var s = asm.GetManifestResourceStream(resName))
                    {
                        var parsed = Parse(s);
                        if (parsed != null && parsed.Count > 0) return parsed;
                    }
                }
            }
            catch { /* fall through to hardcoded safety net */ }

            // 3. Minimal safety net — only reached if both files fail to load.
            return new Dictionary<string, (decimal, decimal)>(StringComparer.OrdinalIgnoreCase)
            {
                // GPT-6.3 Astra, 6.2 Astra, 6.2 Sol and 6.1 Terra as OpenAI's
                // model pages gave them on 2026-12-12 (prompts up to 272,000 tokens).
                { "gpt-6.3-astra", (8.00m, 40.00m) },
                { "gpt-6.2-astra", (8.00m, 40.00m) },
                { "gpt-6.2-sol", (2.00m, 10.00m) },
                { "gpt-6.1-terra", (1.00m, 5.00m) },
                { "gpt-6-astra", (10.00m, 50.00m) },
                { "gpt-6.1-sol", (2.00m, 10.00m) },
                { "gpt-6-luna", (0.10m, 0.50m) },
                // GPT-5.6 as OpenAI's model pages gave it on 2026-10-07. Sol's is
                // a promotional price, "available at least through November 21,
                // 2026", with no word on what follows: check it after that date.
                { "gpt-5.6-sol", (4.00m, 20.00m) },
                { "gpt-5.6-terra", (2.00m, 12.00m) },
                { "gpt-5.6-luna", (0.20m, 1.20m) },
                { "gpt-5.5", (5.00m, 30.00m) },
                { "gpt-5.4-mini", (0.75m, 4.50m) },
                { "claude-fable-5-2", (8.00m, 40.00m) },
                { "claude-fable-5-1", (10.00m, 50.00m) },
                { "claude-fable-5", (10.00m, 50.00m) },
                { "claude-opus-5-6", (4.00m, 20.00m) },
                { "claude-opus-5-5", (4.00m, 20.00m) },
                { "claude-opus-5", (5.00m, 25.00m) },
                { "claude-opus-4-8", (5.00m, 25.00m) },
                { "claude-sonnet-5-6", (2.00m, 10.00m) },
                { "claude-sonnet-5-5", (2.00m, 10.00m) },
                { "claude-sonnet-5", (2.00m, 10.00m) },
                { "claude-sonnet-4-6", (3.00m, 15.00m) },
                { "claude-haiku-5-5", (0.10m, 0.50m) },
                { "claude-haiku-4-5-20251001", (1.00m, 5.00m) },
                { "gemini-3.1-flash-lite", (0.25m, 1.50m) },
                // 3.8 Flash at its price from 1 Jan 2027, $0.75/$3.75 until then
                // (Google's model page, checked 2026-12-12): for the rest of
                // December its costs show at twice the bill, an estimate that errs
                // high, as Argon's did in November.
                { "gemini-3.8-flash", (1.50m, 7.50m) },
                // 3.6 Flash, which 3.5 Flash and 3 Flash Preview route to, doubles
                // on 1 Jan 2027 as 3.8 Flash does (pricing page, checked 2026-12-17).
                // A request for 3.5 Flash is billed as 3.6 Flash, so it is priced
                // the same (it is kept as 3.5 for its thinking level, RetiredModels).
                { "gemini-3.6-flash", (1.50m, 7.50m) },
                { "gemini-3.5-flash", (1.50m, 7.50m) },
                { "gemini-3.5-flash-lite", (0.30m, 2.50m) },
                { "gemini-3.1-pro-preview", (2.00m, 12.00m) },
                // Argon's price from 1 Dec 2026, and Carbon's, which Argon routes
                // to from 15 Dec (Google's model pages, checked 2026-12-12).
                { "gemini-4-argon", (4.00m, 20.00m) },
                { "gemini-4-carbon", (4.00m, 20.00m) },
            };
        }

        private static Dictionary<string, (decimal, decimal)> Parse(Stream s)
        {
            if (s == null) return null;
            var file = Read(s);
            var dict = new Dictionary<string, (decimal, decimal)>(StringComparer.OrdinalIgnoreCase);
            if (file?.Models != null)
            {
                foreach (var kv in file.Models)
                {
                    if (kv.Key != null && kv.Value != null)
                        dict[kv.Key] = (kv.Value.Input, kv.Value.Output);
                }
            }
            return dict;
        }
    }
}
