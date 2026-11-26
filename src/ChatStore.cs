using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Security.Cryptography;
using System.Text;
using Supervertaler.Core.Models;

namespace Supervertaler.Core
{
    /// <summary>What a conversation is called and which model it talks to (<c>chat.json</c>).</summary>
    [DataContract]
    public sealed class ChatInfo
    {
        [DataMember(Name = "title")] public string Title { get; set; }
        [DataMember(Name = "provider", EmitDefaultValue = false)] public string Provider { get; set; }
        [DataMember(Name = "model", EmitDefaultValue = false)] public string Model { get; set; }
    }

    /// <summary>One row of the conversation list.</summary>
    public sealed class ChatSummary
    {
        /// <summary>The conversation's folder.</summary>
        public string Folder { get; set; }
        public string Title { get; set; }
        /// <summary>When it was started (from the folder name).</summary>
        public DateTime Started { get; set; }
    }

    /// <summary>
    /// Saved chat conversations, one folder each (memoQ chat window, 26 Nov 2026):
    ///
    ///   chats\2026-11-26_143210_a1b2\
    ///     chat.json        title, provider, model (small; read for the list)
    ///     messages.jsonl   one ChatMessage per line, appended as the chat goes on
    ///     files\           each pasted or attached image or PDF once, as an ordinary file
    ///
    /// Nothing is held in memory here: every call reads or writes the disk.
    ///
    /// Why this shape, at scale:
    ///   - A new message is appended, not the whole file rewritten, so a chat of
    ///     10,000 messages costs the same to save to as a chat of ten.
    ///   - Images live as files, named by their content, never inside the JSON;
    ///     the same image pasted twice is stored once. Loading a conversation does
    ///     not read them (see <see cref="LoadImage"/>).
    ///   - The list reads folder names and the small chat.json of only the rows
    ///     asked for, so 5,000 conversations list as fast as 50.
    ///
    /// Failure: a crash halfway through an append leaves a broken last line, which
    /// <see cref="Load"/> skips (and counts); chat.json is written atomically. An
    /// image written for a message whose line then failed is an unused file that a
    /// later identical paste reuses: harmless.
    /// </summary>
    public static class ChatStore
    {
        public const string InfoFile = "chat.json";
        public const string MessagesFile = "messages.jsonl";
        public const string FilesFolder = "files";
        private const string FolderDateFormat = "yyyy-MM-dd_HHmmss";

        /// <summary>
        /// Makes the folder for a new conversation and writes its chat.json. The name
        /// starts with the time, so a plain name sort is newest-first order.
        /// </summary>
        public static string Create(string chatsDir, ChatInfo info, DateTime now)
        {
            if (chatsDir == null) throw new ArgumentNullException(nameof(chatsDir));
            Directory.CreateDirectory(chatsDir);
            for (int attempt = 0; ; attempt++)
            {
                var name = now.ToString(FolderDateFormat, CultureInfo.InvariantCulture) + "_" +
                           Guid.NewGuid().ToString("N").Substring(0, 4);
                var dir = Path.Combine(chatsDir, name);
                if (Directory.Exists(dir))
                {
                    if (attempt < 5) continue;
                    throw new IOException("Could not find a free folder name in " + chatsDir);
                }
                Directory.CreateDirectory(dir);
                try
                {
                    WriteInfo(dir, info ?? new ChatInfo());
                }
                catch
                {
                    // Leave no empty folder behind to show up as a nameless chat.
                    try { Directory.Delete(dir, true); } catch { }
                    throw;
                }
                return dir;
            }
        }

        public static void WriteInfo(string dir, ChatInfo info)
        {
            var bytes = Serialize(info);
            var outcome = AtomicFile.Write(Path.Combine(dir, InfoFile), bytes, replaceExisting: true, log: null);
            if (outcome != AtomicFile.Outcome.Written)
                throw new IOException("Could not save " + Path.Combine(dir, InfoFile) + " (the file is in use).");
        }

        /// <summary>The conversation's chat.json, or a ChatInfo with no title when it is missing or damaged.</summary>
        public static ChatInfo ReadInfo(string dir)
        {
            try
            {
                var text = AtomicFile.ReadAllText(Path.Combine(dir, InfoFile));
                return Deserialize<ChatInfo>(text) ?? new ChatInfo();
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is SerializationException)
            {
                return new ChatInfo();
            }
        }

        /// <summary>
        /// Saves one message at the end of the conversation. Images with bytes are
        /// written to files\ first and the message records only their file names;
        /// the attachment objects passed in get <see cref="ImageAttachment.StoredFile"/>
        /// set (their bytes stay, so the caller can still send them).
        /// </summary>
        public static void Append(string dir, ChatMessage message)
        {
            if (message == null) throw new ArgumentNullException(nameof(message));
            var line = ToLine(dir, message);
            var path = Path.Combine(dir, MessagesFile);
            using (var fs = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.Read))
            {
                // A line that a crash cut short, left by an earlier run, must not
                // swallow this one: start on a fresh line if the file does not end in one.
                if (fs.Length > 0 && !EndsWithNewline(path, fs.Length))
                {
                    fs.WriteByte((byte)'\n');
                }
                var bytes = Encoding.UTF8.GetBytes(line + "\n");
                fs.Write(bytes, 0, bytes.Length);
                fs.Flush(true);
            }
        }

        /// <summary>
        /// Replaces every message in one step (atomic). For changing history: retrying,
        /// regenerating or removing a reply. Costs a full write, so not for every message.
        /// </summary>
        public static void Rewrite(string dir, IList<ChatMessage> messages)
        {
            var sb = new StringBuilder();
            foreach (var m in messages) sb.Append(ToLine(dir, m)).Append('\n');
            var path = Path.Combine(dir, MessagesFile);
            var outcome = AtomicFile.Write(path, Encoding.UTF8.GetBytes(sb.ToString()), replaceExisting: true, log: null);
            if (outcome != AtomicFile.Outcome.Written)
                throw new IOException("Could not save " + path + " (the file is in use).");
        }

        /// <summary>
        /// Every message, oldest first. Image bytes are not read (see <see cref="LoadImage"/>).
        /// Lines that cannot be read (a crash mid-save) are skipped and counted in
        /// <paramref name="skipped"/>.
        /// </summary>
        public static List<ChatMessage> Load(string dir, out int skipped)
        {
            skipped = 0;
            var result = new List<ChatMessage>();
            var path = Path.Combine(dir, MessagesFile);
            if (!File.Exists(path)) return result;

            string text;
            try { text = AtomicFile.ReadAllText(path); }
            catch (FileNotFoundException) { return result; }

            foreach (var raw in text.Split('\n'))
            {
                var line = raw.TrimEnd('\r');
                if (line.Length == 0) continue;
                try
                {
                    var m = Deserialize<ChatMessage>(line);
                    if (m == null) { skipped++; continue; }
                    result.Add(m);
                }
                catch (Exception ex) when (ex is SerializationException || ex is System.Xml.XmlException) { skipped++; }
            }
            return result;
        }

        /// <summary>The bytes of a stored image, or null when its file is gone.</summary>
        public static byte[] LoadImage(string dir, ImageAttachment image)
        {
            if (image?.StoredFile == null) return image?.Data;
            var path = Path.Combine(dir, FilesFolder, image.StoredFile);
            try { return AtomicFile.ReadAllBytes(path); }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { return null; }
        }

        /// <summary>The bytes of a stored document (a PDF), or null when its file is gone.</summary>
        public static byte[] LoadDocument(string dir, DocumentAttachment document)
        {
            if (document?.StoredFile == null) return document?.Data;
            var path = Path.Combine(dir, FilesFolder, document.StoredFile);
            try { return AtomicFile.ReadAllBytes(path); }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { return null; }
        }

        /// <summary>
        /// Rows for the conversation list, newest first, <paramref name="take"/> at a
        /// time from <paramref name="skip"/>. Folders whose name is not one this store
        /// made are ignored.
        /// </summary>
        public static List<ChatSummary> List(string chatsDir, int skip, int take)
        {
            var result = new List<ChatSummary>();
            if (!Directory.Exists(chatsDir)) return result;

            var rows = Directory.GetDirectories(chatsDir)
                .Select(d => new { Dir = d, Started = StartedFromName(Path.GetFileName(d)) })
                .Where(x => x.Started.HasValue)
                .OrderByDescending(x => Path.GetFileName(x.Dir), StringComparer.Ordinal)
                .Skip(Math.Max(0, skip))
                .Take(Math.Max(0, take));

            foreach (var row in rows)
            {
                var info = ReadInfo(row.Dir);
                result.Add(new ChatSummary
                {
                    Folder = row.Dir,
                    Started = row.Started.Value,
                    Title = string.IsNullOrWhiteSpace(info.Title) ? "New chat" : info.Title
                });
            }
            return result;
        }

        /// <summary>
        /// A short title from the first question: its first line, at most
        /// <paramref name="max"/> characters, cut at a word where possible.
        /// </summary>
        public static string TitleFrom(string firstQuestion, int max = 60)
        {
            if (string.IsNullOrWhiteSpace(firstQuestion)) return "New chat";
            var line = firstQuestion.Trim().Replace("\r\n", "\n").Split('\n')[0].Trim();
            if (line.Length <= max) return line;
            var cut = line.LastIndexOf(' ', max);
            if (cut < max / 2) cut = max;
            return line.Substring(0, cut).TrimEnd() + "…";
        }

        internal static DateTime? StartedFromName(string name)
        {
            if (name == null || name.Length < FolderDateFormat.Length) return null;
            DateTime started;
            return DateTime.TryParseExact(name.Substring(0, FolderDateFormat.Length), FolderDateFormat,
                CultureInfo.InvariantCulture, DateTimeStyles.None, out started)
                ? started
                : (DateTime?)null;
        }

        private static string ToLine(string dir, ChatMessage message)
        {
            List<ImageAttachment> images = null;
            if (message.HasImages)
            {
                images = new List<ImageAttachment>();
                foreach (var img in message.Images)
                {
                    if (img.StoredFile == null && img.Data != null)
                        img.StoredFile = StoreBytes(dir, img.Data, ExtensionFor(img.MimeType), "image");
                    images.Add(new ImageAttachment
                    {
                        // Bytes stay on disk in files\, never in the line.
                        Data = img.StoredFile == null ? img.Data : null,
                        MimeType = img.MimeType,
                        FileName = img.FileName,
                        Width = img.Width,
                        Height = img.Height,
                        StoredFile = img.StoredFile
                    });
                }
            }

            List<DocumentAttachment> documents = null;
            if (message.HasDocuments)
            {
                documents = new List<DocumentAttachment>();
                foreach (var doc in message.Documents)
                {
                    if (doc.StoredFile == null && doc.Data != null)
                        doc.StoredFile = StoreBytes(dir, doc.Data, ExtensionFor(doc.MimeType), "document");
                    documents.Add(new DocumentAttachment
                    {
                        FileName = doc.FileName,
                        ExtractedText = doc.ExtractedText,
                        FileSize = doc.FileSize,
                        // A PDF's bytes stay on disk in files\, never in the line.
                        Data = doc.StoredFile == null ? doc.Data : null,
                        MimeType = doc.MimeType,
                        StoredFile = doc.StoredFile,
                        Pages = doc.Pages
                    });
                }
            }

            var copy = new ChatMessage
            {
                Role = message.Role,
                Content = message.Content,
                DisplayContent = message.DisplayContent,
                AskedWhile = message.AskedWhile,
                Images = images,
                Documents = documents,
                Timestamp = message.Timestamp
            };
            // DataContractJsonSerializer escapes line breaks inside strings, so the
            // result is always a single line.
            return Encoding.UTF8.GetString(Serialize(copy));
        }

        /// <summary>Writes an attachment once, named by its content (the same file twice is stored once).</summary>
        private static string StoreBytes(string dir, byte[] data, string extension, string what)
        {
            string hash;
            using (var sha = SHA256.Create())
                hash = BitConverter.ToString(sha.ComputeHash(data)).Replace("-", "").Substring(0, 20).ToLowerInvariant();
            var name = hash + extension;
            var path = Path.Combine(dir, FilesFolder, name);
            if (File.Exists(path)) return name;
            var outcome = AtomicFile.Write(path, data, replaceExisting: false, log: null);
            if (outcome == AtomicFile.Outcome.Failed)
                throw new IOException("Could not save the " + what + " " + path + ".");
            return name;
        }

        private static string ExtensionFor(string mime)
        {
            switch ((mime ?? "").ToLowerInvariant())
            {
                case "image/jpeg": return ".jpg";
                case "image/gif": return ".gif";
                case "image/webp": return ".webp";
                case "image/bmp": return ".bmp";
                case "application/pdf": return ".pdf";
                default: return ".png";
            }
        }

        private static bool EndsWithNewline(string path, long length)
        {
            using (var r = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                r.Seek(length - 1, SeekOrigin.Begin);
                return r.ReadByte() == '\n';
            }
        }

        private static byte[] Serialize<T>(T value)
        {
            var serializer = new DataContractJsonSerializer(typeof(T));
            using (var ms = new MemoryStream())
            {
                serializer.WriteObject(ms, value);
                return ms.ToArray();
            }
        }

        private static T Deserialize<T>(string json) where T : class
        {
            var serializer = new DataContractJsonSerializer(typeof(T));
            using (var ms = new MemoryStream(Encoding.UTF8.GetBytes(json)))
                return serializer.ReadObject(ms) as T;
        }
    }
}
