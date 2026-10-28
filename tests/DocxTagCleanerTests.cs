using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;

namespace Supervertaler.Core.Tests
{
    /// <summary>
    /// SuperCleaner's invisible clean-up: runs with identical properties are joined
    /// and Word's bookkeeping removed, never across anything that keeps runs apart,
    /// and whenever anything is wrong the output is an exact copy of the original.
    /// </summary>
    [Tests]
    internal static class DocxTagCleanerTests
    {
        private const string Namespaces =
            "xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\" " +
            "xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\" " +
            "xmlns:wp=\"http://schemas.openxmlformats.org/drawingml/2006/wordprocessingDrawing\" " +
            "xmlns:a=\"http://schemas.openxmlformats.org/drawingml/2006/main\" " +
            "xmlns:wps=\"http://schemas.microsoft.com/office/word/2010/wordprocessingShape\"";

        private const string Styles = "<w:styles xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\"><w:docDefaults/></w:styles>";

        private static byte[] Docx(string body, string documentXml = null)
        {
            var ms = new MemoryStream();
            using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, true))
            {
                Add(zip, "[Content_Types].xml",
                    "<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\">" +
                    "<Default Extension=\"xml\" ContentType=\"application/xml\"/>" +
                    "<Override PartName=\"/word/document.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml\"/>" +
                    "<Override PartName=\"/word/styles.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.wordprocessingml.styles+xml\"/></Types>");
                Add(zip, "word/document.xml", documentXml ??
                    "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?><w:document " + Namespaces + "><w:body>" + body + "</w:body></w:document>");
                Add(zip, "word/styles.xml", Styles);
            }
            return ms.ToArray();
        }

        private static void Add(ZipArchive zip, string name, string content)
        {
            using (var w = new StreamWriter(zip.CreateEntry(name).Open(), new UTF8Encoding(false)))
                w.Write(content);
        }

        private static (DocxCleanResult result, byte[] output) Clean(byte[] docx, ISet<string> options = null)
        {
            var dir = Path.Combine(Path.GetTempPath(), "sv-cleaner-tests-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                var input = Path.Combine(dir, "in.docx");
                var output = Path.Combine(dir, "out.docx");
                File.WriteAllBytes(input, docx);
                var result = DocxTagCleaner.CleanFile(input, output, options ?? DocxTagCleaner.DefaultOptions());
                return (result, File.ReadAllBytes(output));
            }
            finally
            {
                Directory.Delete(dir, true);
            }
        }

        private static string Part(byte[] docx, string name)
        {
            using (var zip = new ZipArchive(new MemoryStream(docx)))
            using (var r = new StreamReader(zip.GetEntry(name).Open()))
                return r.ReadToEnd();
        }

        private static byte[] PartBytes(byte[] docx, string name)
        {
            using (var zip = new ZipArchive(new MemoryStream(docx)))
            using (var s = zip.GetEntry(name).Open())
            using (var m = new MemoryStream())
            {
                s.CopyTo(m);
                return m.ToArray();
            }
        }

        private static int Count(string xml, string tag) =>
            System.Text.RegularExpressions.Regex.Matches(xml, "<" + tag + "[ >/]").Count;

        private static string P(string content) => "<w:p>" + content + "</w:p>";
        private static string R(string text, string rPr = "") => "<w:r>" + rPr + "<w:t xml:space=\"preserve\">" + text + "</w:t></w:r>";
        private const string Bold = "<w:rPr><w:b/></w:rPr>";

        private static void Cleaned(DocxCleanResult r, int before, int after, string what)
        {
            Assert.True(r.Cleaned, what + ": should be cleaned, but " + r.Reason);
            Assert.Equal(before, r.RunsBefore, what + ": runs before");
            Assert.Equal(after, r.RunsAfter, what + ": runs after");
        }

        public static void IdenticalRuns_AreJoined()
        {
            var (r, output) = Clean(Docx(P(R("Hel", Bold) + R("lo", Bold) + R(" world", Bold))));
            Cleaned(r, 3, 1, "three bold runs");
            var doc = Part(output, "word/document.xml");
            Assert.Equal(1, Count(doc, "w:r"), "runs in the output");
            Assert.True(doc.Contains(">Hello world<"), "the joined text");
        }

        public static void DifferentFormatting_StaysApart()
        {
            var (r, _) = Clean(Docx(P(R("bold", Bold) + R(" plain"))));
            Cleaned(r, 2, 2, "bold then plain");
        }

        public static void Bookkeeping_IsRemovedAndNoLongerSplitsText()
        {
            var noisy = "<w:p w:rsidR=\"00A1\" w:rsidRDefault=\"00A2\"><w:proofErr w:type=\"spellStart\"/>" +
                        "<w:r w:rsidRPr=\"00B1\"><w:t>Hel</w:t></w:r><w:proofErr w:type=\"spellEnd\"/>" +
                        "<w:r w:rsidRPr=\"00B2\"><w:lastRenderedPageBreak/><w:t xml:space=\"preserve\">lo world</w:t></w:r></w:p>";
            var (r, output) = Clean(Docx(noisy));
            Cleaned(r, 2, 1, "runs split by rsids and spelling markers");
            var doc = Part(output, "word/document.xml");
            Assert.True(!doc.Contains("rsid") && !doc.Contains("proofErr") && !doc.Contains("lastRenderedPageBreak"), "bookkeeping removed");
        }

        public static void Wrappers_AreRespected()
        {
            var body = P(R("a") + "<w:hyperlink r:id=\"rId9\">" + R("b") + R("c") + "</w:hyperlink>" + R("d"));
            var (r, output) = Clean(Docx(body));
            Cleaned(r, 4, 3, "runs joined inside a hyperlink, not across it");
            Assert.True(Part(output, "word/document.xml").Contains(">bc<"), "the hyperlink's runs joined");
        }

        public static void FieldCodes_JoinOnlyWithinTheirOwnPart()
        {
            string Field(string kind) => "<w:r><w:fldChar w:fldCharType=\"" + kind + "\"/></w:r>";
            string Instr(string s) => "<w:r><w:instrText xml:space=\"preserve\">" + s + "</w:instrText></w:r>";
            var body = P(Field("begin") + Instr(" PAGE") + Instr(" \\* MERGEFORMAT ") + Field("separate") + R("1") + R("2") + Field("end"));
            var (r, _) = Clean(Docx(body));
            Cleaned(r, 7, 5, "field code runs joined, result runs joined, field characters untouched");
        }

        public static void BookmarksKeepRunsApart()
        {
            var body = P(R("a") + "<w:bookmarkStart w:id=\"1\" w:name=\"_Ref1\"/>" + R("b") + "<w:bookmarkEnd w:id=\"1\"/>" + R("c"));
            var (r, _) = Clean(Docx(body));
            Cleaned(r, 3, 3, "a bookmark between runs");
        }

        public static void TextBoxRuns_AreJoined()
        {
            var box = "<w:r><w:drawing><wp:inline><wp:extent cx=\"10\" cy=\"10\"/><wp:docPr id=\"1\" name=\"Box\"/>" +
                      "<a:graphic><a:graphicData uri=\"http://schemas.microsoft.com/office/word/2010/wordprocessingShape\">" +
                      "<wps:wsp><wps:txbx><w:txbxContent>" + P(R("In", Bold) + R("side", Bold)) + "</w:txbxContent></wps:txbx></wps:wsp>" +
                      "</a:graphicData></a:graphic></wp:inline></w:drawing></w:r>";
            var (r, _) = Clean(Docx(P(box)));
            Cleaned(r, 3, 2, "two runs inside a text box joined; the drawing's own run stays");
        }

        public static void LineBreaksInAttributes_Survive()
        {
            // A picture's alt text, and old VML shapes' data, can hold line breaks and tabs as
            // character references. Written back as raw characters, XML reads them as spaces.
            const string descr = "descr=\"one&#xA;two&#xD;&#xA;three&#x9;four\"";
            var picture = "<w:r><w:drawing><wp:inline><wp:extent cx=\"10\" cy=\"10\"/><wp:docPr id=\"1\" name=\"Picture\" " + descr + "/></wp:inline></w:drawing></w:r>";
            var (r, output) = Clean(Docx(P(R("a") + R("b") + picture)));
            Cleaned(r, 3, 2, "runs next to a picture with line breaks in its description");
            Assert.True(Part(output, "word/document.xml").Contains(descr), "the description's line breaks and tab kept");
        }

        public static void Prefixes_AreKeptExactly()
        {
            // Some Word 2007 files bind both ve: and mc: to the markup-compatibility namespace.
            // To XML they are interchangeable; Trados only recognises the prefix written, and
            // skipped every drawing a rewrite had re-prefixed - text included.
            const string mce = "http://schemas.openxmlformats.org/markup-compatibility/2006";
            var document = "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?><w:document xmlns:ve=\"" + mce + "\" xmlns:mc=\"" + mce + "\" " + Namespaces + ">" +
                           "<w:body>" + P(R("a") + R("b") +
                           "<w:r><mc:AlternateContent><mc:Choice Requires=\"wps\"><w:t>x</w:t></mc:Choice><mc:Fallback><w:t>x</w:t></mc:Fallback></mc:AlternateContent></w:r>" +
                           "<w:r><ve:AlternateContent><ve:Fallback><w:t>y</w:t></ve:Fallback></ve:AlternateContent></w:r>") +
                           "</w:body></w:document>";
            var (r, output) = Clean(Docx(null, document));
            Cleaned(r, 4, 3, "runs next to drawings with two prefixes for one namespace");
            var doc = Part(output, "word/document.xml");
            Assert.Equal(3, Count(doc, "mc:(AlternateContent|Choice|Fallback)"), "mc: elements still mc:");
            Assert.Equal(2, Count(doc, "ve:(AlternateContent|Fallback)"), "ve: elements still ve:");
        }

        public static void Prolog_IsKeptByteForByte()
        {
            // Byte-order mark, declaration and the line break after it, exactly as Word writes them.
            // Without its declaration a part still opens in Word, but Trados read it differently:
            // less hyperlink text, more tags.
            const string prolog = "﻿<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>\r\n";
            var (r, output) = Clean(Docx(null, prolog + "<w:document " + Namespaces + "><w:body>" + P(R("a") + R("b")) + "</w:body></w:document>"));
            Cleaned(r, 2, 1, "two plain runs in a part with a byte-order mark");
            var expected = new UTF8Encoding(false).GetBytes(prolog + "<w:document");
            Assert.True(PartBytes(output, "word/document.xml").Take(expected.Length).SequenceEqual(expected), "byte-order mark, declaration and line break kept");
        }

        public static void QuoteSpelling_IsKept()
        {
            // Some producers write &quot; and &apos;, Word writes " and '. Trados reads hyperlink
            // field codes raw, so the spelling shows: each part keeps its own.
            string Instr(string s) => "<w:r><w:instrText xml:space=\"preserve\">" + s + "</w:instrText></w:r>";
            var field = "<w:r><w:fldChar w:fldCharType=\"begin\"/></w:r>" + Instr(" HYPERLINK &quot;http://x") + Instr("&quot; \\o &apos;tip&apos; ") +
                        "<w:r><w:fldChar w:fldCharType=\"end\"/></w:r>";
            var (r, output) = Clean(Docx(P(field + R("it&apos;s") + R(" &quot;so&quot;"))));
            Cleaned(r, 6, 4, "field code pieces and text runs joined");
            var doc = Part(output, "word/document.xml");
            Assert.True(doc.Contains("> HYPERLINK &quot;http://x&quot; \\o &apos;tip&apos; <"), "the field code keeps &quot; and &apos;");
            Assert.True(doc.Contains(">it&apos;s &quot;so&quot;<"), "the text keeps &quot; and &apos;");

            var (r2, output2) = Clean(Docx(P(R("it's") + R(" \"so\""))));
            Cleaned(r2, 2, 1, "literal quotes");
            Assert.True(Part(output2, "word/document.xml").Contains(">it's \"so\"<"), "literal quotes stay literal");
        }

        public static void CharacterReferences_KeepTheirForm()
        {
            // Real producers wrote &#10; and &#x09; in attributes, &#x00a0; and &#38; in text, a
            // literal > in text, &quot; only in attributes: each comes back exactly as it was.
            var picture = "<w:r><w:drawing><wp:inline><wp:extent cx=\"10\" cy=\"10\"/><wp:docPr id=\"1\" name=\"P&quot;1\" descr=\"one&#10;two&#x09;three\"/></wp:inline></w:drawing></w:r>";
            var (r, output) = Clean(Docx(P(R("a&#x00a0;b &#38; c > d") + R(" say \"so\"") + picture)));
            Cleaned(r, 3, 2, "text runs joined next to a picture");
            var doc = Part(output, "word/document.xml");
            Assert.True(doc.Contains(">a&#x00a0;b &#38; c > d say \"so\"<"), "text keeps &#x00a0;, &#38;, a literal > and literal quotes");
            Assert.True(doc.Contains("descr=\"one&#10;two&#x09;three\""), "the attribute keeps &#10; and &#x09;");
        }

        public static void ReferencesInFormatting_DoNotBlockJoining()
        {
            // One producer double-escaped font names: w:ascii="&amp;quot;Calibri&amp;quot;". Joining
            // drops the second run's copy, so attribute references are compared as forms, not counted.
            const string font = "<w:rPr><w:rFonts w:ascii=\"&amp;quot;Calibri&amp;quot;\"/></w:rPr>";
            var (r, output) = Clean(Docx(P(R("a", font) + R("b", font) + R("c", font))));
            Cleaned(r, 3, 1, "three runs with a double-escaped font name");
            Assert.True(Part(output, "word/document.xml").Contains("w:ascii=\"&amp;quot;Calibri&amp;quot;\""), "the font name keeps its spelling");
        }

        public static void HiddenText_IsLeftAlone()
        {
            // Trados shows hidden text as placeholders: neighbouring hidden runs become one, but
            // each piece inside one run - text, tab, text - its own. Joined, 1 tag became 7.
            const string hidden = "<w:rPr><w:vanish/></w:rPr>";
            var body = P("<w:r>" + hidden + "<w:t>a</w:t></w:r><w:r>" + hidden + "<w:tab/></w:r><w:r>" + hidden + "<w:t>1</w:t></w:r>" + R("b") + R("c"));
            var (r, _) = Clean(Docx(body));
            Cleaned(r, 5, 4, "hidden runs stay apart; the visible ones join");
        }

        public static void UnprotectedSpaces_AreLeftAlone()
        {
            // Without xml:space="preserve", Word may drop that leading space; joined, it would show.
            var body = P("<w:r><w:t>Hello</w:t></w:r><w:r><w:t> world</w:t></w:r>");
            var (r, _) = Clean(Docx(body));
            Cleaned(r, 2, 2, "a leading space without preserve");
        }

        public static void RunsInsideAnUnclosedPPr_AreLeftAlone()
        {
            var body = "<w:p><w:pPr><w:jc w:val=\"center\"/>" + R("a") + R("b") + "</w:pPr></w:p>";
            var (r, _) = Clean(Docx(body));
            Cleaned(r, 2, 2, "runs a producer left inside w:pPr");
        }

        public static void OtherParts_AreByteIdentical()
        {
            var (r, output) = Clean(Docx(P(R("a") + R("b"))));
            Cleaned(r, 2, 1, "two plain runs");
            Assert.Equal(Styles, Part(output, "word/styles.xml"), "styles.xml");
        }

        public static void WithOptionsOff_NothingIsJoined()
        {
            var (r, _) = Clean(Docx(P(R("a") + R("b"))), new HashSet<string>());
            Cleaned(r, 2, 2, "no options");
        }

        public static void NotADocx_PassesThroughUnchanged()
        {
            var junk = Encoding.UTF8.GetBytes("not a Word file at all");
            var (r, output) = Clean(junk);
            Assert.True(!r.Cleaned, "an unreadable file is not cleaned");
            Assert.True(junk.SequenceEqual(output), "the output is the original, byte for byte");
        }

        public static void BrokenXml_PassesThroughUnchanged()
        {
            var broken = Docx(null, "<?xml version=\"1.0\"?><w:document " + Namespaces + "><w:body><w:p><w:r><w:t>cut off");
            var (r, output) = Clean(broken);
            Assert.True(!r.Cleaned, "a file with truncated XML is not cleaned");
            Assert.True(broken.SequenceEqual(output), "the output is the original, byte for byte");
        }

        public static void Options_AreDescribedForASettingsPage()
        {
            Assert.True(DocxTagCleaner.Options.Count >= 2, "options listed");
            foreach (var o in DocxTagCleaner.Options)
            {
                Assert.True(o.Id.Length > 0 && o.Name.Length > 0 && o.Explanation.Length > 20, "option " + o.Id + " has a name and an explanation");
                Assert.True(!o.ChangesAppearance && o.OnByDefault, "invisible option " + o.Id + " is on by default");
            }
            Assert.True(DocxTagCleaner.DefaultOptions().SetEquals(new[] { DocxTagCleaner.JoinRuns, DocxTagCleaner.RemoveBookkeeping }), "defaults");
        }
    }
}
