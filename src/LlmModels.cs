using System;
using System.Collections.Generic;

namespace Supervertaler.Core
{
    public enum LlmProvider
    {
        OpenAi,
        Claude,
        Gemini,
        Grok,
        Mistral,
        DeepSeek,
        OpenRouter,
        Ollama,
        CustomOpenAi
    }

    public class LlmModelInfo
    {
        public string Id { get; set; }
        public string DisplayName { get; set; }
        public string Description { get; set; }
        public LlmProvider Provider { get; set; }
        public bool IsReasoningModel { get; set; }

        /// <summary>
        /// Whether the model accepts a custom "temperature" value. Some models
        /// (e.g. GPT-5.5) only accept the API default and 400 if any explicit
        /// temperature is sent, so the request builder must omit it. Defaults
        /// to true; set false only for models that reject custom temperatures.
        /// </summary>
        public bool SupportsTemperature { get; set; } = true;

        /// <summary>
        /// Gemini only: the thinkingLevel to send, or null to send none and take
        /// Google's default. Gemini 3.x models reason before they answer and bill
        /// that reasoning at the output rate, which for a translation - one short
        /// answer - costs far more than the answer: on 21 Oct 2026 Gemini 3.8 Flash
        /// spent 718 hidden tokens on a 21-token translation, and 3.1 Pro 1,070.
        /// The lowest level a model accepts differs - "minimal" is a 400 on 3.8
        /// Flash and 3.1 Pro, whose lowest is "low" - so each Gemini model states
        /// its own, and a model added to the list has to decide.
        /// </summary>
        public string GeminiThinkingLevel { get; set; }
        public int DefaultTimeoutMs { get; set; } = 120_000;
        public int DefaultMaxTokens { get; set; } = 16384;
    }

    /// <summary>
    /// Static catalog of all supported LLM models and provider metadata.
    /// Mirrors Python Supervertaler's model definitions in modules/llm_clients.py.
    /// </summary>
    public static class LlmModels
    {
        // Provider key strings – match Python Supervertaler and JSON settings
        public const string ProviderOpenAi = "openai";
        public const string ProviderClaude = "claude";
        public const string ProviderGemini = "gemini";
        public const string ProviderOllama = "ollama";
        public const string ProviderGrok = "grok";
        public const string ProviderMistral = "mistral";
        public const string ProviderDeepSeek = "deepseek";
        public const string ProviderOpenRouter = "openrouter";
        public const string ProviderCustomOpenAi = "custom_openai";

        // The OpenAI model a new installation starts on. Named, not taken from the
        // list's position: the list below is ordered by price, most capable
        // first, so its first entry is not the one to recommend.
        public const string DefaultOpenAiModelId = "gpt-6.2-sol";

        // The Claude model a new installation starts on. Named for the same
        // reason: since 18 Nov 2026 the Claude list runs cheapest first, so that
        // Haiku is there for small mechanical requests (FuzzyFixer and the like),
        // and its first entry is not the one to translate with.
        public const string DefaultClaudeModelId = "claude-sonnet-5-6";

        // OpenAI's tiers, most capable to cheapest: the flagship, the balanced
        // model and the budget one OpenAI names as its starting points
        // (developers.openai.com/api/docs/models, checked 2026-12-12: "use GPT-6.3
        // Astra ... Choose GPT-6.2 Sol to balance intelligence and cost, or GPT-6
        // Luna for cost-sensitive, high-volume workloads"). The same three-tier
        // choice Michael made on 2026-10-07; GPT-6.1 Terra ($1/$5), OpenAI's
        // fourth flagship card, is priced but not listed. All 1.05M context,
        // 128k max output, reasoning models that are sent no temperature.
        // Superseded models leave this list but not the price list: anyone with
        // GPT-6 Astra, GPT-6.1 Sol or a GPT-5.6 saved keeps it - it shows in the
        // custom model ID field and still works - and is still costed. A model
        // OpenAI has shut down is moved on instead (RetiredModels).
        //
        // They differ in how the tool-using chat can reach them (see LlmClient):
        // 6.3 Astra and 6.2 Sol only on /v1/responses, Luna on
        // /v1/chat/completions with reasoning_effort "none".
        public static readonly LlmModelInfo[] OpenAiModels =
        {
            new LlmModelInfo
            {
                Id = "gpt-6.3-astra", DisplayName = "GPT-6.3 Astra",
                Description = "Premium – OpenAI's most capable model ($8/$40; more on prompts over 272,000 tokens), 1M context. For the hardest work when cost is secondary",
                Provider = LlmProvider.OpenAi,
                SupportsTemperature = false,
                IsReasoningModel = true
            },
            new LlmModelInfo
            {
                Id = "gpt-6.2-sol", DisplayName = "GPT-6.2 Sol",
                Description = "Recommended – OpenAI's balance of quality and cost ($2/$10), 1M context",
                Provider = LlmProvider.OpenAi,
                SupportsTemperature = false,
                IsReasoningModel = true
            },
            new LlmModelInfo
            {
                Id = "gpt-6-luna", DisplayName = "GPT-6 Luna",
                Description = "Budget – $0.10/$0.50 per 1M tokens, for high-volume work where cost matters most",
                Provider = LlmProvider.OpenAi,
                SupportsTemperature = false,
                IsReasoningModel = true
            }
        };

        // The newest Haiku, Sonnet, Opus and Fable, cheapest first (Michael,
        // 2026-11-18; Haiku 5.5 added for the plugins' Light tasks. Until then:
        // Sonnet, Opus and Fable, 2026-09-28). The default for a new install is
        // DefaultClaudeModelId, not the first entry. Checked against Anthropic's
        // own model list and pricing page on 2026-12-21. Superseded models leave
        // this list but not the price list: anyone with one saved keeps it - a
        // model missing from here shows in the custom model ID field and still
        // works - and their runs are still costed. So Sonnet 5.5 and Opus 5.5
        // (superseded by 5.6, same prices, released 2026-12-21), Sonnet 5 (superseded by
        // Sonnet 5.5, same price, released 2026-09-28), Opus 5 (by Opus 5.5,
        // 2026-09-24) and Haiku 4.5 (out of the short list, same day as Sonnet
        // 5.5) all still run, and so does Fable 5.1 (by Fable 5.2, released
        // 2026-11-10, at $8/$40 against 5.1's $10/$50).
        public static readonly LlmModelInfo[] ClaudeModels =
        {
            new LlmModelInfo
            {
                Id = "claude-haiku-5-5", DisplayName = "Claude Haiku 5.5",
                Description = "Budget – Anthropic's smallest and fastest ($0.10/$0.50; five times that on prompts over 100,000 tokens). For small mechanical requests rather than whole documents",
                Provider = LlmProvider.Claude
            },
            new LlmModelInfo
            {
                Id = "claude-sonnet-5-6", DisplayName = "Claude Sonnet 5.6",
                Description = "Recommended – newest Sonnet, near-Opus quality at Sonnet cost ($2/$10), 1M context",
                Provider = LlmProvider.Claude
            },
            new LlmModelInfo
            {
                Id = "claude-opus-5-6", DisplayName = "Claude Opus 5.6",
                Description = "Premium – Anthropic's newest Opus ($4/$20), 1M context. Top choice for hard legal/technical work",
                Provider = LlmProvider.Claude
            },
            new LlmModelInfo
            {
                Id = "claude-fable-5-2", DisplayName = "Claude Fable 5.2",
                Description = "Maximum capability – Anthropic's most capable model ($8/$40), always-on reasoning at double Opus pricing; for the hardest legal/technical work when cost is secondary",
                Provider = LlmProvider.Claude
            }
        };

        // Short list re-judged 2026-09-06 against Google's pricing page: the newest of
        // each tier, superseded models dropped (3.5 Flash costs twice 3.8 Flash; 3.1
        // Flash-Lite and 2.5 Pro are generations behind). Gemma is out: Google hosts it
        // on the free tier only - paid tier "not available" - so a batch on a paid key
        // hits the rate limits; it lives under Ollama, where open weights belong.
        // Gemini 4 Argon, stable since 2026-10-13, took 3.1 Pro (Preview)'s place as
        // the top pick on 2026-10-29 (Michael); 3.1 Pro stays priced, so anyone with
        // it saved keeps it. Google deprecated Argon in turn: from 2026-12-15 its
        // requests route to Gemini 4 Carbon at Carbon's rates, the same $4/$20
        // (aistudio.google.com/docs/deprecations, checked 2026-12-12), so Carbon
        // takes its place and a saved Argon moves to it (RetiredModels).
        public static readonly LlmModelInfo[] GeminiModels =
        {
            new LlmModelInfo
            {
                Id = "gemini-3.8-flash", DisplayName = "Gemini 3.8 Flash",
                Description = "Recommended – strong quality at $0.75/$3.75 per 1M tokens until 31 Dec 2026, $1.50/$7.50 from 1 Jan 2027, 1M context",
                Provider = LlmProvider.Gemini,
                GeminiThinkingLevel = "low"
            },
            new LlmModelInfo
            {
                Id = "gemini-3.5-flash-lite", DisplayName = "Gemini 3.5 Flash-Lite",
                Description = "Budget – $0.30/$2.50 per 1M tokens, for high-volume work where cost matters most",
                Provider = LlmProvider.Gemini,
                GeminiThinkingLevel = "minimal"
            },
            new LlmModelInfo
            {
                Id = "gemini-4-carbon", DisplayName = "Gemini 4 Carbon",
                Description = "Top quality – Google's strongest reasoning model, $4/$20 per 1M tokens, 1M context",
                Provider = LlmProvider.Gemini,
                // Its lowest level, as on Argon before it: Carbon takes low, medium
                // (its default) and high, and "minimal" is not accepted on any
                // Gemini 4 model (model page and thinking guide, checked 2026-12-12).
                GeminiThinkingLevel = "low"
            }
        };

        // "mistral-large" is the alias Mistral's Large 4 page gives
        // (docs.mistral.ai/models/mistral-large-4-0, checked 2026-12-17); the page
        // no longer names "mistral-large-latest", so a saved one moves to it
        // (RetiredModels). Small 4's page still lists "mistral-small-latest".
        public static readonly LlmModelInfo[] MistralModels =
        {
            new LlmModelInfo
            {
                Id = "mistral-large", DisplayName = "Mistral Large",
                Description = "Flagship – best quality, ideal for complex translation tasks",
                Provider = LlmProvider.Mistral
            },
            new LlmModelInfo
            {
                Id = "mistral-small-latest", DisplayName = "Mistral Small",
                Description = "Fast and cost-effective – great for large batch jobs",
                Provider = LlmProvider.Mistral
            }
        };

        public static readonly LlmModelInfo[] DeepSeekModels =
        {
            new LlmModelInfo
            {
                Id = "deepseek-v4-pro", DisplayName = "DeepSeek V4 Pro",
                Description = "Flagship – top-tier reasoning and multilingual quality",
                Provider = LlmProvider.DeepSeek
            },
            new LlmModelInfo
            {
                // DeepSeek's own name for its Flash model, served by V4.1-Flash;
                // "deepseek-v4-flash" is a legacy name for a retired model
                // (api-docs.deepseek.com/quick_start/pricing, checked 2026-12-12).
                // Both think by default, as V4 Flash did, so nothing else changes.
                Id = "deepseek-flash", DisplayName = "DeepSeek Flash (V4.1)",
                Description = "Fast and cost-effective – great for high-volume translation",
                Provider = LlmProvider.DeepSeek
            }
        };

        public static readonly LlmModelInfo[] OllamaModels =
        {
            new LlmModelInfo
            {
                Id = "translategemma:12b", DisplayName = "TranslateGemma 12B",
                Description = "Best translation quality/size ratio (12 GB RAM)",
                Provider = LlmProvider.Ollama
            },
            new LlmModelInfo
            {
                // A mixture of experts: about 4 of its 26 billion parameters work on
                // each token, so it runs on a computer without a graphics card.
                Id = "gemma4:26b-a4b", DisplayName = "Gemma 4 26B",
                Description = "Best quality in our tests, but slower (24 GB RAM)",
                Provider = LlmProvider.Ollama
            },
            new LlmModelInfo
            {
                Id = "translategemma:4b", DisplayName = "TranslateGemma 4B",
                Description = "Lightweight translation model (6 GB RAM)",
                Provider = LlmProvider.Ollama
            },
            new LlmModelInfo
            {
                Id = "qwen3:14b", DisplayName = "Qwen 3 14B",
                Description = "General-purpose, 100+ languages (10 GB RAM)",
                Provider = LlmProvider.Ollama
            },
            new LlmModelInfo
            {
                Id = "aya-expanse:8b", DisplayName = "Aya Expanse 8B",
                Description = "Top Dutch support, high fidelity (8 GB RAM)",
                Provider = LlmProvider.Ollama
            }
        };

        public static readonly LlmModelInfo[] GrokModels =
        {
            new LlmModelInfo
            {
                Id = "grok-4.3", DisplayName = "Grok 4.3",
                Description = "xAI's latest flagship – fast and capable",
                Provider = LlmProvider.Grok
            }
        };

        // The direct short lists' current models under one key, then open-weight
        // models offered here only. IDs checked against openrouter.ai/api/v1/models
        // on 2026-10-02, the GPT-6 ones on 2026-10-07, Gemini 4 Argon on 2026-10-29,
        // and every one again on 2026-12-12, when GPT-6.3 Astra, GPT-6.2 Sol,
        // Gemini 4 Carbon and DeepSeek V4.1 Flash came in and Qwen 3.8 27B (Free)
        // left: OpenRouter no longer lists its free route (WithdrawnModels).
        // Claude Sonnet 5.6 and Opus 5.6 checked there on 2026-12-21.
        // Superseded entries (Claude Sonnet 5.5, Opus 5.5, Sonnet 5 and Opus 5, GPT-5.5, GPT-5.6, GPT-5.4
        // Mini, Gemini 3 Flash, Gemini 3.1 Pro)
        // left the list but not the price list, so anyone with one saved keeps it. Qwen 3.6 Plus (Free) left because OpenRouter withdrew it:
        // choosing it failed.
        public static readonly LlmModelInfo[] OpenRouterModels =
        {
            new LlmModelInfo
            {
                Id = "anthropic/claude-sonnet-5.6", DisplayName = "Claude Sonnet 5.6",
                Description = "Recommended – newest Sonnet, near-Opus quality at Sonnet cost, 1M context",
                Provider = LlmProvider.OpenRouter
            },
            new LlmModelInfo
            {
                Id = "anthropic/claude-opus-5.6", DisplayName = "Claude Opus 5.6",
                Description = "Premium – Anthropic's newest Opus, 1M context. Top choice for hard legal/technical work",
                Provider = LlmProvider.OpenRouter
            },
            new LlmModelInfo
            {
                Id = "anthropic/claude-fable-5.2", DisplayName = "Claude Fable 5.2",
                Description = "Maximum capability – Anthropic's most capable model, at double Opus pricing",
                Provider = LlmProvider.OpenRouter
            },
            // The GPT-6 routes reach the same reasoning models as the direct ones,
            // so they need the same flags: no custom temperature, long timeout.
            new LlmModelInfo
            {
                Id = "openai/gpt-6.3-astra", DisplayName = "GPT-6.3 Astra",
                Description = "OpenAI's most capable model, 1M context. For the hardest work when cost is secondary",
                Provider = LlmProvider.OpenRouter,
                SupportsTemperature = false,
                IsReasoningModel = true
            },
            new LlmModelInfo
            {
                Id = "openai/gpt-6.2-sol", DisplayName = "GPT-6.2 Sol",
                Description = "OpenAI's balance of quality and cost, 1M context",
                Provider = LlmProvider.OpenRouter,
                SupportsTemperature = false,
                IsReasoningModel = true
            },
            new LlmModelInfo
            {
                Id = "openai/gpt-6-luna", DisplayName = "GPT-6 Luna",
                Description = "OpenAI's cheapest – for high-volume work",
                Provider = LlmProvider.OpenRouter,
                SupportsTemperature = false,
                IsReasoningModel = true
            },
            new LlmModelInfo
            {
                Id = "google/gemini-3.8-flash", DisplayName = "Gemini 3.8 Flash",
                Description = "Google's newest Flash – strong quality at low cost, 1M context",
                Provider = LlmProvider.OpenRouter
            },
            new LlmModelInfo
            {
                Id = "google/gemini-4-carbon", DisplayName = "Gemini 4 Carbon",
                Description = "Google's strongest reasoning model, 1M context",
                Provider = LlmProvider.OpenRouter
            },
            new LlmModelInfo
            {
                Id = "google/gemma-4-31b-it", DisplayName = "Gemma 4 31B",
                Description = "Open-source – strong multilingual quality, 256K context",
                Provider = LlmProvider.OpenRouter
            },
            new LlmModelInfo
            {
                Id = "google/gemma-4-26b-a4b-it", DisplayName = "Gemma 4 26B MoE",
                Description = "Open-source – near-31B quality at a fraction of the cost",
                Provider = LlmProvider.OpenRouter
            },
            new LlmModelInfo
            {
                Id = "mistralai/mistral-small-2603", DisplayName = "Mistral Small 4",
                Description = "Very fast and cheap – good multilingual support",
                Provider = LlmProvider.OpenRouter
            },
            new LlmModelInfo
            {
                Id = "deepseek/deepseek-v4-pro", DisplayName = "DeepSeek V4 Pro",
                Description = "DeepSeek flagship – strong multilingual, competitive pricing",
                Provider = LlmProvider.OpenRouter
            },
            // The unpinned route, which follows DeepSeek's newest V4.1 Flash
            // (1214 on 2026-12-17), as the direct "deepseek-flash" does; the
            // dated "-1017" route stays on the October model.
            new LlmModelInfo
            {
                Id = "deepseek/deepseek-v4.1-flash", DisplayName = "DeepSeek V4.1 Flash",
                Description = "DeepSeek fast – great for high-volume translation",
                Provider = LlmProvider.OpenRouter
            }
        };

        /// <summary>
        /// Model ids the provider has shut down or is about to, and what each
        /// moves to: the provider's own named replacement wherever it names one.
        /// Superseded models that still answer are NOT here - they stay priced and
        /// keep working (see the lists above). Only an id that fails, or that the
        /// provider now quietly routes elsewhere, is moved on, so that a saved
        /// setting never turns into an error. Each entry names its source page.
        /// </summary>
        public static readonly IReadOnlyDictionary<string, string> RetiredModels =
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                // Google, aistudio.google.com/docs/deprecations, checked 2026-12-12:
                // both shut down on 2026-12-01 and route to these; Argon routes to
                // Carbon from 2026-12-15, at the same rates.
                ["gemini-2.5-pro"] = "gemini-3.8-flash",
                ["gemini-2.5-flash"] = "gemini-3.5-flash-lite",
                ["gemini-4-argon"] = "gemini-4-carbon",
                // OpenRouter lists neither 2.5 model any more (api/v1/models,
                // 2026-12-12); Argon follows Google.
                ["google/gemini-2.5-pro"] = "google/gemini-3.8-flash",
                ["google/gemini-2.5-flash"] = "google/gemini-3.5-flash-lite",
                ["google/gemini-4-argon"] = "google/gemini-4-carbon",
                // OpenAI, developers.openai.com/api/docs/deprecations, checked
                // 2026-12-12: shut down on 2026-12-11, with these as replacements.
                ["gpt-5"] = "gpt-6.2-sol",
                ["gpt-5-mini"] = "gpt-6.1-terra",
                // OpenAI, same page, checked 2026-12-17: o4-mini shut down on
                // 2026-10-23; the GPT-4.1 and GPT-4o models shut down on
                // 2027-01-14. Moved now, ahead of that date (Michael, 2026-12-17),
                // to OpenAI's named replacement.
                ["o4-mini"] = "gpt-5.6-terra",
                ["gpt-4.1"] = "gpt-6-luna",
                ["gpt-4.1-mini"] = "gpt-6-luna",
                ["gpt-4o"] = "gpt-6-luna",
                ["gpt-4o-mini"] = "gpt-6-luna",
                // Anthropic, platform.claude.com/docs/en/about-claude/model-deprecations,
                // checked 2026-12-21: Sonnet 4.5 retired on 2026-11-30 (requests
                // fail), Opus 4.5 retires on 2027-01-22; these are its named
                // replacements. The dated and undated ids are the same model.
                ["claude-sonnet-4-5"] = "claude-sonnet-5-6",
                ["claude-sonnet-4-5-20250929"] = "claude-sonnet-5-6",
                ["claude-opus-4-5"] = "claude-opus-5-6",
                ["claude-opus-4-5-20251101"] = "claude-opus-5-6",
                // Google, deprecations page, checked 2026-12-17: these already
                // route to the model named, so the move only makes the setting
                // say what answers. Not 3.5 Flash, which Google routes to 3.6
                // Flash too (Michael, 2026-12-17): 3.5 is sent thinking level
                // "minimal" (LlmClient.GeminiThinkingLevelFor), 3.6 has none
                // checked, so moving it would think at Google's default and
                // bill for it. Sent as 3.5, it keeps "minimal". 3 Flash Preview
                // has no level either way, so its move costs nothing.
                ["gemini-3.7-flash"] = "gemini-3.8-flash",
                ["gemini-3-flash-preview"] = "gemini-3.6-flash",
                // DeepSeek, quick_start/pricing, checked 2026-12-12: "deepseek-v4-flash"
                // is a legacy name for a retired model, still accepted for now.
                ["deepseek-v4-flash"] = "deepseek-flash",
                // Mistral's Large 4 page names "mistral-large", not "-latest"
                // (see MistralModels).
                ["mistral-large-latest"] = "mistral-large",
            };

        /// <summary>
        /// Model ids the provider has withdrawn with nothing to move them to: a
        /// request for one fails, and its error says why and that another model
        /// must be chosen (<see cref="WithdrawnModelNotice"/>). Not moved on
        /// silently: the nearest model costs money where this one was free
        /// (Michael, 2026-12-17). Never for Ollama or a custom endpoint.
        /// </summary>
        public static readonly IReadOnlyDictionary<string, string> WithdrawnModels =
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                // OpenRouter no longer lists the free route (api/v1/models,
                // 2026-12-12 and 2026-12-17). The paid route of the same model
                // costs $0.45/$3.00 (2026-12-17).
                ["qwen/qwen3.8-27b:free"] = "OpenRouter has withdrawn the free Qwen 3.8 27B model (qwen/qwen3.8-27b:free).",
            };

        /// <summary>
        /// The sentence that explains a withdrawn model, followed by what to do;
        /// null when the id is not withdrawn, or for Ollama or a custom endpoint.
        /// Stateless.
        /// </summary>
        public static string WithdrawnModelNotice(string providerKey, string modelId)
        {
            if (string.IsNullOrEmpty(modelId)) return null;
            if (providerKey == ProviderOllama || providerKey == ProviderCustomOpenAi) return null;
            return WithdrawnModels.TryGetValue(modelId.Trim(), out var why)
                ? why + " It is no longer available: choose another model in the AI settings."
                : null;
        }

        /// <summary>
        /// The id to send for a saved or requested model: its replacement when the
        /// provider has retired it (<see cref="RetiredModels"/>), otherwise the id
        /// as given. Never for Ollama or a custom endpoint: there the id names
        /// whatever the user's own server calls a model (an Azure deployment may
        /// well be called "gpt-5"), not the vendor's retired one. Null and empty
        /// pass through. Stateless.
        /// </summary>
        public static string CurrentModelId(string providerKey, string modelId)
        {
            if (string.IsNullOrEmpty(modelId)) return modelId;
            if (providerKey == ProviderOllama || providerKey == ProviderCustomOpenAi) return modelId;
            return RetiredModels.TryGetValue(modelId.Trim(), out var replacement) ? replacement : modelId;
        }

        /// <summary>
        /// Returns the model array for a given provider key string.
        /// </summary>
        public static LlmModelInfo[] GetModelsForProvider(string providerKey)
        {
            switch (providerKey)
            {
                case ProviderOpenAi: return OpenAiModels;
                case ProviderClaude: return ClaudeModels;
                case ProviderGemini: return GeminiModels;
                case ProviderGrok: return GrokModels;
                case ProviderMistral: return MistralModels;
                case ProviderDeepSeek: return DeepSeekModels;
                case ProviderOpenRouter: return OpenRouterModels;
                case ProviderOllama: return OllamaModels;
                case ProviderCustomOpenAi: return new LlmModelInfo[0]; // Custom models are user-defined
                default: return new LlmModelInfo[0];
            }
        }

        /// <summary>
        /// The model to select for a provider when none is chosen: the first of its
        /// short list, except OpenAI, whose list runs most capable - and dearest -
        /// first, and Claude, whose list runs cheapest first. Null for a provider
        /// without a list.
        /// </summary>
        public static string DefaultModelId(string providerKey)
        {
            if (providerKey == ProviderOpenAi) return DefaultOpenAiModelId;
            if (providerKey == ProviderClaude) return DefaultClaudeModelId;
            var models = GetModelsForProvider(providerKey);
            return models.Length > 0 ? models[0].Id : null;
        }

        /// <summary>
        /// Looks up a model by ID across all providers. Returns null if not found.
        /// </summary>
        public static LlmModelInfo FindModel(string modelId)
        {
            if (string.IsNullOrEmpty(modelId)) return null;

            var allArrays = new[] { OpenAiModels, ClaudeModels, GeminiModels, GrokModels, MistralModels, DeepSeekModels, OpenRouterModels, OllamaModels };
            foreach (var arr in allArrays)
            {
                foreach (var m in arr)
                {
                    if (string.Equals(m.Id, modelId, StringComparison.OrdinalIgnoreCase))
                        return m;
                }
            }
            return null;
        }

        /// <summary>
        /// Returns the JSON-compatible provider key string for an enum value.
        /// </summary>
        public static string GetProviderKey(LlmProvider provider)
        {
            switch (provider)
            {
                case LlmProvider.OpenAi: return ProviderOpenAi;
                case LlmProvider.Claude: return ProviderClaude;
                case LlmProvider.Gemini: return ProviderGemini;
                case LlmProvider.Grok: return ProviderGrok;
                case LlmProvider.Mistral: return ProviderMistral;
                case LlmProvider.DeepSeek: return ProviderDeepSeek;
                case LlmProvider.OpenRouter: return ProviderOpenRouter;
                case LlmProvider.Ollama: return ProviderOllama;
                case LlmProvider.CustomOpenAi: return ProviderCustomOpenAi;
                default: return ProviderOpenAi;
            }
        }

        /// <summary>
        /// Returns the display name for a provider key.
        /// </summary>
        public static string GetProviderDisplayName(string providerKey)
        {
            switch (providerKey)
            {
                case ProviderOpenAi: return "OpenAI";
                case ProviderClaude: return "Claude (Anthropic)";
                case ProviderGemini: return "Gemini (Google)";
                case ProviderGrok: return "Grok (xAI)";
                case ProviderMistral: return "Mistral AI";
                case ProviderDeepSeek: return "DeepSeek";
                case ProviderOpenRouter: return "OpenRouter";
                case ProviderOllama: return "Ollama (Local)";
                case ProviderCustomOpenAi: return "Custom (OpenAI-compatible)";
                default: return providerKey;
            }
        }

        /// <summary>
        /// All provider keys in display order.
        /// </summary>
        public static readonly string[] AllProviderKeys =
        {
            ProviderOpenAi, ProviderClaude, ProviderGemini, ProviderGrok, ProviderMistral, ProviderDeepSeek, ProviderOpenRouter, ProviderOllama, ProviderCustomOpenAi
        };
    }
}
