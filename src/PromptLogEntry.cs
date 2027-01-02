using System;
using System.Collections.Generic;
using System.Text;

namespace Supervertaler.Core.Models
{
    public enum PromptLogFeature
    {
        Chat,
        /// <summary>Translate active segment (Alt+T in Trados): one segment
        /// through the Batch Translate pipeline, logged apart from a run.</summary>
        Translate,
        BatchTranslate,
        Proofread,
        QuickLauncher,
        PromptGeneration,
        ConnectionTest,
        SuperMemory,
        AutoTag,
        /// <summary>SuperBench: the judge's call comparing several models' translations (Trados #107).</summary>
        SuperBench,
        /// <summary>Looking at a drawing and reporting what it shows and
        /// which reference signs are printed on it.</summary>
        FigureAnalysis,
        /// <summary>FuzzyFixer (Trados): the repair of a fuzzy translation memory
        /// match for one segment. It goes through the Batch Translate pipeline as
        /// Alt+T does, and until 20.209 was logged as Alt+T was, so its cards and
        /// its costs could not be told from a translation's. Added last: the
        /// order of the others is not disturbed.</summary>
        FuzzyFixer,
        /// <summary>Revise (Trados Batch Operations): a request proposing
        /// changes to existing translations from the translator's prompt.
        /// Added last, as FuzzyFixer was.</summary>
        Revise,
        /// <summary>Suggest terms (Trados, Ctrl+Alt+A): the request that lists
        /// the term pairs of one segment for the termbase. Added last, as
        /// Revise was.</summary>
        SuggestTerms
    }

    /// <summary>
    /// Captures a single AI API call for the prompt inspector.
    /// Stored in-memory only (not persisted to disk).
    /// </summary>
    public class PromptLogEntry
    {
        public DateTime Timestamp { get; set; } = DateTime.Now;
        public PromptLogFeature Feature { get; set; }
        public string PromptName { get; set; }
        public string Provider { get; set; }
        public string Model { get; set; }
        public string DisplayModel { get; set; }
        public string SystemPrompt { get; set; }
        public string UserPrompt { get; set; }
        public List<ChatMessage> Messages { get; set; }
        public string Response { get; set; }
        public int EstimatedInputTokens { get; set; }
        public int EstimatedOutputTokens { get; set; }
        public decimal EstimatedCost { get; set; }

        /// <summary>
        /// A machine-translation engine's run (<see cref="MachineTranslation"/>): the
        /// characters it charged, which take the place of tokens in every view.
        /// Null for an AI call. <see cref="EstimatedCost"/> is then their cost at list
        /// price.
        /// </summary>
        public int? Characters { get; set; }

        /// <summary>
        /// When set, these are the real token counts and cost reported by the
        /// provider's API response (with cache pricing applied). When null, the
        /// chars/4 + list-price estimate above is used instead. Populated via
        /// LlmClient.LastUsage on the per-call path and aggregated across batches
        /// by BatchTranslator/BatchProofreader.
        /// </summary>
        public int? ActualRegularInputTokens { get; set; }
        public int? ActualCacheReadTokens { get; set; }
        public int? ActualCacheWriteTokens { get; set; }
        /// <summary>Of <see cref="ActualCacheWriteTokens"/>, those written for an hour (2x the input rate, not 1.25x).</summary>
        public int? ActualCacheWrite1hTokens { get; set; }
        public int? ActualOutputTokens { get; set; }
        public decimal? ActualCost { get; set; }

        /// <summary>True when actual API-reported usage is available for this entry.</summary>
        public bool HasActualUsage => ActualRegularInputTokens.HasValue;

        /// <summary>
        /// True when the model has an entry in the pricing table (so a 0 cost
        /// reflects a genuinely free provider, e.g. Ollama, rather than a
        /// missing pricing entry). Set by callers that build the entry. When
        /// false, the SummaryLine renders "unknown" instead of "free" so users
        /// don't mistake a non-curated OpenRouter model for a free one.
        /// Default true preserves the legacy "free" display for any entry that
        /// pre-dates this flag.
        /// </summary>
        public bool IsCostKnown { get; set; } = true;

        public TimeSpan Duration { get; set; }
        public bool IsError { get; set; }
        public string ErrorMessage { get; set; }

        /// <summary>
        /// Why the model stopped, in the provider's own words ("end_turn",
        /// "max_tokens", "stop", "length", ...), or null if it said nothing.
        /// Copied from <see cref="LlmClient.LastFinishReason"/> at the moment
        /// the call completes, so it belongs to THIS call. It reaches the
        /// prompt log because a reply that arrives complete-looking but cut
        /// short is otherwise indistinguishable from a finished one - three
        /// AutoPrompt runs were diagnosed by guesswork for want of this field
        /// (#119).
        /// </summary>
        public string FinishReason { get; set; }

        public string FeatureLabel
        {
            get
            {
                string baseLabel;
                switch (Feature)
                {
                    case PromptLogFeature.Chat: baseLabel = "Chat"; break;
                    case PromptLogFeature.Translate: baseLabel = "Translate active segment"; break;
                    case PromptLogFeature.BatchTranslate: baseLabel = "Batch Translate"; break;
                    case PromptLogFeature.Proofread: baseLabel = "Proofread"; break;
                    case PromptLogFeature.QuickLauncher: baseLabel = "QuickLauncher"; break;
                    case PromptLogFeature.PromptGeneration: baseLabel = "AutoPrompt"; break;
                    case PromptLogFeature.ConnectionTest: baseLabel = "Connection Test"; break;
                    case PromptLogFeature.SuperMemory: baseLabel = "SuperMemory"; break;
                    case PromptLogFeature.AutoTag: baseLabel = "AutoTagger"; break;
                    case PromptLogFeature.SuperBench: baseLabel = "SuperBench"; break;
                    // Without a label the usage ledger records the call
                    // but shows it nameless - the AutoTagger bug in 20.14x.
                    case PromptLogFeature.FigureAnalysis: baseLabel = "Figure analysis"; break;
                    case PromptLogFeature.FuzzyFixer: baseLabel = "FuzzyFixer"; break;
                    case PromptLogFeature.Revise: baseLabel = "Revise"; break;
                    case PromptLogFeature.SuggestTerms: baseLabel = "Suggest terms"; break;
                    default: baseLabel = "Unknown"; break;
                }

                if (!string.IsNullOrEmpty(PromptName))
                    return $"{baseLabel} \u00b7 {PromptName}";
                return baseLabel;
            }
        }

        public string SummaryLine
        {
            get
            {
                if (IsError)
                    return $"{DisplayModel ?? Model} \u2022 ERROR \u2022 {Duration.TotalSeconds:F1}s";

                if (Characters.HasValue)
                {
                    var mtCost = EstimatedCost >= 0.01m ? $"${EstimatedCost:F2}" : EstimatedCost > 0 ? $"${EstimatedCost:F4}" : "free";
                    return $"{DisplayModel ?? Model} \u2022 {Characters.Value:N0} characters \u2022 {mtCost} \u2022 {Duration.TotalSeconds:F1}s";
                }

                if (HasActualUsage)
                {
                    var regularIn = ActualRegularInputTokens ?? 0;
                    var cacheRead = ActualCacheReadTokens ?? 0;
                    var cacheWrite = ActualCacheWriteTokens ?? 0;
                    var totalIn = regularIn + cacheRead + cacheWrite;
                    var output = ActualOutputTokens ?? 0;
                    var cost = ActualCost ?? 0m;

                    string costStr;
                    if (cost >= 0.01m) costStr = $"${cost:F2}";
                    else if (cost > 0) costStr = $"${cost:F4}";
                    else if (IsCostKnown) costStr = "free";
                    else costStr = CeilingText(regularIn, cacheRead, cacheWrite, output, "");

                    // Show cache hit count when caching contributed, so users can
                    // see at a glance how much of their input was discounted.
                    var cacheNote = cacheRead > 0 ? $" ({cacheRead:N0} cached)" : "";

                    return $"{DisplayModel ?? Model} \u2022 {totalIn:N0} in{cacheNote} / {output:N0} out \u2022 {costStr} \u2022 {Duration.TotalSeconds:F1}s";
                }

                string estCostStr;
                if (EstimatedCost >= 0.01m) estCostStr = $"~${EstimatedCost:F2}";
                else if (EstimatedCost > 0) estCostStr = $"~${EstimatedCost:F4}";
                else if (IsCostKnown) estCostStr = "free";
                else estCostStr = CeilingText(EstimatedInputTokens, 0, 0, EstimatedOutputTokens, "~");

                return $"{DisplayModel ?? Model} \u2022 {EstimatedInputTokens:N0} in / {EstimatedOutputTokens:N0} out \u2022 {estCostStr} \u2022 {Duration.TotalSeconds:F1}s";
            }
        }

        /// <summary>
        /// A model missing from the price list: the most the call can have cost
        /// (<see cref="TokenEstimator.CostCeiling"/>), never "unknown". "free"
        /// only where it is - Ollama, or a call that used no tokens.
        /// </summary>
        private string CeilingText(int regularIn, int cacheRead, int cacheWrite, int output, string approx)
        {
            var ceiling = TokenEstimator.CostCeiling(Provider, Model, regularIn, cacheRead, cacheWrite, output,
                ActualCacheWrite1hTokens ?? 0);
            if (ceiling <= 0) return "free";
            return ceiling >= 0.01m ? $"up to {approx}${ceiling:F2}" : $"up to {approx}${ceiling:F4}";
        }

        /// <summary><see cref="CeilingText"/> with the reason, for the full-text view.</summary>
        private string CeilingNote(int regularIn, int cacheRead, int cacheWrite, int output)
        {
            var ceiling = TokenEstimator.CostCeiling(Provider, Model, regularIn, cacheRead, cacheWrite, output,
                ActualCacheWrite1hTokens ?? 0);
            if (ceiling <= 0) return "free";
            return $"up to ${ceiling:F4} (model not in the price list; counted at the dearest listed rates)";
        }

        /// <summary>
        /// Returns the full prompt details as copyable text.
        /// </summary>
        public string ToFullText()
        {
            var sb = new StringBuilder();
            sb.AppendLine($"=== Prompt Log: {FeatureLabel} ===");
            sb.AppendLine($"Timestamp: {Timestamp:yyyy-MM-dd HH:mm:ss}");
            if (!string.IsNullOrEmpty(PromptName))
                sb.AppendLine($"Prompt: {PromptName}");
            sb.AppendLine($"Provider: {Provider}");
            sb.AppendLine($"Model: {DisplayModel ?? Model}");
            sb.AppendLine($"Duration: {Duration.TotalSeconds:F1}s");
            if (Characters.HasValue)
            {
                sb.AppendLine($"Characters charged: {Characters.Value:N0}");
                sb.AppendLine($"Cost (list price): {(EstimatedCost > 0 ? $"${EstimatedCost:F4}" : "free")}");
            }
            else if (HasActualUsage)
            {
                var regularIn = ActualRegularInputTokens ?? 0;
                var cacheRead = ActualCacheReadTokens ?? 0;
                var cacheWrite = ActualCacheWriteTokens ?? 0;
                var totalIn = regularIn + cacheRead + cacheWrite;
                var output = ActualOutputTokens ?? 0;
                var oneHour = ActualCacheWrite1hTokens ?? 0;
                var writeNote = oneHour > 0 ? $" ({oneHour:N0} of them kept for an hour)" : "";
                sb.AppendLine($"Tokens (actual): {totalIn:N0} in ({regularIn:N0} regular, {cacheRead:N0} cache hit, {cacheWrite:N0} cache write{writeNote}) / {output:N0} out");
                var cost = ActualCost ?? 0m;
                string costLabel;
                if (cost > 0) costLabel = $"${cost:F4}";
                else if (IsCostKnown) costLabel = "free";
                else costLabel = CeilingNote(regularIn, cacheRead, cacheWrite, output);
                sb.AppendLine($"Cost (actual): {costLabel}");
            }
            else
            {
                sb.AppendLine($"Estimated tokens: {EstimatedInputTokens:N0} in / {EstimatedOutputTokens:N0} out");
                string estLabel;
                if (EstimatedCost > 0) estLabel = $"${EstimatedCost:F4}";
                else if (IsCostKnown) estLabel = "free";
                else estLabel = CeilingNote(EstimatedInputTokens, 0, 0, EstimatedOutputTokens);
                sb.AppendLine($"Estimated cost: {estLabel}");
            }
            sb.AppendLine();

            if (!string.IsNullOrEmpty(SystemPrompt))
            {
                sb.AppendLine("--- System Prompt ---");
                sb.AppendLine(SystemPrompt);
                sb.AppendLine();
            }

            if (Messages != null && Messages.Count > 0)
            {
                sb.AppendLine("--- Messages ---");
                foreach (var msg in Messages)
                {
                    sb.AppendLine($"[{msg.Role}]: {msg.Content}");
                }
                sb.AppendLine();
            }
            else if (!string.IsNullOrEmpty(UserPrompt))
            {
                sb.AppendLine("--- User Prompt ---");
                sb.AppendLine(UserPrompt);
                sb.AppendLine();
            }

            if (IsError)
            {
                sb.AppendLine("--- Error ---");
                sb.AppendLine(ErrorMessage);
            }
            else if (!string.IsNullOrEmpty(Response))
            {
                sb.AppendLine("--- Response ---");
                sb.AppendLine(Response);
            }

            return sb.ToString();
        }
    }
}
