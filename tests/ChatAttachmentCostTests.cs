using System.Collections.Generic;
using System.Linq;
using Supervertaler.Core.Models;

namespace Supervertaler.Core.Tests
{
    /// <summary>
    /// What attached documents cost (27 Nov 2026): the estimate shown before a big
    /// PDF goes out, and a document leaving the chat's requests after its question
    /// and the next two, so a long chat does not pay for it again and again.
    /// </summary>
    [Tests]
    internal static class ChatAttachmentCostTests
    {
        private static ChatMessage Q(string text, params DocumentAttachment[] docs) =>
            new ChatMessage { Role = ChatRole.User, Content = text, AskedWhile = "segment 3 of 10", Documents = docs.Length == 0 ? null : docs.ToList() };
        private static ChatMessage A(string text) => new ChatMessage { Role = ChatRole.Assistant, Content = text };
        private static DocumentAttachment Pdf() => new DocumentAttachment { FileName = "spec.pdf", Data = new byte[] { 1 }, MimeType = "application/pdf", Pages = 40 };

        public static void PerPage_ByProvider()
        {
            Assert.Equal(258, ChatAttachmentCost.TokensPerPdfPage(LlmModels.ProviderGemini, "gemini-3-pro"), "Gemini: 258 a page");
            Assert.Equal(2_250, ChatAttachmentCost.TokensPerPdfPage(LlmModels.ProviderClaude, "claude-sonnet-5-5"), "Claude: middle of 1,500-3,000");
            Assert.Equal(2_250, ChatAttachmentCost.TokensPerPdfPage(LlmModels.ProviderOpenRouter, "anthropic/claude-sonnet-5-5"), "Claude through OpenRouter");
            Assert.Equal(258, ChatAttachmentCost.TokensPerPdfPage(LlmModels.ProviderOpenRouter, "google/gemini-3-pro"), "Gemini through OpenRouter");
            Assert.Equal(1_500, ChatAttachmentCost.TokensPerPdfPage(LlmModels.ProviderOpenAi, "gpt-6"), "OpenAI");
        }

        public static void PdfTokens_UnknownPages_FallBackOnSize()
        {
            Assert.Equal(40 * 2_250, ChatAttachmentCost.PdfTokens(LlmModels.ProviderClaude, "claude-sonnet-5-5", 40, 0), "40 pages");
            Assert.Equal(5 * 2_250, ChatAttachmentCost.PdfTokens(LlmModels.ProviderClaude, "claude-sonnet-5-5", 0, 500_000), "500 KB, pages unknown: 5");
            Assert.Equal(2_250, ChatAttachmentCost.PdfTokens(LlmModels.ProviderClaude, "claude-sonnet-5-5", 0, 10), "never less than a page");
        }

        public static void Describe_SaysTokensAndPriceWhenKnown()
        {
            var d = ChatAttachmentCost.Describe(LlmModels.ProviderClaude, "claude-sonnet-5-5", 90_000);
            Assert.True(d.StartsWith("about 90,000 tokens"), "tokens first: " + d);
            Assert.True(d.Contains("roughly $"), "a priced model has a price: " + d);
            var unknown = ChatAttachmentCost.Describe(LlmModels.ProviderOpenAi, "no-such-model-x", 90_000);
            Assert.Equal("about 90,000 tokens", unknown, "an unpriced model: tokens only");
            Assert.True(ChatAttachmentCost.Describe(LlmModels.ProviderOllama, "llama", 90_000).Contains("free"), "Ollama is free");
        }

        public static void RetireOldDocuments_KeepsThemForThreeQuestions()
        {
            var window = new List<ChatMessage> { Q("Read this", Pdf()), A("ok"), Q("Second"), A("ok"), Q("Third") };
            var sent = ChatAttachmentCost.RetireOldDocuments(window);
            Assert.True(sent[0].HasDocuments, "with its question and the next two questions, the PDF still goes");
            Assert.True(ReferenceEquals(sent[0], window[0]), "unchanged messages are the same objects");
        }

        public static void RetireOldDocuments_ThenANote()
        {
            var window = new List<ChatMessage> { Q("Read this", Pdf()), A("ok"), Q("Second"), A("ok"), Q("Third"), A("ok"), Q("Fourth") };
            var sent = ChatAttachmentCost.RetireOldDocuments(window);
            Assert.True(!sent[0].HasDocuments, "the fourth question goes without the PDF");
            Assert.True(sent[0].Content.StartsWith("[Earlier in this chat the user attached spec.pdf (40 pages)."), "a note says so: " + sent[0].Content);
            Assert.True(sent[0].Content.EndsWith("Read this"), "followed by the question");
            Assert.Equal("segment 3 of 10", sent[0].AskedWhile, "the segment tag is kept");
            Assert.True(window[0].HasDocuments && window[0].Content == "Read this", "the saved message is not touched");
            Assert.Equal(window.Count, sent.Count, "nothing added or dropped");
        }

        public static void RetireOldDocuments_PicturesStay()
        {
            var pic = new ChatMessage { Role = ChatRole.User, Content = "Look", Images = new List<ImageAttachment> { new ImageAttachment { Data = new byte[] { 1 } } } };
            var window = new List<ChatMessage> { pic, A("ok"), Q("2"), A("ok"), Q("3"), A("ok"), Q("4") };
            Assert.True(ReferenceEquals(ChatAttachmentCost.RetireOldDocuments(window)[0], pic), "a picture is not retired");
        }
    }
}
