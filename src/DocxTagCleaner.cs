using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace Supervertaler.Core
{
    /// <summary>
    /// One SuperCleaner option, as a settings page shows it. Defined once here so
    /// both plugins - and the help pages - use the same names and explanations.
    /// </summary>
    public sealed class DocxCleanOption
    {
        internal DocxCleanOption(string id, string name, string explanation, bool onByDefault, bool changesAppearance)
        {
            Id = id;
            Name = name;
            Explanation = explanation;
            OnByDefault = onByDefault;
            ChangesAppearance = changesAppearance;
        }

        /// <summary>Stable key, for settings files.</summary>
        public string Id { get; }

        /// <summary>The tick box's label.</summary>
        public string Name { get; }

        /// <summary>What it does, when to use it, and whether the document can look different afterwards.</summary>
        public string Explanation { get; }

        public bool OnByDefault { get; }

        /// <summary>
        /// False when the safety check proves the document unchanged; true for the
        /// OCR clean-up options, which change formatting on purpose.
        /// </summary>
        public bool ChangesAppearance { get; }
    }

    /// <summary>What <see cref="DocxTagCleaner.CleanFile"/> did with one file.</summary>
    public sealed class DocxCleanResult
    {
        internal DocxCleanResult(bool cleaned, string reason, int runsBefore, int runsAfter, long milliseconds)
        {
            Cleaned = cleaned;
            Reason = reason;
            RunsBefore = runsBefore;
            RunsAfter = runsAfter;
            Milliseconds = milliseconds;
        }

        /// <summary>
        /// True when the output is the cleaned document, proven to look the same as
        /// the original; false when the output is an exact copy of the original.
        /// </summary>
        public bool Cleaned { get; }

        /// <summary>Why the original was used, or null. Never quotes document text, so it may go into a log.</summary>
        public string Reason { get; }

        /// <summary>Text runs in the original's story parts (0 when it could not be read).</summary>
        public int RunsBefore { get; }

        /// <summary>Text runs in the output's story parts: equal to <see cref="RunsBefore"/> when the original was used.</summary>
        public int RunsAfter { get; }

        public long Milliseconds { get; }
    }

    /// <summary>
    /// SuperCleaner's invisible clean-up: fewer runs, so fewer tags in a CAT tool,
    /// without changing how the document looks. See docs/design/docx-tag-cleaner.md.
    ///
    /// <para><see cref="CleanFile"/> is the only public entry point and it is safe by
    /// construction: it cleans into the output file, proves the result equivalent
    /// with <see cref="DocxEquivalence"/>, and otherwise - on any difference, any
    /// unreadable part, any exception - writes an exact copy of the original there
    /// instead. A caller cannot skip the check.</para>
    ///
    /// <para>What it changes, in story parts only: neighbouring runs with identical
    /// properties are joined (directly in a paragraph, inside hyperlinks, fields,
    /// tracked changes and content controls, and in text-box paragraphs; anything
    /// unusual between two runs keeps them apart), and Word's bookkeeping -
    /// <c>w:rsid*</c> attributes, <c>w:proofErr</c>, <c>w:lastRenderedPageBreak</c> -
    /// is removed. Every other part is copied byte for byte.</para>
    ///
    /// <para>Scale: story parts are streamed one paragraph at a time, so memory is
    /// bounded by the largest paragraph, not the document - this runs inside 32-bit
    /// Studio.</para>
    /// </summary>
    public static class DocxTagCleaner
    {
        public const string JoinRuns = "join-runs";
        public const string RemoveBookkeeping = "remove-bookkeeping";

        public static IReadOnlyList<DocxCleanOption> Options { get; } = new[]
        {
            new DocxCleanOption(JoinRuns, "Join text with identical formatting",
                "Word often stores a stretch of identically formatted text in several pieces, each of which a CAT tool " +
                "may show between tags. This joins them into one. The document looks exactly the same.",
                true, false),
            new DocxCleanOption(RemoveBookkeeping, "Remove Word's bookkeeping",
                "Removes editing-session numbers, spelling and grammar markers and stored page-break positions, which " +
                "Word keeps for itself and which can split text into pieces. The document looks exactly the same.",
                true, false),
        };

        public static HashSet<string> DefaultOptions() =>
            new HashSet<string>(Options.Where(o => o.OnByDefault).Select(o => o.Id), StringComparer.Ordinal);

        /// <summary>
        /// Writes a cleaned copy of <paramref name="originalPath"/> to <paramref name="outputPath"/>
        /// if it can be proven to look the same, and an exact copy of the original otherwise.
        /// The original is only read. Throws only when the output cannot be written at all.
        /// </summary>
        public static DocxCleanResult CleanFile(string originalPath, string outputPath, ISet<string> options)
        {
            var clock = Stopwatch.StartNew();
            int before = 0, after = 0;
            string reason;
            try
            {
                using (var input = File.OpenRead(originalPath))
                using (var output = new FileStream(outputPath, FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    var counts = Clean(input, output, options ?? DefaultOptions());
                    before = counts[0];
                    after = counts[1];
                }
                var check = DocxEquivalence.Compare(originalPath, outputPath);
                if (check.Equivalent)
                    return new DocxCleanResult(true, null, before, after, clock.ElapsedMilliseconds);
                reason = check.Error != null
                    ? "the safety check could not read the file"
                    : "the safety check found a difference (" + check.Differences[0].Kind + " in "
                      + check.Differences[0].Part + (check.Differences[0].Paragraph > 0 ? ", paragraph " + check.Differences[0].Paragraph : "") + ")";
            }
            catch (Exception ex)
            {
                reason = "could not clean: " + ex.GetType().Name;
            }

            // Fail safe: whatever went wrong, the output becomes the original, unchanged.
            File.Copy(originalPath, outputPath, true);
            return new DocxCleanResult(false, reason, before, before, clock.ElapsedMilliseconds);
        }

        // ------------------------------------------------------------- package

        private const string W = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
        private static readonly XName WP = XName.Get("p", W), WR = XName.Get("r", W), WRPr = XName.Get("rPr", W);
        private static readonly XName WT = XName.Get("t", W), WTxbx = XName.Get("txbxContent", W), WSdt = XName.Get("sdt", W);
        private static readonly XName WSdtContent = XName.Get("sdtContent", W), WProofErr = XName.Get("proofErr", W);
        private static readonly XName WLastRendered = XName.Get("lastRenderedPageBreak", W);
        private static readonly XName XmlSpace = XNamespace.Xml + "space";

        /// <summary>Cleans a whole package from <paramref name="input"/> into <paramref name="output"/>. Returns runs before and after. Unverified.</summary>
        internal static int[] Clean(Stream input, Stream output, ISet<string> options)
        {
            var counts = new int[2];
            using (var src = new ZipArchive(input, ZipArchiveMode.Read, true))
            using (var dst = new ZipArchive(output, ZipArchiveMode.Create, true))
            {
                var stories = StoryParts(src);
                foreach (var entry in src.Entries)
                {
                    var copy = dst.CreateEntry(entry.FullName, CompressionLevel.Optimal);
                    copy.LastWriteTime = entry.LastWriteTime;
                    byte[] prolog = null;
                    Spelling spelling = null;
                    if (stories.Contains(entry.FullName.Replace('\\', '/')))
                    {
                        using (var s = entry.Open()) prolog = Prolog(s);
                        if (prolog != null)
                            using (var s = entry.Open()) spelling = Spelling.Of(s);
                    }
                    using (var from = entry.Open())
                    using (var to = copy.Open())
                    {
                        if (prolog == null)
                        {
                            from.CopyTo(to);
                            continue;
                        }
                        to.Write(prolog, 0, prolog.Length);
                        CleanStory(from, to, options, counts, spelling);
                    }
                }
            }
            return counts;
        }

        /// <summary>Same rule as <see cref="DocxEquivalence"/>: an Override for the part, else the Default for its extension.</summary>
        private static HashSet<string> StoryParts(ZipArchive zip)
        {
            var ct = zip.Entries.First(e => e.FullName.Equals("[Content_Types].xml", StringComparison.OrdinalIgnoreCase));
            var defaults = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var overrides = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            using (var s = ct.Open())
            using (var r = XmlReader.Create(s, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit }))
            {
                while (r.Read())
                {
                    if (r.NodeType != XmlNodeType.Element) continue;
                    if (r.LocalName == "Override") overrides[(r.GetAttribute("PartName") ?? "").TrimStart('/')] = r.GetAttribute("ContentType") ?? "";
                    else if (r.LocalName == "Default") defaults[r.GetAttribute("Extension") ?? ""] = r.GetAttribute("ContentType") ?? "";
                }
            }
            var parts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var entry in zip.Entries)
            {
                var name = entry.FullName.Replace('\\', '/');
                if (!overrides.TryGetValue(name, out var type))
                {
                    var dot = name.LastIndexOf('.');
                    if (dot < 0 || !defaults.TryGetValue(name.Substring(dot + 1), out type)) continue;
                }
                if (type.EndsWith(".main+xml", StringComparison.OrdinalIgnoreCase)
                    || type.EndsWith("wordprocessingml.header+xml", StringComparison.OrdinalIgnoreCase)
                    || type.EndsWith("wordprocessingml.footer+xml", StringComparison.OrdinalIgnoreCase)
                    || type.EndsWith("wordprocessingml.footnotes+xml", StringComparison.OrdinalIgnoreCase)
                    || type.EndsWith("wordprocessingml.endnotes+xml", StringComparison.OrdinalIgnoreCase)
                    || type.EndsWith("wordprocessingml.comments+xml", StringComparison.OrdinalIgnoreCase))
                    parts.Add(name);
            }
            return parts;
        }

        // --------------------------------------------------------------- story

        /// <summary>
        /// A story part's bytes before its root element - byte-order mark, XML declaration and
        /// the whitespace after it - to copy exactly. XmlWriter can't be trusted with them: told
        /// to omit its own declaration it also drops one written for it, and otherwise it writes
        /// its own. A part without its declaration still opens in Word, but Trados read it
        /// differently: less hyperlink text, more tags. Null when the part is not UTF-8, which is
        /// then left exactly as it is.
        /// </summary>
        internal static byte[] Prolog(Stream s)
        {
            var head = new byte[1024];
            int n = 0;
            int read;
            while (n < head.Length && (read = s.Read(head, n, head.Length - n)) > 0) n += read;
            int i = 0;
            if (n >= 2 && ((head[0] == 0xFF && head[1] == 0xFE) || (head[0] == 0xFE && head[1] == 0xFF))) return null;
            if (n >= 3 && head[0] == 0xEF && head[1] == 0xBB && head[2] == 0xBF) i = 3;
            var text = Encoding.ASCII.GetString(head, i, n - i);   // one char per byte, so indexes match
            if (text.StartsWith("<?xml", StringComparison.Ordinal))
            {
                int end = text.IndexOf("?>", StringComparison.Ordinal);
                if (end < 0) return null;
                var encoding = Regex.Match(text.Substring(0, end), "encoding\\s*=\\s*[\"']([^\"']*)[\"']");
                if (encoding.Success && !encoding.Groups[1].Value.Equals("UTF-8", StringComparison.OrdinalIgnoreCase)) return null;
                i += end + 2;
            }
            while (i < n && (head[i] == ' ' || head[i] == '\t' || head[i] == '\r' || head[i] == '\n')) i++;
            var prolog = new byte[i];
            Array.Copy(head, prolog, i);
            return prolog;
        }

        /// <summary>
        /// What the cleaner writes for each character whose spelling in this part differs from
        /// XmlWriter's own (" as &amp;quot;, a line break as &amp;#10;, a literal &gt;, ...), in
        /// text and in attribute values - learned from the part's <see cref="XmlSpelling"/> census,
        /// which the safety check uses to prove nothing was respelled.
        /// </summary>
        internal sealed class Spelling
        {
            internal Dictionary<char, string> Text, Attribute;
            internal char[] TextKeys, AttributeKeys;

            internal static Spelling Of(Stream part)
            {
                var census = XmlSpelling.Of(part);
                var s = new Spelling { Text = census.WriteForms(XmlSpelling.Text), Attribute = census.WriteForms(XmlSpelling.Attribute) };
                s.TextKeys = s.Text.Keys.ToArray();
                s.AttributeKeys = s.Attribute.Keys.ToArray();
                return s;
            }
        }

        private static void WriteText(XmlWriter w, string value, Spelling spelling)
        {
            if (spelling == null || spelling.TextKeys.Length == 0 || value.IndexOfAny(spelling.TextKeys) < 0) w.WriteString(value);
            else WriteSpelled(w, value, spelling.Text, spelling.TextKeys);
        }

        private static void WriteAttribute(XmlWriter w, string prefix, string local, string ns, string value, Spelling spelling)
        {
            if (spelling == null || spelling.AttributeKeys.Length == 0 || value.IndexOfAny(spelling.AttributeKeys) < 0)
            {
                w.WriteAttributeString(prefix, local, ns, value);
                return;
            }
            w.WriteStartAttribute(prefix, local, ns);
            WriteSpelled(w, value, spelling.Attribute, spelling.AttributeKeys);
            w.WriteEndAttribute();
        }

        private static void WriteSpelled(XmlWriter w, string value, Dictionary<char, string> forms, char[] keys)
        {
            int start = 0, i;
            while ((i = value.IndexOfAny(keys, start)) >= 0)
            {
                if (i > start) w.WriteString(value.Substring(start, i - start));
                w.WriteRaw(forms[value[i]]);
                start = i + 1;
            }
            if (start < value.Length) w.WriteString(value.Substring(start));
        }

        /// <summary>
        /// Copies a story part node by node, loading and cleaning one top-level
        /// paragraph at a time (text-box paragraphs live inside one). The prolog
        /// has already been copied as bytes.
        /// </summary>
        private static void CleanStory(Stream from, Stream to, ISet<string> options, int[] counts, Spelling spelling)
        {
            bool join = options.Contains(JoinRuns);
            bool bookkeeping = options.Contains(RemoveBookkeeping);
            var readerSettings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, IgnoreWhitespace = false };
            var writerSettings = new XmlWriterSettings
            {
                Encoding = new UTF8Encoding(false),
                OmitXmlDeclaration = true,
                Indent = false,
                // Line breaks and tabs in attribute values (alt text, VML shape data) and carriage
                // returns in text are written as character references: raw, XML reads them back
                // as spaces and line feeds. Entitize is the setting that keeps every character.
                NewLineHandling = NewLineHandling.Entitize,
                CheckCharacters = false,
            };
            using (var r = XmlReader.Create(from, readerSettings))
            using (var w = XmlWriter.Create(to, writerSettings))
            {
                r.Read();
                bool inRoot = false;
                while (!r.EOF)
                {
                    if (!inRoot && (r.NodeType == XmlNodeType.XmlDeclaration || r.NodeType == XmlNodeType.Whitespace))
                    {
                        r.Read();   // part of the prolog, already copied
                        continue;
                    }
                    if (r.NodeType == XmlNodeType.Element) inRoot = true;
                    if (r.NodeType == XmlNodeType.Element && r.NamespaceURI == W && r.LocalName == "p")
                    {
                        var p = Load(r);   // leaves the reader on the next node
                        counts[0] += p.DescendantsAndSelf(WR).Count();
                        if (bookkeeping) RemoveBookkeepingFrom(p);
                        if (join) JoinIn(p);
                        counts[1] += p.DescendantsAndSelf(WR).Count();
                        Write(p, w, spelling);
                        continue;
                    }
                    if (bookkeeping && r.NodeType == XmlNodeType.Element) WriteStart(r, w, spelling, true);
                    else WriteShallow(r, w, spelling);
                    r.Read();
                }
            }
        }

        // ------------------------------------------------------------ prefixes

        private const string Xmlns = "http://www.w3.org/2000/xmlns/";

        /// <summary>
        /// The prefix a name was written with. XLinq keeps only namespaces, and when a file
        /// binds two prefixes to one namespace (ve: and mc:, in some Word 2007 files) its
        /// writer picks either. Word reads both; Trados recognises only the prefix it
        /// expects and silently skips what it no longer recognises - drawings, with their text.
        /// </summary>
        private sealed class Prefix
        {
            internal readonly string Value;
            internal Prefix(string value) { Value = value; }
        }

        private static string PrefixOf(XObject o) => o.Annotation<Prefix>()?.Value;

        /// <summary>Loads the element under the reader, noting every name's prefix. Leaves the reader on the next node.</summary>
        internal static XElement Load(XmlReader r)
        {
            var root = StartElement(r);
            var current = root;
            bool done = r.IsEmptyElement;
            while (!done)
            {
                if (!r.Read()) throw new XmlException("a story part ends inside a paragraph");
                switch (r.NodeType)
                {
                    case XmlNodeType.Element:
                        var e = StartElement(r);
                        current.Add(e);
                        if (!r.IsEmptyElement) current = e;
                        break;
                    case XmlNodeType.EndElement:
                        if (current == root) done = true;
                        else current = current.Parent;
                        break;
                    case XmlNodeType.Text:
                    case XmlNodeType.Whitespace:
                    case XmlNodeType.SignificantWhitespace:
                        current.Add(new XText(r.Value));
                        break;
                    case XmlNodeType.CDATA:
                        current.Add(new XCData(r.Value));
                        break;
                    case XmlNodeType.Comment:
                        current.Add(new XComment(r.Value));
                        break;
                    case XmlNodeType.ProcessingInstruction:
                        current.Add(new XProcessingInstruction(r.Name, r.Value));
                        break;
                }
            }
            r.Read();
            return root;
        }

        private static XElement StartElement(XmlReader r)
        {
            var e = new XElement(XName.Get(r.LocalName, r.NamespaceURI));
            e.AddAnnotation(new Prefix(r.Prefix));
            if (r.MoveToFirstAttribute())
            {
                do
                {
                    XAttribute a;
                    if (r.NamespaceURI == Xmlns)
                    {
                        a = new XAttribute(r.Prefix.Length == 0 ? XName.Get("xmlns") : XNamespace.Xmlns + r.LocalName, r.Value);
                    }
                    else
                    {
                        a = new XAttribute(XName.Get(r.LocalName, r.NamespaceURI), r.Value);
                        a.AddAnnotation(new Prefix(r.Prefix));
                    }
                    e.Add(a);
                } while (r.MoveToNextAttribute());
                r.MoveToElement();
            }
            if (!r.IsEmptyElement) e.Add(string.Empty);   // <x></x> stays that way, not <x/>
            return e;
        }

        /// <summary>Writes an element loaded by <see cref="Load"/> with its original prefixes.</summary>
        internal static void Write(XElement e, XmlWriter w, Spelling spelling = null)
        {
            w.WriteStartElement(PrefixOf(e), e.Name.LocalName, e.Name.NamespaceName);
            foreach (var a in e.Attributes())
            {
                if (!a.IsNamespaceDeclaration) WriteAttribute(w, PrefixOf(a), a.Name.LocalName, a.Name.NamespaceName, a.Value, spelling);
                else if (a.Name.NamespaceName.Length == 0) w.WriteAttributeString("xmlns", Xmlns, a.Value);
                else w.WriteAttributeString("xmlns", a.Name.LocalName, Xmlns, a.Value);
            }
            foreach (var node in e.Nodes())
            {
                switch (node)
                {
                    case XElement child: Write(child, w, spelling); break;
                    case XCData cdata: w.WriteCData(cdata.Value); break;
                    case XText text: WriteText(w, text.Value, spelling); break;
                    case XComment comment: w.WriteComment(comment.Value); break;
                    case XProcessingInstruction pi: w.WriteProcessingInstruction(pi.Target, pi.Data); break;
                }
            }
            if (e.IsEmpty) w.WriteEndElement();
            else w.WriteFullEndElement();
        }

        private static void WriteShallow(XmlReader r, XmlWriter w, Spelling spelling)
        {
            switch (r.NodeType)
            {
                case XmlNodeType.Element:
                    WriteStart(r, w, spelling, false);
                    break;
                case XmlNodeType.Text:
                    WriteText(w, r.Value, spelling);
                    break;
                case XmlNodeType.Whitespace:
                case XmlNodeType.SignificantWhitespace:
                    w.WriteWhitespace(r.Value);
                    break;
                case XmlNodeType.CDATA:
                    w.WriteCData(r.Value);
                    break;
                case XmlNodeType.EntityReference:
                    w.WriteEntityRef(r.Name);
                    break;
                case XmlNodeType.ProcessingInstruction:
                    w.WriteProcessingInstruction(r.Name, r.Value);
                    break;
                case XmlNodeType.Comment:
                    w.WriteComment(r.Value);
                    break;
                case XmlNodeType.EndElement:
                    w.WriteFullEndElement();
                    break;
            }
        }

        private static void WriteStart(XmlReader r, XmlWriter w, Spelling spelling, bool withoutRsids)
        {
            bool empty = r.IsEmptyElement;
            w.WriteStartElement(r.Prefix, r.LocalName, r.NamespaceURI);
            if (r.MoveToFirstAttribute())
            {
                do
                {
                    if (withoutRsids && r.NamespaceURI == W && r.LocalName.StartsWith("rsid", StringComparison.Ordinal)) continue;
                    WriteAttribute(w, r.Prefix, r.LocalName, r.NamespaceURI, r.Value, spelling);
                } while (r.MoveToNextAttribute());
                r.MoveToElement();
            }
            if (empty) w.WriteEndElement();
        }

        // ---------------------------------------------------------- bookkeeping

        private static void RemoveBookkeepingFrom(XElement p)
        {
            foreach (var e in p.DescendantsAndSelf())
            {
                var rsids = e.Attributes().Where(a => a.Name.NamespaceName == W && a.Name.LocalName.StartsWith("rsid", StringComparison.Ordinal)).ToList();
                foreach (var a in rsids) a.Remove();
            }
            p.Descendants(WProofErr).Remove();
            p.Descendants(WLastRendered).Remove();
        }

        // --------------------------------------------------------------- joining

        /// <summary>Inline elements whose runs are joined among themselves, never across their boundary.</summary>
        private static readonly HashSet<string> InlineContainers = new HashSet<string>(StringComparer.Ordinal)
        {
            "hyperlink", "smartTag", "customXml", "fldSimple", "ins", "del", "moveFrom", "moveTo", "dir", "bdo", "sdtContent",
        };

        /// <summary>Joins neighbouring runs with identical properties among the children of a paragraph or inline container.</summary>
        private static void JoinIn(XElement container)
        {
            XElement previous = null;
            string previousKey = null;
            char previousKind = '\0';
            foreach (var node in container.Nodes().ToList())
            {
                if (node is XText text)
                {
                    if (text.Value.Trim().Length > 0) previous = null;   // loose text: keep both sides as they are
                    continue;
                }
                if (!(node is XElement e))
                {
                    previous = null;
                    continue;
                }
                if (e.Name == WR)
                {
                    if (Joinable(e, out var key, out var kind))
                    {
                        if (previous != null && kind == previousKind && key == previousKey)
                        {
                            Append(previous, e);
                            e.Remove();
                            continue;
                        }
                        previous = e;
                        previousKey = key;
                        previousKind = kind;
                        continue;
                    }
                    JoinInTextBoxes(e);
                    previous = null;
                    continue;
                }
                if (e.Name.NamespaceName == W && InlineContainers.Contains(e.Name.LocalName))
                {
                    JoinIn(e);
                }
                else if (e.Name == WSdt)
                {
                    var content = e.Element(WSdtContent);
                    if (content != null) JoinIn(content);
                }
                else if (e.Name.NamespaceName != W || e.Name.LocalName != "pPr")
                {
                    // Bookmarks, comment ranges, equations, drawings outside runs: they stay between their runs.
                    // A w:pPr is left alone entirely, even when some producer has put runs inside it.
                    JoinInTextBoxes(e);
                }
                previous = null;
            }
        }

        /// <summary>Text boxes inside an element (a drawing, a VML picture, both halves of an AlternateContent).</summary>
        private static void JoinInTextBoxes(XElement e)
        {
            foreach (var box in e.Descendants(WTxbx).Where(b => NearestBox(b.Parent, e) == null).ToList())
                JoinInBlock(box);
        }

        private static XElement NearestBox(XElement from, XElement stop)
        {
            for (var x = from; x != null && x != stop; x = x.Parent)
                if (x.Name == WTxbx) return x;
            return null;
        }

        private static void JoinInBlock(XElement block)
        {
            foreach (var child in block.Elements().ToList())
            {
                if (child.Name == WP) JoinIn(child);
                else if (child.Name.NamespaceName == W && (child.Name.LocalName == "tbl" || child.Name.LocalName == "tr"
                         || child.Name.LocalName == "tc" || child.Name.LocalName == "sdtContent" || child.Name.LocalName == "customXml"))
                    JoinInBlock(child);
                else if (child.Name == WSdt)
                {
                    var content = child.Element(WSdtContent);
                    if (content != null) JoinInBlock(content);
                }
            }
        }

        private static readonly HashSet<string> TextElements = new HashSet<string>(StringComparer.Ordinal)
            { "t", "delText", "instrText", "delInstrText" };

        private static readonly HashSet<string> MarkElements = new HashSet<string>(StringComparer.Ordinal)
            { "tab", "br", "cr", "noBreakHyphen", "softHyphen" };

        /// <summary>
        /// A run that can be joined: properties, then only text, tabs and breaks; no loose
        /// text; no markup inside its text; text Word cannot reinterpret when it is joined.
        /// Without xml:space="preserve", Word may drop leading and trailing spaces and
        /// collapse runs of whitespace, and joining would then make them visible - such
        /// text is left in its own run. Its key is its properties as written.
        /// </summary>
        private static bool Joinable(XElement run, out string key, out char kind)
        {
            key = null;
            kind = '\0';
            XElement rPr = null;
            foreach (var node in run.Nodes())
            {
                if (node is XText t)
                {
                    if (t.Value.Trim().Length > 0) return false;
                    continue;
                }
                if (!(node is XElement c)) return false;
                if (c.Name == WRPr)
                {
                    if (rPr != null) return false;
                    rPr = c;
                    continue;
                }
                if (c.Name.NamespaceName != W) return false;
                var local = c.Name.LocalName;
                if (TextElements.Contains(local))
                {
                    if (c.HasElements) return false;
                    var value = c.Value;
                    if ((string)c.Attribute(XmlSpace) != "preserve" && value.Length > 0
                        && (char.IsWhiteSpace(value[0]) || char.IsWhiteSpace(value[value.Length - 1])
                            || value.Contains("  ") || value.IndexOfAny(new[] { '\t', '\r', '\n' }) >= 0)) return false;
                    char k = local == "t" ? 'T' : local == "delText" ? 'D' : local == "instrText" ? 'I' : 'J';
                    if (kind != '\0' && kind != k) return false;
                    kind = k;
                }
                else if (!MarkElements.Contains(local))
                {
                    return false;
                }
            }
            if (kind == '\0') kind = 'T';
            // Hidden text stays as it is: Trados makes neighbouring hidden runs one placeholder,
            // but gives each piece inside one run its own - joined, a hidden line of text and
            // tabs went from 1 tag to 7.
            if (rPr != null && rPr.Elements().Any(e => e.Name.NamespaceName == W && Hidden.Contains(e.Name.LocalName))) return false;
            key = rPr == null ? "" : PropertiesKey(rPr);
            return true;
        }

        private static readonly HashSet<string> Hidden = new HashSet<string>(StringComparer.Ordinal) { "vanish", "specVanish", "webHidden" };

        /// <summary>Properties as written, prefixes included, minus rsid attributes; an empty w:rPr is the same as none.</summary>
        private static string PropertiesKey(XElement rPr)
        {
            if (!rPr.HasElements && !rPr.Attributes().Any(a => !IsRsid(a))) return "";
            var sb = new StringBuilder();
            AppendKey(rPr, sb);
            return sb.ToString();
        }

        private static void AppendKey(XElement e, StringBuilder sb)
        {
            sb.Append('<').Append(PrefixOf(e)).Append('|').Append(e.Name.NamespaceName).Append('|').Append(e.Name.LocalName);
            foreach (var a in e.Attributes())
            {
                if (a.IsNamespaceDeclaration || IsRsid(a)) continue;
                sb.Append(' ').Append(PrefixOf(a)).Append('|').Append(a.Name.NamespaceName).Append('|').Append(a.Name.LocalName).Append("=\"").Append(a.Value).Append('"');
            }
            sb.Append('>');
            foreach (var node in e.Nodes())
            {
                if (node is XElement c) AppendKey(c, sb);
                else if (node is XText t && t.Value.Trim().Length > 0) sb.Append(t.Value);
            }
            sb.Append("</>");
        }

        private static bool IsRsid(XAttribute a) =>
            a.Name.NamespaceName == W && a.Name.LocalName.StartsWith("rsid", StringComparison.Ordinal);

        /// <summary>Moves the content of <paramref name="next"/> to the end of <paramref name="run"/>, joining neighbouring text.</summary>
        private static void Append(XElement run, XElement next)
        {
            foreach (var c in next.Elements().Where(x => x.Name != WRPr).ToList())
            {
                var last = run.Elements().LastOrDefault();
                if (last != null && last.Name == c.Name && TextElements.Contains(c.Name.LocalName))
                {
                    var joined = last.Value + c.Value;
                    last.Value = joined;
                    if (joined.Length > 0 && (char.IsWhiteSpace(joined[0]) || char.IsWhiteSpace(joined[joined.Length - 1]) || joined.Contains("  ")))
                        last.SetAttributeValue(XmlSpace, "preserve");
                }
                else
                {
                    c.Remove();
                    run.Add(c);
                }
            }
        }
    }
}
