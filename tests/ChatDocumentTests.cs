using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Web.Script.Serialization;
using Supervertaler.Core.Models;

namespace Supervertaler.Core.Tests
{
    /// <summary>
    /// Documents in chat messages (memoQ chat, step 3): a PDF that carries its
    /// bytes is sent as a file in each provider's own shape; a document with only
    /// extracted text (the Trados chat's kind) changes nothing in the request; a
    /// PDF is saved once as a file beside the conversation; and the text extractor
    /// that core now has.
    /// </summary>
    [Tests]
    internal static class ChatDocumentTests
    {
        private static readonly byte[] Pdf = Encoding.ASCII.GetBytes(
            "%PDF-1.4\n1 0 obj << /Type /Catalog /Pages 2 0 R >> endobj\n" +
            "2 0 obj << /Type /Pages /Kids [3 0 R 4 0 R] /Count 2 >> endobj\n" +
            "3 0 obj << /Type /Page /Parent 2 0 R >> endobj\n4 0 obj << /Type /Page /Parent 2 0 R >> endobj\n%%EOF");

        private static DocumentAttachment PdfDoc() =>
            new DocumentAttachment { FileName = "guide.pdf", Data = Pdf, MimeType = "application/pdf", FileSize = Pdf.Length, Pages = 2 };

        private static List<ChatMessage> Ask(params DocumentAttachment[] docs) => new List<ChatMessage>
        {
            new ChatMessage { Role = ChatRole.User, Content = "What does the guide say about numbers?", Documents = docs.ToList() }
        };

        private static Dictionary<string, object> Parse(string json) =>
            (Dictionary<string, object>)new JavaScriptSerializer { MaxJsonLength = int.MaxValue }.DeserializeObject(json);
        private static Dictionary<string, object> Obj(object o) => (Dictionary<string, object>)o;
        private static object[] Arr(object o) => (object[])o;

        private static LlmClient Claude() => new LlmClient(LlmModels.ProviderClaude, "claude-sonnet-5-5", "test-key");
        private static LlmClient OpenAi() => new LlmClient(LlmModels.ProviderOpenAi, "gpt-6-luna", "test-key");

        public static void Claude_APdfGoesAsADocumentBlock_BeforeTheQuestion()
        {
            foreach (var cached in new[] { false, true })
            {
                var req = Parse(Claude().BuildClaudeChatBody(Ask(PdfDoc()), "sys", 4096, cached, null));
                var blocks = Arr(Obj(Arr(req["messages"])[0])["content"]);
                var doc = Obj(blocks[0]);
                Assert.Equal("document", (string)doc["type"], "document block first (cached " + cached + ")");
                Assert.Equal("application/pdf", (string)Obj(doc["source"])["media_type"], "as a PDF");
                Assert.Equal(Convert.ToBase64String(Pdf), (string)Obj(doc["source"])["data"], "the file's bytes, base64");
                Assert.Equal("guide.pdf", (string)doc["title"], "with its name");
                Assert.Equal("text", (string)Obj(blocks[blocks.Length - 1])["type"], "the question last");
            }
        }

        public static void OpenAi_APdfGoesAsAFilePart()
        {
            var req = Parse(OpenAi().BuildOpenAiChatBody(Ask(PdfDoc()), "sys", 4096, false, null));
            var parts = Arr(Obj(Arr(req["messages"])[1])["content"]);
            Assert.Equal("text", (string)Obj(parts[0])["type"], "text first, as this client always orders it");
            var file = Obj(Obj(parts[1])["file"]);
            Assert.Equal("file", (string)Obj(parts[1])["type"], "a file part");
            Assert.Equal("guide.pdf", (string)file["filename"], "named");
            Assert.Equal("data:application/pdf;base64," + Convert.ToBase64String(Pdf), (string)file["file_data"], "a data URL");
        }

        public static void Gemini_AndResponses_TakeThePdfToo()
        {
            var m = Ask(PdfDoc())[0];
            var sb = new StringBuilder();
            LlmClient.AppendGeminiAttachmentParts(sb, m);
            var parts = (object[])new JavaScriptSerializer().DeserializeObject("[" + sb.ToString().TrimEnd(',') + "]");
            var inline = Obj(Obj(parts[0])["inline_data"]);
            Assert.Equal("application/pdf", (string)inline["mime_type"], "Gemini: inline PDF");

            var input = LlmClient.ResponsesInput(new List<ChatMessage> { m });
            var content = Arr(Obj(Parse(input[0]))["content"]);
            Assert.Equal("input_file", (string)Obj(content[1])["type"], "Responses API: input_file");
        }

        public static void ADocumentWithOnlyText_ChangesNothingInTheRequest()
        {
            // The Trados chat puts extracted text into the message itself and keeps the
            // document beside it for display; the request must be exactly what it was.
            var textOnly = new DocumentAttachment { FileName = "guide.docx", ExtractedText = "Write numbers as words.", FileSize = 1234 };
            var with = Ask(textOnly);
            var without = new List<ChatMessage> { new ChatMessage { Role = ChatRole.User, Content = with[0].Content } };
            foreach (var cached in new[] { false, true })
            {
                Assert.Equal(Claude().BuildClaudeChatBody(without, "sys", 4096, cached, null),
                             Claude().BuildClaudeChatBody(with, "sys", 4096, cached, null), "Claude, cached " + cached);
                Assert.Equal(OpenAi().BuildOpenAiChatBody(without, "sys", 4096, cached, null),
                             OpenAi().BuildOpenAiChatBody(with, "sys", 4096, cached, null), "OpenAI, cached " + cached);
            }
            Assert.True(!with[0].HasNativeDocuments, "not a native document");
        }

        public static void ImagesOnly_AreSentExactlyAsBefore()
        {
            // The image encoders were moved into shared helpers; the bytes must not move.
            var img = new ImageAttachment { Data = new byte[] { 1, 2, 3 }, MimeType = "image/png" };
            var msgs = new List<ChatMessage> { new ChatMessage { Role = ChatRole.User, Content = "Q", Images = new List<ImageAttachment> { img } } };
            Assert.Equal(
                "[{\"role\":\"system\",\"content\":\"sys\"},{\"role\":\"user\",\"content\":[{\"type\":\"text\",\"text\":\"Q\"},{\"type\":\"image_url\",\"image_url\":{\"url\":\"data:image/png;base64,AQID\"}}]}]",
                MessagesPart(OpenAi().BuildOpenAiChatBody(msgs, "sys", 4096, false, null)), "OpenAI images");
            Assert.Equal(
                "[{\"role\":\"user\",\"content\":[{\"type\":\"image\",\"source\":{\"type\":\"base64\",\"media_type\":\"image/png\",\"data\":\"AQID\"}},{\"type\":\"text\",\"text\":\"Q\"}]}]",
                MessagesPart(Claude().BuildClaudeChatBody(msgs, "sys", 4096, false, null)), "Claude images");
        }

        private static string MessagesPart(string body)
        {
            var start = body.IndexOf("\"messages\":", StringComparison.Ordinal) + "\"messages\":".Length;
            int depth = 0, i = start;
            bool inString = false;
            for (; i < body.Length; i++)
            {
                var c = body[i];
                if (inString) { if (c == '\\') i++; else if (c == '"') inString = false; continue; }
                if (c == '"') inString = true;
                else if (c == '[') depth++;
                else if (c == ']' && --depth == 0) break;
            }
            return body.Substring(start, i - start + 1);
        }

        public static void ChatStore_KeepsAPdfAsAFile_AndTextInline()
        {
            var dir = Path.Combine(Path.GetTempPath(), "sv-chatdoc-" + Guid.NewGuid().ToString("N"));
            try
            {
                var chat = ChatStore.Create(dir, new ChatInfo(), new DateTime(2026, 11, 26, 12, 0, 0));
                var pdf = PdfDoc();
                var text = new DocumentAttachment { FileName = "notes.docx", ExtractedText = "Some notes.", FileSize = 10 };
                ChatStore.Append(chat, new ChatMessage { Role = ChatRole.User, Content = "Q", Documents = new List<DocumentAttachment> { pdf, text } });

                Assert.True(pdf.StoredFile != null && pdf.StoredFile.EndsWith(".pdf"), "the PDF gets a file name: " + pdf.StoredFile);
                var line = File.ReadAllText(Path.Combine(chat, ChatStore.MessagesFile));
                Assert.True(!line.Contains(Convert.ToBase64String(Pdf)) && line.Length < 1000, "the PDF's bytes are not in the line");
                Assert.True(line.Contains("Some notes."), "extracted text stays in the line");

                int skipped;
                var back = ChatStore.Load(chat, out skipped)[0];
                Assert.True(back.Documents[0].Data == null && back.Documents[0].Pages == 2, "loaded without the bytes, with its page count");
                Assert.True(ChatStore.LoadDocument(chat, back.Documents[0]).SequenceEqual(Pdf), "the bytes come back from the file");
                Assert.Equal("Some notes.", back.Documents[1].ExtractedText, "text document as saved");
            }
            finally { try { Directory.Delete(dir, true); } catch { } }
        }

        public static void Extractor_ReadsWord_AndCountsPdfPages()
        {
            var path = Path.Combine(Path.GetTempPath(), "sv-chatdoc-" + Guid.NewGuid().ToString("N") + ".docx");
            try
            {
                using (var fs = new FileStream(path, FileMode.CreateNew))
                using (var zip = new ZipArchive(fs, ZipArchiveMode.Create))
                {
                    var e = zip.CreateEntry("word/document.xml");
                    using (var w = new StreamWriter(e.Open(), new UTF8Encoding(false)))
                        w.Write("<?xml version=\"1.0\"?><w:document xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\"><w:body>" +
                                "<w:p><w:r><w:t>Schroefdraad is screw thread.</w:t></w:r></w:p><w:p><w:r><w:t>Moer is nut.</w:t></w:r></w:p></w:body></w:document>");
                }
                var text = ChatDocumentText.ExtractText(path);
                Assert.True(text.Contains("Schroefdraad is screw thread.") && text.Contains("Moer is nut."), "Word text read: " + text);
                Assert.True(!ChatDocumentText.IsDocumentFile("x.pdf"), "a PDF is not text-extracted in core");
                Assert.True(ChatDocumentText.IsDocumentFile("x.xlsx") && ChatDocumentText.IsDocumentFile("x.tmx"), "Excel and TMX are");
            }
            finally { try { File.Delete(path); } catch { } }

            Assert.Equal(2, ChatDocumentText.CountPdfPages(Pdf), "two page objects");
            Assert.True(ChatDocumentText.LooksLikePdf(Pdf) && !ChatDocumentText.LooksLikePdf(new byte[] { 1, 2, 3, 4, 5 }), "PDF signature");
            Assert.True(Claude().AcceptsPdf && OpenAi().AcceptsPdf, "Claude and OpenAI take PDFs");
            Assert.True(!new LlmClient(LlmModels.ProviderOllama, "gemma", "", "http://localhost:11434").AcceptsPdf, "Ollama does not");
        }
    }
}
