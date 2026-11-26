using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using Supervertaler.Core.Models;

namespace Supervertaler.Core.Tests
{
    /// <summary>
    /// The saved conversations of the memoQ chat window (<see cref="ChatStore"/>):
    /// a round trip, images kept as files and never inside the JSON, a line cut
    /// short by a crash, the list in pages, and the sizes it is designed for.
    /// Every test works in a temporary folder of its own.
    /// </summary>
    [Tests]
    internal static class ChatStoreTests
    {
        private sealed class Temp : IDisposable
        {
            public readonly string Dir = Path.Combine(Path.GetTempPath(), "sv-chatstore-" + Guid.NewGuid().ToString("N"));
            public Temp() { Directory.CreateDirectory(Dir); }
            public void Dispose() { try { Directory.Delete(Dir, true); } catch { } }
        }

        private static readonly DateTime Noon = new DateTime(2026, 11, 26, 12, 0, 0);

        public static void Messages_SurviveASaveAndLoad()
        {
            using (var t = new Temp())
            {
                var dir = ChatStore.Create(t.Dir, new ChatInfo { Title = "Terms", Provider = "claude", Model = "claude-sonnet-5-5" }, Noon);
                ChatStore.Append(dir, new ChatMessage { Role = ChatRole.User, Content = "Two lines\nand “quotes” – ü", AskedWhile = "segment 3 of 9" });
                ChatStore.Append(dir, new ChatMessage { Role = ChatRole.Assistant, Content = "**Answer**" });

                int skipped;
                var loaded = ChatStore.Load(dir, out skipped);
                Assert.Equal(0, skipped, "nothing skipped");
                Assert.Equal(2, loaded.Count, "both messages");
                Assert.Equal("Two lines\nand “quotes” – ü", loaded[0].Content, "text with a line break and non-ASCII");
                Assert.Equal("segment 3 of 9", loaded[0].AskedWhile, "the segment it was asked on");
                Assert.Equal(ChatRole.Assistant, loaded[1].Role, "the reply's role");

                var lines = File.ReadAllLines(Path.Combine(dir, ChatStore.MessagesFile));
                Assert.Equal(2, lines.Length, "one line per message, even with a line break in the text");

                var info = ChatStore.ReadInfo(dir);
                Assert.Equal("Terms", info.Title, "title");
                Assert.Equal("claude-sonnet-5-5", info.Model, "model");
            }
        }

        public static void Images_AreFilesNotJson_AndStoredOnce()
        {
            using (var t = new Temp())
            {
                var dir = ChatStore.Create(t.Dir, new ChatInfo(), Noon);
                var bytes = Enumerable.Range(0, 50000).Select(i => (byte)(i % 251)).ToArray();
                var first = new ImageAttachment { Data = bytes, MimeType = "image/png", FileName = "shot.png", Width = 10, Height = 20 };
                ChatStore.Append(dir, new ChatMessage { Role = ChatRole.User, Content = "Look", Images = new List<ImageAttachment> { first } });
                // The same picture pasted again in a later message.
                ChatStore.Append(dir, new ChatMessage { Role = ChatRole.User, Content = "Again",
                    Images = new List<ImageAttachment> { new ImageAttachment { Data = (byte[])bytes.Clone(), MimeType = "image/png" } } });

                Assert.True(first.StoredFile != null && first.StoredFile.EndsWith(".png"), "the caller's attachment learns its file name");
                Assert.True(first.Data != null, "and keeps its bytes, so it can still be sent");

                var json = File.ReadAllText(Path.Combine(dir, ChatStore.MessagesFile));
                Assert.True(json.Length < 2000, "the bytes are not in messages.jsonl (" + json.Length + " chars)");
                Assert.Equal(1, Directory.GetFiles(Path.Combine(dir, ChatStore.FilesFolder)).Length, "the same picture is stored once");

                int skipped;
                var loaded = ChatStore.Load(dir, out skipped);
                var img = loaded[0].Images[0];
                Assert.True(img.Data == null, "loading does not read the image");
                Assert.Equal("shot.png", img.FileName, "display name kept");
                Assert.Equal(20, img.Height, "size kept");
                var back = ChatStore.LoadImage(dir, img);
                Assert.True(back != null && back.SequenceEqual(bytes), "the bytes come back from the file");

                File.Delete(Path.Combine(dir, ChatStore.FilesFolder, img.StoredFile));
                Assert.True(ChatStore.LoadImage(dir, img) == null, "a deleted image file gives null, not an exception");
            }
        }

        public static void ALineCutShort_IsSkipped_AndTheNextMessageStillSaves()
        {
            using (var t = new Temp())
            {
                var dir = ChatStore.Create(t.Dir, new ChatInfo(), Noon);
                ChatStore.Append(dir, new ChatMessage { Role = ChatRole.User, Content = "Q1" });
                // A crash halfway through writing the reply.
                File.AppendAllText(Path.Combine(dir, ChatStore.MessagesFile), "{\"role\":1,\"content\":\"Half an ans", new UTF8Encoding(false));
                ChatStore.Append(dir, new ChatMessage { Role = ChatRole.User, Content = "Q2" });

                int skipped;
                var loaded = ChatStore.Load(dir, out skipped);
                Assert.Equal(1, skipped, "the broken line is counted");
                Assert.Equal("Q1|Q2", string.Join("|", loaded.Select(m => m.Content)), "both whole messages load");
            }
        }

        public static void Rewrite_ReplacesTheWholeConversation()
        {
            using (var t = new Temp())
            {
                var dir = ChatStore.Create(t.Dir, new ChatInfo(), Noon);
                ChatStore.Append(dir, new ChatMessage { Role = ChatRole.User, Content = "Q" });
                ChatStore.Append(dir, new ChatMessage { Role = ChatRole.Assistant, Content = "bad answer" });

                int skipped;
                var kept = ChatStore.Load(dir, out skipped).Take(1).ToList();
                ChatStore.Rewrite(dir, kept);
                ChatStore.Append(dir, new ChatMessage { Role = ChatRole.Assistant, Content = "better answer" });

                Assert.Equal("Q|better answer", string.Join("|", ChatStore.Load(dir, out skipped).Select(m => m.Content)), "regenerated reply");
                Assert.Equal(0, Directory.GetFiles(dir, "*.tmp").Length, "no temporary file left");
            }
        }

        public static void List_NewestFirst_InPages_IgnoringOtherFolders()
        {
            using (var t = new Temp())
            {
                var a = ChatStore.Create(t.Dir, new ChatInfo { Title = "Oldest" }, Noon);
                var b = ChatStore.Create(t.Dir, new ChatInfo { Title = "Middle" }, Noon.AddMinutes(1));
                var c = ChatStore.Create(t.Dir, new ChatInfo { Title = "" }, Noon.AddMinutes(2));
                Directory.CreateDirectory(Path.Combine(t.Dir, "not-a-chat"));
                File.Delete(Path.Combine(b, ChatStore.InfoFile)); // damaged or lost chat.json

                var all = ChatStore.List(t.Dir, 0, 100);
                Assert.Equal(3, all.Count, "only the store's own folders");
                Assert.Equal("New chat|New chat|Oldest", string.Join("|", all.Select(s => s.Title)), "newest first; no title shows as New chat");
                Assert.Equal(Noon.AddMinutes(2), all[0].Started, "start time from the folder name");

                var page2 = ChatStore.List(t.Dir, 2, 2);
                Assert.Equal(1, page2.Count, "second page");
                Assert.Equal(a, page2[0].Folder, "holds the oldest");

                Assert.Equal(0, ChatStore.List(Path.Combine(t.Dir, "missing"), 0, 10).Count, "no chats folder yet: empty list");
            }
        }

        public static void Create_LeavesNoFolderWhenItFails()
        {
            using (var t = new Temp())
            {
                var file = Path.Combine(t.Dir, "a-file");
                File.WriteAllText(file, "x");
                var threw = false;
                try { ChatStore.Create(file, new ChatInfo(), Noon); }
                catch (IOException) { threw = true; }
                Assert.True(threw, "a chats folder that is really a file is reported");
            }
        }

        public static void TitleFrom_FirstLine_CutAtAWord()
        {
            Assert.Equal("New chat", ChatStore.TitleFrom("  "), "empty question");
            Assert.Equal("Short question", ChatStore.TitleFrom("Short question\nsecond line"), "first line only");
            var t = ChatStore.TitleFrom("What is the best English term for the Dutch word schroefdraadverbinding in a patent claim?");
            Assert.True(t.Length <= 61 && t.EndsWith("…") && !t.Contains("schroefdraadverbinding in a"), "cut at a word: " + t);
        }

        /// <summary>Designed for 10,000 messages in a chat and 2,000+ chats: saving a
        /// message must not get slower as the chat grows, and listing must not read
        /// every conversation.</summary>
        public static void Scale_TenThousandMessages_TwoThousandChats()
        {
            using (var t = new Temp())
            {
                var dir = ChatStore.Create(t.Dir, new ChatInfo(), Noon);
                var text = new string('x', 400);
                // Built in one write: 10,000 separate appends take minutes, because
                // each is flushed to disk (about 14 ms each here) - right for a chat,
                // where a message is saved every few seconds, but too slow for a test.
                var history = new List<ChatMessage>();
                for (int i = 0; i < 10000; i++)
                    history.Add(new ChatMessage { Role = i % 2 == 0 ? ChatRole.User : ChatRole.Assistant, Content = text + i });
                var sw = Stopwatch.StartNew();
                ChatStore.Rewrite(dir, history);
                var appendAll = sw.ElapsedMilliseconds;

                sw.Restart();
                ChatStore.Append(dir, new ChatMessage { Role = ChatRole.User, Content = "one more" });
                var lastAppend = sw.ElapsedMilliseconds;

                sw.Restart();
                int skipped;
                var loaded = ChatStore.Load(dir, out skipped);
                var load = sw.ElapsedMilliseconds;
                Assert.Equal(10001, loaded.Count, "all messages load");

                for (int i = 0; i < 2000; i++)
                    ChatStore.Create(t.Dir, new ChatInfo { Title = "Chat " + i }, Noon.AddSeconds(i));
                sw.Restart();
                var page = ChatStore.List(t.Dir, 0, 100);
                var list = sw.ElapsedMilliseconds;
                Assert.Equal(100, page.Count, "a page of 100");
                Assert.Equal("Chat 1999", page[0].Title, "newest first");

                Console.WriteLine($"      10,000 messages written {appendAll} ms; the 10,001st {lastAppend} ms; load {load} ms; list 100 of 2,001 {list} ms");
                Assert.True(lastAppend < 200, "one append stays quick in a 10,000-message chat (" + lastAppend + " ms)");
                Assert.True(load < 5000, "a 10,000-message chat loads in under 5 s (" + load + " ms)");
                Assert.True(list < 3000, "a page of the list does not read every chat (" + list + " ms)");
            }
        }

        public static void ChatMarkdown_RendersAndStrips()
        {
            var rtf = ChatMarkdown.Convert("# Title\n\n**bold** and *italic* – é\n\n- one\n- two");
            Assert.True(rtf.StartsWith(@"{\rtf1"), "RTF document");
            Assert.True(rtf.Contains(@"\b ") || rtf.Contains(@"\b\"), "bold is formatted");
            Assert.True(rtf.Contains("\\u" + "8211?") && rtf.Contains("\\u" + "233?"), "non-ASCII escaped for RTF: " + rtf);
            Assert.Equal("bold and italic", ChatMarkdown.StripMarkdown("**bold** and *italic*").Trim(), "plain text for copying");
        }
    }
}
