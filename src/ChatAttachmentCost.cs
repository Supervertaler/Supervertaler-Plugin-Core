using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using Supervertaler.Core.Models;

namespace Supervertaler.Core
{
    /// <summary>
    /// What attached documents cost in a chat, and how long they keep costing it.
    /// Shared by the Trados and memoQ chats (27 Nov 2026).
    ///
    /// <para><b>Estimates.</b> A PDF sent as the file is read page by page: Claude
    /// takes each page's text plus a picture of it (Anthropic: 1,500 to 3,000
    /// tokens a page), OpenAI likewise, Gemini a flat 258 tokens a page. The
    /// figures here are the middle of those ranges: an estimate for a warning,
    /// never a bill. Text is the usual four characters a token.</para>
    ///
    /// <para><b>Long chats.</b> A chat sends its recent messages with every
    /// question, so a document attached once would otherwise be paid for again
    /// with each of the next questions in that window. Prompt caching does not
    /// rescue this reliably: the memoQ chat's system prompt names the active
    /// segment, which changes as the translator moves, and anything after a
    /// change is billed again in full. So a document travels with the question it
    /// came with and the next <see cref="QuestionsPerDocument"/> − 1 questions;
    /// after that the model gets a one-line note that it was attached earlier, and
    /// its own earlier answers about it stay in the chat.</para>
    /// </summary>
    public static class ChatAttachmentCost
    {
        /// <summary>A document is sent with its own question and the two after it.</summary>
        public const int QuestionsPerDocument = 3;

        /// <summary>Above this many estimated tokens of attachments, the chat asks before sending.</summary>
        public const int AskAboveTokens = 50_000;

        /// <summary>Estimated tokens for one page of a PDF sent as the file to this provider and model.</summary>
        public static int TokensPerPdfPage(string provider, string model)
        {
            var p = (provider ?? "").ToLowerInvariant();
            var m = (model ?? "").ToLowerInvariant();
            if (p == LlmModels.ProviderGemini || m.Contains("gemini")) return 258;
            if (p == LlmModels.ProviderClaude || m.Contains("claude") || m.StartsWith("anthropic/")) return 2_250;
            return 1_500; // OpenAI and the rest: page text plus a page picture
        }

        /// <summary>
        /// Estimated tokens for a PDF sent as the file. <paramref name="pages"/> 0
        /// (not known) falls back on its size: about 100 KB a page for the
        /// mixed-content PDFs translators get, never fewer than one page.
        /// </summary>
        public static int PdfTokens(string provider, string model, int pages, long fileSize)
        {
            if (pages <= 0) pages = (int)Math.Max(1, Math.Min(10_000, fileSize / 100_000));
            return pages * TokensPerPdfPage(provider, model);
        }

        /// <summary>Estimated tokens for text.</summary>
        public static int TextTokens(string text) => TokenEstimator.EstimateTokens(text);

        /// <summary>
        /// "about 45,000 tokens, roughly $0.14" — or without the price when the
        /// model is not in the price list, and "free" for a model on this machine.
        /// </summary>
        public static string Describe(string provider, string model, int tokens)
        {
            var sb = new StringBuilder("about ").Append(tokens.ToString("N0", CultureInfo.InvariantCulture)).Append(" tokens");
            if (provider == LlmModels.ProviderOllama) return sb.Append(" (free: the model runs on this computer)").ToString();
            if (TokenEstimator.HasPricing(model))
            {
                var cost = TokenEstimator.EstimateInputCost(model, tokens);
                sb.Append(", roughly ").Append(cost < 0.01m ? "under $0.01" : "$" + cost.ToString("0.00", CultureInfo.InvariantCulture));
            }
            return sb.ToString();
        }

        /// <summary>
        /// The window as it should be sent: documents on questions older than the
        /// last <see cref="QuestionsPerDocument"/> are replaced by a note in the
        /// question's text. Messages that need no change are the same objects; a
        /// changed one is a copy, so the saved chat is never touched. Pictures are
        /// left alone: each is at most about 1,600 tokens.
        /// </summary>
        public static List<ChatMessage> RetireOldDocuments(List<ChatMessage> window)
        {
            if (window == null) return null;
            var result = new List<ChatMessage>(window);
            var questionsSeen = 0;
            for (var i = result.Count - 1; i >= 0; i--)
            {
                var m = result[i];
                if (m == null || m.Role != ChatRole.User) continue;
                questionsSeen++;
                if (questionsSeen <= QuestionsPerDocument || !m.HasDocuments) continue;

                var names = new List<string>();
                foreach (var d in m.Documents)
                {
                    var name = d.FileName ?? "a document";
                    names.Add(d.Pages > 0 ? name + " (" + d.Pages + (d.Pages == 1 ? " page)" : " pages)") : name);
                }
                var note = "[Earlier in this chat the user attached " + string.Join(", ", names) +
                           ". To keep the cost down it is no longer sent; if you need it again, ask the user to attach it again.]\n";
                result[i] = new ChatMessage
                {
                    Role = m.Role,
                    Content = note + m.Content,
                    DisplayContent = m.DisplayContent,
                    AskedWhile = m.AskedWhile,
                    Images = m.Images,
                    Documents = null,
                    Timestamp = m.Timestamp,
                };
            }
            return result;
        }
    }
}
