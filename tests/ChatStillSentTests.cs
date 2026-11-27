using System.Collections.Generic;
using System.Linq;
using Supervertaler.Core.Models;

namespace Supervertaler.Core.Tests
{
    /// <summary>
    /// 211, from Michael's test in Studio 2022: a file attached again while its
    /// earlier copy is still sent goes only once (the newest copy), without losing
    /// either copy when a send fails or is cancelled; the chat can show which
    /// documents are still sent and for how many more questions; and a sent PDF
    /// says whether it went as PDF or as text.
    /// </summary>
    [Tests]
    internal static class ChatStillSentTests
    {
        private static ChatMessage Q(string text, params DocumentAttachment[] docs) =>
            new ChatMessage { Role = ChatRole.User, Content = text, Documents = docs.Length == 0 ? null : docs.ToList() };
        private static ChatMessage A(string text) => new ChatMessage { Role = ChatRole.Assistant, Content = text };
        private static DocumentAttachment AsPdf(string name, long size) =>
            new DocumentAttachment { FileName = name, Data = new byte[] { 1 }, MimeType = "application/pdf", FileSize = size, Pages = 12 };
        private static DocumentAttachment AsText(string name, long size) =>
            new DocumentAttachment { FileName = name, ExtractedText = "[Page 1]\ntext", FileSize = size, Pages = 12 };

        public static void SameFileTwice_OnlyTheNewestGoes()
        {
            var window = new List<ChatMessage> { Q("Read this", AsPdf("EP.pdf", 1_100_000)), A("ok"), Q("Now as text", AsText("EP.pdf", 1_100_000)) };
            var sent = ChatAttachmentCost.RetireOldDocuments(window);
            Assert.True(!sent[0].HasDocuments, "the PDF copy is left out");
            Assert.True(sent[0].Content.StartsWith("[The user attached EP.pdf (12 pages) here too; a newer copy"), "a note says why: " + sent[0].Content);
            Assert.True(sent[0].Content.EndsWith("Read this"), "followed by the question");
            Assert.True(ReferenceEquals(sent[2], window[2]), "the newest copy goes unchanged");
            Assert.True(window[0].HasDocuments && window[0].Content == "Read this", "the history keeps both copies");
        }

        public static void SameFileTwice_OthersInTheSameQuestionStay()
        {
            var other = AsText("notes.docx", 2_000);
            var window = new List<ChatMessage> { Q("Two", AsPdf("EP.pdf", 1_100_000), other), A("ok"), Q("Again", AsPdf("EP.pdf", 1_100_000)) };
            var sent = ChatAttachmentCost.RetireOldDocuments(window);
            Assert.Equal(1, sent[0].Documents.Count, "one document left on the first question");
            Assert.True(ReferenceEquals(sent[0].Documents[0], other), "the other file still goes");
        }

        public static void SameFileTwice_SameQuestion_LaterWins()
        {
            var first = AsPdf("EP.pdf", 9);
            var second = AsText("EP.pdf", 9);
            var sent = ChatAttachmentCost.RetireOldDocuments(new List<ChatMessage> { Q("Twice", first, second) });
            Assert.Equal(1, sent[0].Documents.Count, "one copy");
            Assert.True(ReferenceEquals(sent[0].Documents[0], second), "the later one");
        }

        public static void SameNameOtherSize_IsAnotherFile()
        {
            var window = new List<ChatMessage> { Q("v1", AsPdf("EP.pdf", 1_000)), A("ok"), Q("v2", AsPdf("EP.pdf", 2_000)) };
            var sent = ChatAttachmentCost.RetireOldDocuments(window);
            Assert.True(ReferenceEquals(sent[0], window[0]), "a changed file (other size) is sent as well");
        }

        public static void SameFileTwice_OldCopyPastThreeQuestions_UsualNote()
        {
            var window = new List<ChatMessage> { Q("1", AsPdf("EP.pdf", 5)), A("ok"), Q("2"), A("ok"), Q("3"), A("ok"), Q("4", AsText("EP.pdf", 5)) };
            var sent = ChatAttachmentCost.RetireOldDocuments(window);
            Assert.True(sent[0].Content.StartsWith("[Earlier in this chat the user attached EP.pdf"), "past the three questions: the usual note");
            Assert.True(sent[6].HasDocuments, "the new copy goes");
        }

        public static void SameFileTwice_FailedOrCancelledSend_LosesNothing()
        {
            // The newer question was cancelled at the cost warning, or its send failed:
            // it stays in the history with no answer. The rule changed nothing.
            var pdf = AsPdf("EP.pdf", 50);
            var history = new List<ChatMessage> { Q("Read this", pdf), A("ok"), Q("As text", AsText("EP.pdf", 50)) };
            ChatAttachmentCost.RetireOldDocuments(history);
            ChatAttachmentCost.StillSent(history);
            Assert.True(history[0].Documents.Count == 1 && ReferenceEquals(history[0].Documents[0], pdf) && pdf.Data != null, "the PDF copy is kept, bytes and all");
            Assert.Equal(1, history[2].Documents.Count, "the text copy is kept");

            // The next question still sends the newest copy.
            history.Add(Q("Try again"));
            var sent = ChatAttachmentCost.RetireOldDocuments(history);
            Assert.True(sent[2].HasDocuments && !sent[0].HasDocuments, "the text copy goes, the PDF copy is still left out");

            // A host that takes the failed question back out: the PDF copy goes again.
            var withoutFailed = new List<ChatMessage> { history[0], history[1] };
            Assert.True(ChatAttachmentCost.RetireOldDocuments(withoutFailed)[0].HasDocuments, "the older copy is sent again");
            var still = ChatAttachmentCost.StillSent(withoutFailed);
            Assert.True(still.Count == 1 && ReferenceEquals(still[0].Document, pdf), "and shown as still sent");
        }

        public static void StillSent_CountsDown()
        {
            var history = new List<ChatMessage> { Q("Read this", AsPdf("EP.pdf", 50)), A("ok") };
            var s = ChatAttachmentCost.StillSent(history);
            Assert.True(s.Count == 1 && s[0].QuestionsLeft == 2, "after its own question: 2 more");
            history.Add(Q("Second")); history.Add(A("ok"));
            s = ChatAttachmentCost.StillSent(history);
            Assert.True(s.Count == 1 && s[0].QuestionsLeft == 1, "after the next: 1 more");
            history.Add(Q("Third"));
            Assert.Equal(0, ChatAttachmentCost.StillSent(history).Count, "after the third question: gone");
            Assert.Equal(0, ChatAttachmentCost.StillSent(new List<ChatMessage>()).Count, "an empty chat (after Clear): none");
            Assert.Equal(0, ChatAttachmentCost.StillSent(null).Count, "no chat: none");
        }

        public static void StillSent_LeavesOutOlderCopiesAndGonePdfs()
        {
            var text = AsText("EP.pdf", 50);
            var history = new List<ChatMessage> { Q("Read this", AsPdf("EP.pdf", 50)), A("ok"), Q("As text", text), A("ok") };
            var s = ChatAttachmentCost.StillSent(history);
            Assert.True(s.Count == 1 && ReferenceEquals(s[0].Document, text) && s[0].QuestionsLeft == 2, "only the newest copy, with its own count");

            var gone = new DocumentAttachment { FileName = "old.pdf", MimeType = "application/pdf", FileSize = 9 }; // bytes not saved
            var loaded = new List<ChatMessage> { Q("From a saved chat", gone, AsText("notes.docx", 5)), A("ok") };
            s = ChatAttachmentCost.StillSent(loaded);
            Assert.True(s.Count == 1 && s[0].Document.FileName == "notes.docx", "a PDF without its bytes is not sent, so not listed");

            // memoQ lets go of the bytes once the PDF is saved with the chat, and reads it back to send it.
            var onDisk = new DocumentAttachment { FileName = "kept.pdf", MimeType = "application/pdf", FileSize = 9, StoredFile = "0001.pdf" };
            s = ChatAttachmentCost.StillSent(new List<ChatMessage> { Q("memoQ", onDisk), A("ok") });
            Assert.True(s.Count == 1 && ReferenceEquals(s[0].Document, onDisk), "a PDF kept on disk (memoQ) is still sent, so listed");
        }

        public static void StillSent_OldestFirst()
        {
            var history = new List<ChatMessage> { Q("1", AsText("a.docx", 1)), A("ok"), Q("2", AsText("b.docx", 2), AsText("c.docx", 3)), A("ok") };
            var names = string.Join(",", ChatAttachmentCost.StillSent(history).Select(x => x.Document.FileName + x.QuestionsLeft));
            Assert.Equal("a.docx1,b.docx2,c.docx2", names, "in the order they were attached");
        }

        public static void StillSentLine_NamesEachWithItsCount()
        {
            var history = new List<ChatMessage> { Q("1", AsPdf("EP.pdf", 5)), A("ok"), Q("2", AsText("notes.docx", 3)), A("ok") };
            Assert.Equal("Still sent with your next questions: EP.pdf as PDF (1 more), notes.docx (2 more)",
                ChatAttachmentCost.StillSentLine(ChatAttachmentCost.StillSent(history)), "names, how, and how many more");
            Assert.True(ChatAttachmentCost.StillSentLine(new List<ChatAttachmentCost.StillSentDocument>()) == null, "nothing: no line");
        }

        public static void SentAs_ForPdfsOnly()
        {
            Assert.Equal("as PDF", ChatAttachmentCost.SentAs(AsPdf("EP.pdf", 1)), "a PDF file");
            Assert.Equal("as text", ChatAttachmentCost.SentAs(AsText("EP.PDF", 1)), "a PDF's text");
            Assert.True(ChatAttachmentCost.SentAs(AsText("notes.docx", 1)) == null, "other files say nothing");
            Assert.True(ChatAttachmentCost.SentAs(null) == null, "none");
        }

        public static void LongChat_ManyDocuments_StaysQuick()
        {
            // 10,000 messages; every question carries five documents, every tenth
            // repeats a file from the question before.
            var history = new List<ChatMessage>(10_000);
            for (var i = 0; i < 5_000; i++)
            {
                var docs = Enumerable.Range(0, 5).Select(k => k % 2 == 0 ? AsPdf("f" + i + "_" + k + ".pdf", 100 + k) : AsText("f" + i + "_" + k + ".docx", 100 + k)).ToArray();
                if (i % 10 == 0 && i > 0) docs[0] = AsText("f" + (i - 1) + "_0.pdf", 100);
                history.Add(Q("q" + i, docs));
                history.Add(A("a" + i));
            }
            var clock = System.Diagnostics.Stopwatch.StartNew();
            List<ChatAttachmentCost.StillSentDocument> still = null;
            for (var n = 0; n < 1_000; n++) still = ChatAttachmentCost.StillSent(history);
            clock.Stop();
            Assert.Equal(10, still.Count, "two questions' documents");
            Assert.True(clock.ElapsedMilliseconds < 500, "StillSent reads only the tail: 1,000 calls took " + clock.ElapsedMilliseconds + " ms");

            clock.Restart();
            var sent = ChatAttachmentCost.RetireOldDocuments(history);
            clock.Stop();
            Assert.Equal(history.Count, sent.Count, "nothing added or dropped");
            Assert.True(clock.ElapsedMilliseconds < 2_000, "the whole history (worst case; hosts pass a window of 13): " + clock.ElapsedMilliseconds + " ms");
            Assert.Equal(3, sent.Count(m => m.HasDocuments), "documents go only on the last three questions");
        }
    }
}
