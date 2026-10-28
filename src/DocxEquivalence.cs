using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace Supervertaler.Core
{
    /// <summary>One way in which two versions of a .docx differ.</summary>
    public sealed class DocxDifference
    {
        internal DocxDifference(string part, int paragraph, string kind, string detail)
        {
            Part = part;
            Paragraph = paragraph;
            Kind = kind;
            Detail = detail;
        }

        /// <summary>Package part, e.g. <c>word/document.xml</c>.</summary>
        public string Part { get; }

        /// <summary>
        /// 1-based paragraph of the part where the two first diverge, counting every
        /// paragraph in document order, text-box paragraphs included; 0 when the
        /// difference is not inside a paragraph (a missing part, a table property).
        /// </summary>
        public int Paragraph { get; }

        /// <summary>
        /// Stable code: <c>missing-part</c>, <c>extra-part</c>, <c>part-bytes</c>,
        /// <c>text</c>, <c>formatting</c> or <c>structure</c>.
        /// </summary>
        public string Kind { get; }

        /// <summary>
        /// For people. It may quote document text, so it must only go where the
        /// document itself may go - never into a log or report that leaves the machine.
        /// </summary>
        public string Detail { get; }

        public override string ToString() =>
            Part + (Paragraph > 0 ? ", paragraph " + Paragraph : "") + ": " + Kind + " - " + Detail;
    }

    /// <summary>The verdict of <see cref="DocxEquivalence.Compare(string, string)"/>.</summary>
    public sealed class DocxComparison
    {
        internal DocxComparison(List<DocxDifference> differences, string error, int originalRuns, int candidateRuns)
        {
            Differences = differences;
            Error = error;
            OriginalRuns = originalRuns;
            CandidateRuns = candidateRuns;
        }

        /// <summary>True only when both files were read completely and nothing differs.</summary>
        public bool Equivalent => Error == null && Differences.Count == 0;

        /// <summary>The first difference in each part that differs.</summary>
        public IReadOnlyList<DocxDifference> Differences { get; }

        /// <summary>Why one of the files could not be read, or null.</summary>
        public string Error { get; }

        /// <summary>Text runs (<c>w:r</c>) in the original's story parts. Complete only when <see cref="Equivalent"/>.</summary>
        public int OriginalRuns { get; }

        /// <summary>Text runs in the candidate's story parts. Complete only when <see cref="Equivalent"/>.</summary>
        public int CandidateRuns { get; }
    }

    /// <summary>
    /// Decides whether a cleaned .docx still looks exactly like its original: the
    /// safety check that every tag-cleaner result must pass before a CAT tool
    /// sees it. Anything this cannot prove identical counts as different, so a
    /// cleaner that relies on it fails safe: on any doubt the original is used.
    ///
    /// <para><b>Story parts</b> - the main document, headers, footers, footnotes,
    /// endnotes and comments, found by content type - are compared as what they
    /// show, not as bytes. Each is read as a stream of tokens: paragraph and table
    /// properties, text together with its run properties, tabs and breaks, field
    /// codes, bookmarks, hyperlinks and other wrappers, drawings and math. Text
    /// whose run properties are identical is joined before comparing, so a run
    /// split in two, or two runs merged into one, is the same document; one
    /// character moved across a formatting boundary is not. Text-box paragraphs
    /// inside drawings are compared the same way, in place.</para>
    ///
    /// <para><b>Ignored as bookkeeping</b>: <c>w:rsid*</c> and <c>w14:paraId</c>/<c>textId</c>
    /// attributes, <c>w:proofErr</c>, <c>w:lastRenderedPageBreak</c>, the order of
    /// the settings inside a property element (<c>rPr</c>, <c>pPr</c>, <c>tblPr</c>, ... -
    /// see <see cref="PropertyContainers"/>), and the spelling of on/off values there
    /// (<c>&lt;w:b/&gt;</c> = <c>w:val="true"</c>). Lists whose order means something
    /// (column widths, columns, tab stops) keep their order, and so does any property
    /// element that some producer has left open around runs or rows.</para>
    ///
    /// <para><b>Everything else is strict.</b> Run properties are compared as written
    /// (an explicit value equal to an inherited one still counts as a change), any
    /// element the reader does not know is compared exactly, and every other part -
    /// styles, numbering, settings, media, relationships - must be byte-identical.</para>
    ///
    /// <para>Scale: both story streams are read in lockstep, so memory is bounded by
    /// the largest paragraph, not the document; this runs inside 32-bit Studio. The
    /// first difference in a part ends the comparison of that part.</para>
    /// </summary>
    public static class DocxEquivalence
    {
        public static DocxComparison Compare(string originalPath, string candidatePath)
        {
            using (var a = File.OpenRead(originalPath))
            using (var b = File.OpenRead(candidatePath))
                return Compare(a, b);
        }

        public static DocxComparison Compare(Stream original, Stream candidate)
        {
            var differences = new List<DocxDifference>();
            ZipArchive za = null, zb = null;
            try
            {
                try { za = new ZipArchive(original, ZipArchiveMode.Read, true); }
                catch (Exception ex) { return Failed("original is not a readable .docx: " + ex.Message); }
                try { zb = new ZipArchive(candidate, ZipArchiveMode.Read, true); }
                catch (Exception ex) { return Failed("candidate is not a readable .docx: " + ex.Message); }

                var ea = Entries(za);
                var eb = Entries(zb);
                HashSet<string> stories;
                try { stories = StoryParts(za); }
                catch (Exception ex) { return Failed("original has no readable [Content_Types].xml: " + ex.Message); }
                if (stories.Count == 0) return Failed("original has no main document part");

                foreach (var name in ea.Keys.Where(n => !eb.ContainsKey(n)).OrderBy(n => n, StringComparer.Ordinal))
                    differences.Add(new DocxDifference(name, 0, "missing-part", "the candidate has no " + name));
                foreach (var name in eb.Keys.Where(n => !ea.ContainsKey(n)).OrderBy(n => n, StringComparer.Ordinal))
                    differences.Add(new DocxDifference(name, 0, "extra-part", "the candidate adds " + name));

                int runsA = 0, runsB = 0;
                foreach (var name in ea.Keys.Where(eb.ContainsKey).OrderBy(n => n, StringComparer.Ordinal))
                {
                    if (stories.Contains(name))
                    {
                        var counts = new int[2];
                        var diff = !Prolog(ea[name]).SequenceEqual(Prolog(eb[name]))
                            ? new DocxDifference(name, 0, "structure", "the byte-order mark or XML declaration before the content changed")
                            : CompareStory(name, ea[name], eb[name], counts) ?? ComparePrefixes(name, ea[name], eb[name])
                              ?? CompareSpelling(name, ea[name], eb[name]);
                        runsA += counts[0];
                        runsB += counts[1];
                        if (diff != null) differences.Add(diff);
                    }
                    else if (!SameBytes(ea[name], eb[name]))
                    {
                        differences.Add(new DocxDifference(name, 0, "part-bytes", name + " is not byte-identical"));
                    }
                }
                return new DocxComparison(differences, null, runsA, runsB);
            }
            catch (Exception ex)
            {
                // Whatever went wrong, the answer is "not proven equivalent" - never an exception a caller might ignore.
                return Failed("could not compare: " + ex.GetType().Name + ": " + ex.Message);
            }
            finally
            {
                za?.Dispose();
                zb?.Dispose();
            }
        }

        private static DocxComparison Failed(string error) =>
            new DocxComparison(new List<DocxDifference>(), error, 0, 0);

        private static Dictionary<string, ZipArchiveEntry> Entries(ZipArchive zip)
        {
            // OPC part names are case-insensitive, and some producers write Windows separators.
            var map = new Dictionary<string, ZipArchiveEntry>(StringComparer.OrdinalIgnoreCase);
            foreach (var e in zip.Entries)
                if (!e.FullName.EndsWith("/", StringComparison.Ordinal))
                    map[PartName(e)] = e;
            return map;
        }

        // ------------------------------------------------------------------ parts

        private static string PartName(ZipArchiveEntry e) => e.FullName.Replace('\\', '/');

        private static readonly string[] StoryContentTypeEndings =
        {
            ".main+xml",                          // document, template, macro-enabled variants
            "wordprocessingml.header+xml",
            "wordprocessingml.footer+xml",
            "wordprocessingml.footnotes+xml",
            "wordprocessingml.endnotes+xml",
            "wordprocessingml.comments+xml",
        };

        /// <summary>
        /// Parts whose content type makes them a story. OPC gives a part its type by an
        /// Override for that part, or else by the Default for its extension - some
        /// producers declare the main document only that second way.
        /// </summary>
        private static HashSet<string> StoryParts(ZipArchive zip)
        {
            var ct = zip.Entries.FirstOrDefault(e => e.FullName.Equals("[Content_Types].xml", StringComparison.OrdinalIgnoreCase));
            if (ct == null) throw new InvalidDataException("missing");
            var defaults = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var overrides = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            using (var s = ct.Open())
            using (var r = XmlReader.Create(s, ReaderSettings()))
            {
                while (r.Read())
                {
                    if (r.NodeType != XmlNodeType.Element) continue;
                    var type = r.GetAttribute("ContentType") ?? "";
                    if (r.LocalName == "Override")
                        overrides[(r.GetAttribute("PartName") ?? "").TrimStart('/')] = type;
                    else if (r.LocalName == "Default")
                        defaults[r.GetAttribute("Extension") ?? ""] = type;
                }
            }

            var parts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var entry in zip.Entries)
            {
                var name = PartName(entry);
                if (name.EndsWith("/", StringComparison.Ordinal)) continue;
                if (!overrides.TryGetValue(name, out var type))
                {
                    var dot = name.LastIndexOf('.');
                    if (dot < 0 || !defaults.TryGetValue(name.Substring(dot + 1), out type)) continue;
                }
                if (StoryContentTypeEndings.Any(end => type.EndsWith(end, StringComparison.OrdinalIgnoreCase)))
                    parts.Add(name);
            }
            return parts;
        }

        private static bool SameBytes(ZipArchiveEntry a, ZipArchiveEntry b)
        {
            if (a.Length != b.Length) return false;
            using (var sa = a.Open())
            using (var sb = b.Open())
            {
                var ba = new byte[81920];
                var bb = new byte[81920];
                while (true)
                {
                    int na = ReadFully(sa, ba);
                    int nb = ReadFully(sb, bb);
                    if (na != nb) return false;
                    if (na == 0) return true;
                    for (int i = 0; i < na; i++)
                        if (ba[i] != bb[i]) return false;
                }
            }
        }

        /// <summary>
        /// A story part's bytes before its root element: byte-order mark, XML declaration,
        /// whitespace. To XML they say little; Trados reads a part without its declaration
        /// differently (it extracted less hyperlink text, and added tags), so they must match.
        /// </summary>
        private static byte[] Prolog(ZipArchiveEntry part)
        {
            var head = new byte[1024];
            int n;
            using (var s = part.Open()) n = ReadFully(s, head);
            int i = 0;
            while (i < n && !(head[i] == '<' && i + 1 < n && head[i + 1] != '?' && head[i + 1] != '!')) i++;
            return head.Take(i).ToArray();
        }

        private static int ReadFully(Stream s, byte[] buffer)
        {
            int total = 0;
            while (total < buffer.Length)
            {
                int n = s.Read(buffer, total, buffer.Length - total);
                if (n == 0) break;
                total += n;
            }
            return total;
        }

        private static XmlReaderSettings ReaderSettings() => new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            IgnoreComments = true,
            IgnoreProcessingInstructions = true,
            IgnoreWhitespace = false,
        };

        // ---------------------------------------------------------------- stories

        private static DocxDifference CompareStory(string part, ZipArchiveEntry a, ZipArchiveEntry b, int[] runs)
        {
            using (var sa = a.Open())
            using (var sb = b.Open())
            using (var ra = XmlReader.Create(sa, ReaderSettings()))
            using (var rb = XmlReader.Create(sb, ReaderSettings()))
            {
                var ta = new StoryReader(ra);
                var tb = new StoryReader(rb);
                using (var ia = ta.Tokens().GetEnumerator())
                using (var ib = tb.Tokens().GetEnumerator())
                {
                    try
                    {
                        while (true)
                        {
                            bool ha = ia.MoveNext();
                            bool hb = ib.MoveNext();
                            if (!ha && !hb) return null;
                            if (ha != hb)
                            {
                                var left = ha ? ia.Current : ib.Current;
                                return new DocxDifference(part, Math.Max(ta.Paragraphs, tb.Paragraphs), "structure",
                                    (ha ? "the candidate ends early; the original goes on with " : "the candidate goes on with ") + Describe(left));
                            }
                            if (!ia.Current.Equals(ib.Current))
                            {
                                var a1 = ia.Current;
                                var b1 = ib.Current;
                                var paragraph = ta.Paragraphs;
                                if (Token.IsText(a1.Kind) && a1.Kind == b1.Kind && a1.Props == b1.Props && a1.Text != b1.Text
                                    && (a1.Text.StartsWith(b1.Text, StringComparison.Ordinal) || b1.Text.StartsWith(a1.Text, StringComparison.Ordinal)))
                                {
                                    // Same start, one side stops early: what follows on that side says whether a
                                    // formatting boundary moved or the structure changed.
                                    var shorter = a1.Text.Length < b1.Text.Length ? ia : ib;
                                    bool moreText = shorter.MoveNext() && Token.IsText(shorter.Current.Kind);
                                    return new DocxDifference(part, paragraph, moreText ? "formatting" : "structure",
                                        (moreText ? "a formatting boundary moved: " : "the text is cut off by a structural change: ")
                                        + Quote(a1.Text) + " became " + Quote(b1.Text));
                                }
                                return Difference(part, paragraph, a1, b1);
                            }
                        }
                    }
                    finally
                    {
                        runs[0] = ta.Runs;
                        runs[1] = tb.Runs;
                    }
                }
            }
        }

        /// <summary>
        /// Every element and attribute name must keep the prefix it is written with. To XML,
        /// two prefixes bound to one namespace make the same name; to Trados they do not - in
        /// files that bind both ve: and mc:, it skipped every drawing whose mc: had become ve:,
        /// text and all. A second, independent pass over the part: per name, the prefixes in
        /// document order with repeats collapsed, so joined runs (w:r is still just "w") pass.
        /// Names only one side uses - removed bookkeeping - are left to the token comparison.
        /// </summary>
        private static DocxDifference ComparePrefixes(string part, ZipArchiveEntry a, ZipArchiveEntry b)
        {
            var pa = PrefixUse(a);
            var pb = PrefixUse(b);
            foreach (var name in pa.Keys.Where(pb.ContainsKey).OrderBy(n => n, StringComparer.Ordinal))
            {
                if (!pa[name].SequenceEqual(pb[name]))
                    return new DocxDifference(part, 0, "structure", name + " is written with prefix " + string.Join(", ", pa[name])
                        + " in the original and " + string.Join(", ", pb[name]) + " in the candidate");
            }
            return null;
        }

        /// <summary>
        /// Characters XML lets a producer spell more than one way must keep their spelling
        /// (see <see cref="XmlSpelling"/>): Trados reads hyperlink field codes raw, and showed one
        /// written with &amp;quot; ten characters longer than the same code written with ".
        /// </summary>
        private static DocxDifference CompareSpelling(string part, ZipArchiveEntry a, ZipArchiveEntry b)
        {
            XmlSpelling sa, sb;
            using (var s = a.Open()) sa = XmlSpelling.Of(s);
            using (var s = b.Open()) sb = XmlSpelling.Of(s);
            var why = sa.Differs(sb);
            return why == null ? null : new DocxDifference(part, 0, "structure", why);
        }

        private static Dictionary<string, List<string>> PrefixUse(ZipArchiveEntry part)
        {
            var use = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            void Note(string name, string prefix)
            {
                if (!use.TryGetValue(name, out var list)) use[name] = list = new List<string>();
                if (list.Count == 0 || list[list.Count - 1] != prefix) list.Add(prefix);
            }
            using (var s = part.Open())
            using (var r = XmlReader.Create(s, ReaderSettings()))
            {
                while (r.Read())
                {
                    if (r.NodeType != XmlNodeType.Element) continue;
                    Note("{" + r.NamespaceURI + "}" + r.LocalName, r.Prefix);
                    if (r.MoveToFirstAttribute())
                    {
                        do
                        {
                            if (r.NamespaceURI.Length > 0 && r.NamespaceURI != "http://www.w3.org/2000/xmlns/")
                                Note("@{" + r.NamespaceURI + "}" + r.LocalName, r.Prefix);
                        } while (r.MoveToNextAttribute());
                        r.MoveToElement();
                    }
                }
            }
            return use;
        }

        private static DocxDifference Difference(string part, int paragraph, Token a, Token b)
        {
            if (Token.IsText(a.Kind) && a.Kind == b.Kind)
            {
                if (a.Props == b.Props)
                    return new DocxDifference(part, paragraph, "text", "text differs: " + Quote(a.Text) + " became " + Quote(b.Text));
                return new DocxDifference(part, paragraph, "formatting",
                    "formatting differs at " + Quote(a.Text) + " / " + Quote(b.Text) + ": " + Short(a.Props) + " became " + Short(b.Props));
            }
            return new DocxDifference(part, paragraph, "structure", Describe(a) + " became " + Describe(b));
        }

        private static string Describe(Token t) =>
            Token.IsText(t.Kind) ? "text " + Quote(t.Text) : Short(t.Text) + (t.Props.Length > 0 ? " " + Short(t.Props) : "");

        private static string Quote(string text)
        {
            var visible = new StringBuilder();
            foreach (var c in text.Length > 60 ? text.Substring(0, 60) : text)
                visible.Append(c >= '' && c <= '' ? '¤' : c);   // our markers for tabs, breaks, symbols
            return "'" + visible + (text.Length > 60 ? "…" : "") + "'";
        }

        private static string Short(string s) => s.Length > 120 ? s.Substring(0, 120) + "…" : s;

        // ----------------------------------------------------------------- tokens

        private readonly struct Token : IEquatable<Token>
        {
            public Token(char kind, string props, string text)
            {
                Kind = kind;
                Props = props ?? "";
                Text = text ?? "";
            }

            /// <summary>T text, D deleted text, I field code, J deleted field code, O anything else.</summary>
            public readonly char Kind;
            public readonly string Props;
            public readonly string Text;

            public static bool IsText(char kind) => kind == 'T' || kind == 'D' || kind == 'I' || kind == 'J';

            public bool Equals(Token other) =>
                Kind == other.Kind && string.Equals(Props, other.Props, StringComparison.Ordinal)
                && string.Equals(Text, other.Text, StringComparison.Ordinal);

            public override bool Equals(object obj) => obj is Token t && Equals(t);
            public override int GetHashCode() => Kind ^ Text.GetHashCode();
        }

        // In-text markers for run content that is not a character. Private-use code
        // points, so a literal character in w:t can never pass for one of these.
        private const string TabMark = "";
        private const string BreakOpen = "", BreakClose = "";
        private const string CarriageReturnMark = "";
        private const string NoBreakHyphenMark = "";
        private const string SoftHyphenMark = "";
        private const string SymbolOpen = "", SymbolClose = "";
        private const string PositionalTabOpen = "", PositionalTabClose = "";
        private const string StrayElementMark = "";

        private const string W = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
        private const string W14 = "http://schemas.microsoft.com/office/word/2010/wordml";

        private static readonly Dictionary<string, string> Prefixes = new Dictionary<string, string>
        {
            [W] = "w",
            [W14] = "w14",
            ["http://schemas.openxmlformats.org/officeDocument/2006/relationships"] = "r",
            ["http://schemas.openxmlformats.org/drawingml/2006/main"] = "a",
            ["http://schemas.openxmlformats.org/drawingml/2006/wordprocessingDrawing"] = "wp",
            ["http://schemas.openxmlformats.org/drawingml/2006/picture"] = "pic",
            ["http://schemas.openxmlformats.org/markup-compatibility/2006"] = "mc",
            ["http://schemas.microsoft.com/office/word/2010/wordprocessingShape"] = "wps",
            ["http://schemas.openxmlformats.org/officeDocument/2006/math"] = "m",
            ["urn:schemas-microsoft-com:vml"] = "v",
            ["urn:schemas-microsoft-com:office:office"] = "o",
        };

        /// <summary>ST_OnOff elements: absent value, true, 1 and on all mean on.</summary>
        private static readonly HashSet<string> OnOff = new HashSet<string>(StringComparer.Ordinal)
        {
            "b", "bCs", "i", "iCs", "caps", "smallCaps", "strike", "dstrike", "outline", "shadow",
            "emboss", "imprint", "noProof", "snapToGrid", "vanish", "webHidden", "rtl", "cs",
            "specVanish", "oMath", "keepNext", "keepLines", "pageBreakBefore", "widowControl",
            "suppressLineNumbers", "suppressAutoHyphens", "kinsoku", "wordWrap", "overflowPunct",
            "topLinePunct", "autoSpaceDE", "autoSpaceDN", "bidi", "adjustRightInd",
            "contextualSpacing", "mirrorIndents", "suppressOverlap",
        };

        /// <summary>
        /// Property elements whose children are an unordered set (each child a different
        /// setting), so child order does not count. Lists whose order means something -
        /// w:tblGrid's column widths, w:cols, w:tabs - are deliberately not here.
        /// </summary>
        private static readonly HashSet<string> PropertyContainers = new HashSet<string>(StringComparer.Ordinal)
        {
            "rPr", "pPr", "tblPr", "trPr", "tcPr", "tblPrEx", "sectPr", "sdtPr", "sdtEndPr", "customXmlPr",
            "smartTagPr", "rPrChange", "pPrChange", "tblPrChange", "trPrChange", "tcPrChange", "sectPrChange",
            "tblBorders", "tcBorders", "pBdr", "tblCellMar", "tcMar", "numPr",
        };

        /// <summary>
        /// Story content. Some producers leave a property element open around it (runs
        /// inside w:pPr, table rows inside w:tblGrid); a container holding any of these
        /// keeps its children in order, so nothing in it can move unnoticed.
        /// </summary>
        private static readonly HashSet<string> Content = new HashSet<string>(StringComparer.Ordinal)
        {
            "p", "r", "t", "tbl", "tr", "tc", "hyperlink", "sdt", "sdtContent", "fldSimple", "ins", "del",
            "moveFrom", "moveTo", "smartTag", "customXml", "bookmarkStart", "bookmarkEnd", "drawing", "pict",
            "txbxContent", "tab", "br", "instrText", "delText", "fldChar",
        };

        private static string QName(string ns, string local) =>
            Prefixes.TryGetValue(ns, out var p) ? p + ":" + local : "{" + ns + "}" + local;

        private static bool IsBookkeeping(string ns, string local) =>
            (ns == W && local.StartsWith("rsid", StringComparison.Ordinal))
            || (ns == W14 && (local == "paraId" || local == "textId"));

        // ------------------------------------------------------------ the reader

        private enum Mode { Block, Para, Run, Text }

        private sealed class Frame
        {
            public Mode Mode;
            public string EndToken;
            public char TextKind;
            public StringBuilder Text;
            public string Props = "";
        }

        /// <summary>Reads one story part as a stream of tokens, joining text with identical properties.</summary>
        private sealed class StoryReader
        {
            private readonly XmlReader _r;
            private readonly StoryReader _outer;
            private int _paragraphs;
            private int _runs;

            public StoryReader(XmlReader reader, StoryReader outer = null)
            {
                _r = reader;
                _outer = outer;
            }

            public int Paragraphs => _outer?.Paragraphs ?? _paragraphs;
            public int Runs => _outer?.Runs ?? _runs;

            private void CountParagraph()
            {
                if (_outer != null) _outer.CountParagraph(); else _paragraphs++;
            }

            private void CountRun()
            {
                if (_outer != null) _outer.CountRun(); else _runs++;
            }

            public IEnumerable<Token> Tokens()
            {
                char kind = '\0';
                string props = null;
                StringBuilder text = null;
                foreach (var t in Raw())
                {
                    if (Token.IsText(t.Kind))
                    {
                        if (text != null && kind == t.Kind && string.Equals(props, t.Props, StringComparison.Ordinal))
                        {
                            text.Append(t.Text);
                            continue;
                        }
                        if (text != null) yield return new Token(kind, props, text.ToString());
                        kind = t.Kind;
                        props = t.Props;
                        text = new StringBuilder(t.Text);
                        continue;
                    }
                    if (text != null)
                    {
                        yield return new Token(kind, props, text.ToString());
                        text = null;
                    }
                    yield return t;
                }
                if (text != null) yield return new Token(kind, props, text.ToString());
            }

            internal IEnumerable<Token> Raw()
            {
                var frames = new Stack<Frame>();
                var output = new List<Token>();
                while (_r.Read())
                {
                    switch (_r.NodeType)
                    {
                        case XmlNodeType.Element:
                            OnElement(frames, output);
                            break;
                        case XmlNodeType.EndElement:
                            OnEnd(frames, output);
                            break;
                        case XmlNodeType.Text:
                        case XmlNodeType.CDATA:
                        case XmlNodeType.Whitespace:
                        case XmlNodeType.SignificantWhitespace:
                            if (frames.Count > 0 && frames.Peek().Mode == Mode.Text)
                                frames.Peek().Text.Append(_r.Value);
                            else if (_r.Value.Trim().Length > 0)   // formatting whitespace between elements does not count
                                output.Add(new Token('O', "", "stray text " + _r.Value));
                            break;
                    }
                    if (output.Count > 0)
                    {
                        foreach (var t in output) yield return t;
                        output.Clear();
                    }
                }
            }

            private void OnEnd(Stack<Frame> frames, List<Token> output)
            {
                var f = frames.Pop();
                Close(f, frames, output);
            }

            private static void Close(Frame f, Stack<Frame> frames, List<Token> output)
            {
                if (f.Mode == Mode.Text)
                {
                    if (f.Text.Length > 0) output.Add(new Token(f.TextKind, f.Props, f.Text.ToString()));
                    return;
                }
                if (f.EndToken != null) output.Add(new Token('O', "", f.EndToken));
            }

            private void Push(Stack<Frame> frames, List<Token> output, Frame f, bool empty)
            {
                if (empty) Close(f, frames, output);
                else frames.Push(f);
            }

            private void OnElement(Stack<Frame> frames, List<Token> output)
            {
                bool empty = _r.IsEmptyElement;
                string ns = _r.NamespaceURI, local = _r.LocalName;
                bool w = ns == W;

                if (frames.Count == 0)
                {
                    output.Add(new Token('O', "", "<" + QName(ns, local) + AttributesHere()));
                    Push(frames, output, new Frame { Mode = Mode.Block, EndToken = "/" + QName(ns, local) }, empty);
                    return;
                }

                var top = frames.Peek();
                switch (top.Mode)
                {
                    case Mode.Block:
                        if (w && local == "p")
                        {
                            CountParagraph();
                            output.Add(new Token('O', "", "<p"));
                            Push(frames, output, new Frame { Mode = Mode.Para, EndToken = "/p" }, empty);
                        }
                        else if (w && (local == "tbl" || local == "tr" || local == "tc" || local == "sdt" || local == "customXml"
                                       || local == "footnote" || local == "endnote" || local == "comment"))
                        {
                            output.Add(new Token('O', "", "<" + local + AttributesHere()));
                            Push(frames, output, new Frame { Mode = Mode.Block, EndToken = "/" + local }, empty);
                        }
                        else if (w && (local == "body" || local == "txbxContent" || local == "sdtContent"))
                        {
                            Push(frames, output, new Frame { Mode = Mode.Block }, empty);
                        }
                        else if (w && (local == "tblPr" || local == "tblGrid" || local == "trPr" || local == "tcPr" || local == "tblPrEx"
                                       || local == "sectPr" || local == "sdtPr" || local == "sdtEndPr" || local == "customXmlPr"))
                        {
                            output.Add(new Token('O', "", local + " " + Properties()));
                        }
                        else
                        {
                            Opaque(output, "");
                        }
                        break;

                    case Mode.Para:
                        if (w && local == "pPr")
                        {
                            output.Add(new Token('O', "", "pPr " + Properties()));
                        }
                        else if (w && local == "r")
                        {
                            CountRun();
                            Push(frames, output, new Frame { Mode = Mode.Run }, empty);
                        }
                        else if (w && local == "proofErr")
                        {
                            Consume();
                        }
                        else if (w && (local == "hyperlink" || local == "smartTag" || local == "customXml" || local == "fldSimple"
                                       || local == "ins" || local == "del" || local == "moveFrom" || local == "moveTo"
                                       || local == "dir" || local == "bdo" || local == "sdt"))
                        {
                            output.Add(new Token('O', "", "<" + local + AttributesHere()));
                            Push(frames, output, new Frame { Mode = Mode.Para, EndToken = "/" + local }, empty);
                        }
                        else if (w && local == "sdtContent")
                        {
                            Push(frames, output, new Frame { Mode = Mode.Para }, empty);
                        }
                        else if (w && (local == "sdtPr" || local == "sdtEndPr" || local == "smartTagPr" || local == "customXmlPr"))
                        {
                            output.Add(new Token('O', "", local + " " + Properties()));
                        }
                        else
                        {
                            Opaque(output, "");
                        }
                        break;

                    case Mode.Run:
                        if (!w)
                        {
                            Opaque(output, top.Props);
                            break;
                        }
                        switch (local)
                        {
                            case "rPr":
                                // An empty w:rPr is no direct formatting, the same as none.
                                var props = Properties();
                                top.Props = props == EmptyRunProperties ? "" : props;
                                break;
                            case "t":
                            case "delText":
                            case "instrText":
                            case "delInstrText":
                                var kind = local == "t" ? 'T' : local == "delText" ? 'D' : local == "instrText" ? 'I' : 'J';
                                Push(frames, output, new Frame { Mode = Mode.Text, TextKind = kind, Text = new StringBuilder(), Props = top.Props }, empty);
                                break;
                            case "tab":
                                Mark(output, top, TabMark);
                                break;
                            case "br":
                                Mark(output, top, BreakOpen + AttributesHere() + BreakClose);
                                break;
                            case "cr":
                                Mark(output, top, CarriageReturnMark);
                                break;
                            case "noBreakHyphen":
                                Mark(output, top, NoBreakHyphenMark);
                                break;
                            case "softHyphen":
                                Mark(output, top, SoftHyphenMark);
                                break;
                            case "sym":
                                Mark(output, top, SymbolOpen + AttributesHere() + SymbolClose);
                                break;
                            case "ptab":
                                Mark(output, top, PositionalTabOpen + AttributesHere() + PositionalTabClose);
                                break;
                            case "lastRenderedPageBreak":
                                Consume();
                                break;
                            default:
                                Opaque(output, top.Props);
                                break;
                        }
                        break;

                    case Mode.Text:
                        // Markup inside w:t is not valid WordprocessingML; keep it, exactly.
                        top.Text.Append(StrayElementMark).Append(Canonical(Load(), null));
                        break;
                }
            }

            private void Mark(List<Token> output, Frame run, string mark)
            {
                // A tab or break is part of the run's text for joining, but its markup must not hide anything.
                if (!_r.IsEmptyElement)
                {
                    var e = Load();
                    if (e.HasElements || e.Value.Length > 0) mark += StrayElementMark + Canonical(e, null);
                }
                output.Add(new Token('T', run.Props, mark));
            }

            /// <summary>An element compared exactly, except that text boxes inside it are read as stories in place.</summary>
            private void Opaque(List<Token> output, string props)
            {
                var e = Load();
                var boxes = new HashSet<XElement>(e.Descendants(XName.Get("txbxContent", W))
                    .Where(b => !b.Ancestors(XName.Get("txbxContent", W)).Any(a => a != b && IsWithin(a, e))));
                foreach (var box in boxes)
                {
                    using (var reader = box.CreateReader())
                    {
                        var inner = new StoryReader(reader, this);
                        foreach (var t in inner.Raw()) output.Add(t);
                    }
                }
                var canonical = Canonical(e, boxes);
                output.Add(new Token('O', props, QName(e.Name.NamespaceName, e.Name.LocalName) + "#" + Hash(canonical)));
            }

            private static bool IsWithin(XElement node, XElement root)
            {
                for (var p = node; p != null; p = p.Parent)
                    if (p == root) return true;
                return false;
            }

            /// <summary>
            /// The canonical form of the property element under the reader, read straight
            /// from the stream (an OCR document has one per run - tens of thousands - so no
            /// tree is built). Leaves the reader on the element's end, as ReadSubtree does.
            /// </summary>
            private string Properties() => CanonicalHere(_r);

            private static readonly string EmptyRunProperties = "<" + QName(W, "rPr") + "></>";

            private XElement Load()
            {
                using (var sub = _r.ReadSubtree())
                    return XElement.Load(sub, LoadOptions.PreserveWhitespace);
            }

            private void Consume()
            {
                if (_r.IsEmptyElement) return;
                using (var sub = _r.ReadSubtree())
                    while (sub.Read()) { }
            }

            private string AttributesHere()
            {
                var list = new List<string>();
                if (_r.MoveToFirstAttribute())
                {
                    do
                    {
                        if (_r.NamespaceURI == "http://www.w3.org/2000/xmlns/") continue;
                        if (IsBookkeeping(_r.NamespaceURI, _r.LocalName)) continue;
                        list.Add(QName(_r.NamespaceURI, _r.LocalName) + "=\"" + _r.Value + "\"");
                    } while (_r.MoveToNextAttribute());
                    _r.MoveToElement();
                }
                list.Sort(StringComparer.Ordinal);
                return list.Count == 0 ? "" : " " + string.Join(" ", list);
            }
        }

        // ----------------------------------------------------- canonical form

        /// <summary>
        /// Strict canonical form of an element compared as a whole (a drawing, an
        /// equation, anything unknown): equal for two elements exactly when only
        /// attribute order, namespace prefixes, bookkeeping attributes or formatting
        /// whitespace differ. Child order counts. Elements in
        /// <paramref name="placeholders"/> are replaced by a marker - text boxes,
        /// which are compared as stories instead.
        /// </summary>
        private static string Canonical(XElement e, HashSet<XElement> placeholders)
        {
            var sb = new StringBuilder();
            Canonical(e, placeholders, sb);
            return sb.ToString();
        }

        private static void Canonical(XElement e, HashSet<XElement> placeholders, StringBuilder sb)
        {
            if (placeholders != null && placeholders.Contains(e))
            {
                sb.Append("[txbx]");
                return;
            }
            sb.Append('<').Append(QName(e.Name.NamespaceName, e.Name.LocalName));
            foreach (var a in e.Attributes()
                .Where(a => !a.IsNamespaceDeclaration && !IsBookkeeping(a.Name.NamespaceName, a.Name.LocalName))
                .Select(a => QName(a.Name.NamespaceName, a.Name.LocalName) + "=\"" + a.Value + "\"")
                .OrderBy(s => s, StringComparer.Ordinal))
                sb.Append(' ').Append(a);
            sb.Append('>');

            if (e.HasElements)
            {
                foreach (var node in e.Nodes())
                {
                    if (node is XElement child)
                    {
                        // Bookkeeping is bookkeeping here too (an equation can hold a lastRenderedPageBreak).
                        if (child.Name.NamespaceName == W && (child.Name.LocalName == "proofErr" || child.Name.LocalName == "lastRenderedPageBreak")) continue;
                        Canonical(child, placeholders, sb);
                    }
                    else if (node is XText text && text.Value.Trim().Length > 0)
                        sb.Append('"').Append(text.Value).Append('"');   // mixed content: keep it, in place
                }
            }
            else
            {
                sb.Append(e.Value);
            }
            sb.Append("</>");
        }

        /// <summary>
        /// Canonical form of the property element under <paramref name="r"/>, read
        /// from the stream: as <see cref="Canonical(XElement, HashSet{XElement})"/>,
        /// except that the children of a <see cref="PropertyContainers"/> element are an
        /// unordered set, and on/off values directly inside one are normalised.
        /// </summary>
        private static string CanonicalHere(XmlReader r, bool inContainer = false)
        {
            string ns = r.NamespaceURI, local = r.LocalName;
            bool container = ns == W && PropertyContainers.Contains(local);
            bool empty = r.IsEmptyElement;
            var attributes = new List<string>();
            bool onlyVal = true;
            string val = null;
            if (r.MoveToFirstAttribute())
            {
                do
                {
                    if (r.NamespaceURI == "http://www.w3.org/2000/xmlns/" || IsBookkeeping(r.NamespaceURI, r.LocalName)) continue;
                    if (r.NamespaceURI == W && r.LocalName == "val") val = r.Value; else onlyVal = false;
                    attributes.Add(QName(r.NamespaceURI, r.LocalName) + "=\"" + r.Value + "\"");
                } while (r.MoveToNextAttribute());
                r.MoveToElement();
            }

            var sb = new StringBuilder();
            sb.Append('<').Append(QName(ns, local));
            if (inContainer && ns == W && OnOff.Contains(local) && onlyVal)
            {
                var v = (val ?? "true").Trim().ToLowerInvariant();
                sb.Append(v == "0" || v == "false" || v == "off" ? " =0" : " =1");
            }
            else
            {
                attributes.Sort(StringComparer.Ordinal);
                foreach (var a in attributes) sb.Append(' ').Append(a);
            }
            sb.Append('>');

            if (!empty)
            {
                List<string> children = null;
                bool holdsContent = false;
                var text = new StringBuilder();
                while (r.Read())
                {
                    if (r.NodeType == XmlNodeType.Element)
                    {
                        if (r.NamespaceURI == W && Content.Contains(r.LocalName)) holdsContent = true;
                        (children ?? (children = new List<string>())).Add(CanonicalHere(r, container));
                    }
                    else if (r.NodeType == XmlNodeType.EndElement)
                        break;
                    else if (r.NodeType == XmlNodeType.Text || r.NodeType == XmlNodeType.CDATA
                             || r.NodeType == XmlNodeType.Whitespace || r.NodeType == XmlNodeType.SignificantWhitespace)
                        text.Append(r.Value);
                }
                if (children != null)
                {
                    if (text.ToString().Trim().Length > 0) { children.Add("\"" + text + "\""); holdsContent = true; }   // mixed content: keep it, in order
                    if (container && !holdsContent) children.Sort(StringComparer.Ordinal);
                    foreach (var c in children) sb.Append(c);
                }
                else
                {
                    sb.Append(text);
                }
            }
            sb.Append("</>");
            return sb.ToString();
        }

        private static string Hash(string s)
        {
            using (var sha = SHA256.Create())
            {
                var bytes = sha.ComputeHash(Encoding.UTF8.GetBytes(s));
                var hex = new StringBuilder(24);
                for (int i = 0; i < 12; i++) hex.Append(bytes[i].ToString("x2"));
                return hex.ToString();
            }
        }
    }
}
