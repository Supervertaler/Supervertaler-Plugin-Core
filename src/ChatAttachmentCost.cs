using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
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
        ///
        /// <para><b>The same file twice</b> (211). A file attached again while an
        /// earlier copy is still sent (first as PDF, then as text, say) went twice.
        /// Only the newest copy goes now; the older one gets a note. The rule is
        /// worked out from the window at each send and never changes the history,
        /// so a send that fails or is cancelled loses neither copy. "The same file"
        /// is the same name and size (a PDF sent as text keeps its PDF's size).</para>
        /// </summary>
        public static List<ChatMessage> RetireOldDocuments(List<ChatMessage> window)
        {
            if (window == null) return null;
            var result = new List<ChatMessage>(window);
            var newer = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var questionsSeen = 0;
            for (var i = result.Count - 1; i >= 0; i--)
            {
                var m = result[i];
                if (m == null || m.Role != ChatRole.User) continue;
                questionsSeen++;
                if (!m.HasDocuments) continue;

                if (questionsSeen > QuestionsPerDocument)
                {
                    var note = "[Earlier in this chat the user attached " + string.Join(", ", m.Documents.Select(Named)) +
                               ". To keep the cost down it is no longer sent; if you need it again, ask the user to attach it again.]\n";
                    result[i] = CopyWith(m, note, null);
                    continue;
                }

                var kept = SentCopies(m, newer);
                if (kept.Count == m.Documents.Count) continue;
                var left = m.Documents.Where(d => !kept.Contains(d)).Select(Named);
                var dupNote = "[The user attached " + string.Join(", ", left) +
                              " here too; a newer copy is attached to a later message, so this one is left out.]\n";
                result[i] = CopyWith(m, dupNote, kept.Count > 0 ? kept : null);
            }
            return result;
        }

        /// <summary>A document that goes with the next questions, and how many more.</summary>
        public sealed class StillSentDocument
        {
            public DocumentAttachment Document;
            /// <summary>The question it was attached to.</summary>
            public ChatMessage Question;
            /// <summary>How many more questions it goes with: 1 or 2.</summary>
            public int QuestionsLeft;
        }

        /// <summary>
        /// The documents the next question will still send, oldest first, each
        /// with how many more questions it goes with: what the chat shows above
        /// the box after the chip has left the strip (211). Leaves out an older
        /// copy of a file attached again, and a PDF whose bytes are gone (from a
        /// saved Trados chat) and that is not kept on disk either (memoQ keeps it,
        /// StoredFile), which is no longer sent. Reads only the last few
        /// questions, however long the chat.
        /// </summary>
        public static List<StillSentDocument> StillSent(List<ChatMessage> history)
        {
            var result = new List<StillSentDocument>();
            if (history == null) return result;
            var newer = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var questionsSeen = 0;
            for (var i = history.Count - 1; i >= 0; i--)
            {
                var m = history[i];
                if (m == null || m.Role != ChatRole.User) continue;
                questionsSeen++;
                // The next question is one more: a document on the newest question
                // goes with QuestionsPerDocument - 1 more.
                var left = QuestionsPerDocument - questionsSeen;
                if (left <= 0) break;
                if (!m.HasDocuments) continue;
                var kept = SentCopies(m, newer);
                for (var j = kept.Count - 1; j >= 0; j--)
                {
                    var d = kept[j];
                    if (d.MimeType != null && d.Data == null && d.StoredFile == null) continue;
                    result.Add(new StillSentDocument { Document = d, Question = m, QuestionsLeft = left });
                }
            }
            result.Reverse();
            return result;
        }

        /// <summary>
        /// The line above the chat box: "Still sent with your next questions:
        /// EP.pdf as text (2 more), notes.docx (1 more)", or null when nothing is.
        /// </summary>
        public static string StillSentLine(List<StillSentDocument> still)
        {
            if (still == null || still.Count == 0) return null;
            return "Still sent with your next questions: " + string.Join(", ", still.Select(s =>
            {
                var how = SentAs(s.Document);
                return (s.Document.FileName ?? "a document") + (how != null ? " " + how : "") + " (" + s.QuestionsLeft + " more)";
            }));
        }

        /// <summary>The tooltip on that line.</summary>
        public static string StillSentExplained =>
            "A document goes with the question it was attached to and the next " + (QuestionsPerDocument - 1) +
            ", then leaves the chat to keep the cost down. Attach it again if you need it after that.";

        /// <summary>
        /// This question's documents that no newer one replaces, in their order;
        /// adds their keys to <paramref name="newer"/>. Within one question the
        /// later copy wins too.
        /// </summary>
        private static List<DocumentAttachment> SentCopies(ChatMessage m, HashSet<string> newer)
        {
            var kept = new List<DocumentAttachment>(m.Documents.Count);
            for (var j = m.Documents.Count - 1; j >= 0; j--)
            {
                var d = m.Documents[j];
                if (d == null) continue;
                if (newer.Add(SameFileKey(d))) kept.Add(d);
            }
            kept.Reverse();
            return kept;
        }

        /// <summary>Name and size: a file attached again, as PDF or as text.</summary>
        public static string SameFileKey(DocumentAttachment d) =>
            (d.FileName ?? "") + "|" + d.FileSize.ToString(CultureInfo.InvariantCulture);

        private static string Named(DocumentAttachment d)
        {
            var name = d.FileName ?? "a document";
            return d.Pages > 0 ? name + " (" + d.Pages + (d.Pages == 1 ? " page)" : " pages)") : name;
        }

        private static ChatMessage CopyWith(ChatMessage m, string note, List<DocumentAttachment> documents) => new ChatMessage
        {
            Role = m.Role,
            Content = note + m.Content,
            DisplayContent = m.DisplayContent,
            AskedWhile = m.AskedWhile,
            Images = m.Images,
            Documents = documents,
            Timestamp = m.Timestamp,
        };

        /// <summary>
        /// The tail of a sent message's attachment line for a PDF: "as PDF" or
        /// "as text", so the chat shows how each went (211). Null for other files.
        /// </summary>
        public static string SentAs(DocumentAttachment d)
        {
            if (d == null || !(d.FileName ?? "").EndsWith(".pdf", StringComparison.OrdinalIgnoreCase)) return null;
            return d.MimeType != null ? "as PDF" : "as text";
        }
    }
}
