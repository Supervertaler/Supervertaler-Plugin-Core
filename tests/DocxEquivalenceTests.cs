using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;

namespace Supervertaler.Core.Tests
{
    /// <summary>
    /// The safety check every tag-cleaner result must pass. Two halves, both
    /// required: changes that cannot alter how a document looks (runs split or
    /// joined, Word's bookkeeping) must pass, and every kind of real damage must be
    /// caught - including one character moved across a formatting boundary, which
    /// leaves the text identical.
    /// </summary>
    [Tests]
    internal static class DocxEquivalenceTests
    {
        private const string Namespaces =
            "xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\" " +
            "xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\" " +
            "xmlns:wp=\"http://schemas.openxmlformats.org/drawingml/2006/wordprocessingDrawing\" " +
            "xmlns:a=\"http://schemas.openxmlformats.org/drawingml/2006/main\" " +
            "xmlns:wps=\"http://schemas.microsoft.com/office/word/2010/wordprocessingShape\" " +
            "xmlns:w14=\"http://schemas.microsoft.com/office/word/2010/wordml\"";

        private const string Styles = "<w:styles xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\"><w:docDefaults/></w:styles>";

        private const string Declaration = "<?xml version=\"1.0\" encoding=\"UTF-8\"?>";

        private static byte[] Docx(string body, string header = null, string styles = Styles, string extraPart = null, string declaration = Declaration)
        {
            var types = new StringBuilder(
                "<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\">" +
                "<Default Extension=\"xml\" ContentType=\"application/xml\"/>" +
                "<Override PartName=\"/word/document.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml\"/>" +
                "<Override PartName=\"/word/styles.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.wordprocessingml.styles+xml\"/>");
            if (header != null)
                types.Append("<Override PartName=\"/word/header1.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.wordprocessingml.header+xml\"/>");
            types.Append("</Types>");

            var ms = new MemoryStream();
            using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, true))
            {
                Add(zip, "[Content_Types].xml", types.ToString());
                Add(zip, "word/document.xml", declaration + "<w:document " + Namespaces + "><w:body>" + body + "</w:body></w:document>");
                Add(zip, "word/styles.xml", styles);
                if (header != null) Add(zip, "word/header1.xml", "<w:hdr " + Namespaces + ">" + header + "</w:hdr>");
                if (extraPart != null) Add(zip, extraPart, "<x/>");
            }
            return ms.ToArray();
        }

        private static void Add(ZipArchive zip, string name, string content)
        {
            using (var w = new StreamWriter(zip.CreateEntry(name).Open(), new UTF8Encoding(false)))
                w.Write(content);
        }

        private static DocxComparison Compare(byte[] a, byte[] b) =>
            DocxEquivalence.Compare(new MemoryStream(a), new MemoryStream(b));

        private static void Same(byte[] a, byte[] b, string what)
        {
            var c = Compare(a, b);
            Assert.True(c.Equivalent, what + " should pass, but: " + (c.Error ?? string.Join(" | ", c.Differences)));
        }

        private static void Caught(byte[] a, byte[] b, string kind, string what)
        {
            var c = Compare(a, b);
            Assert.True(!c.Equivalent, what + " should be caught");
            Assert.True(c.Error == null, what + ": unexpected read error " + c.Error);
            Assert.Equal(kind, c.Differences[0].Kind, what + ": kind");
        }

        private static string P(string runs, string pPr = "") => "<w:p>" + pPr + runs + "</w:p>";
        private static string R(string text, string rPr = "") => "<w:r>" + rPr + "<w:t xml:space=\"preserve\">" + text + "</w:t></w:r>";
        private const string Bold = "<w:rPr><w:b/></w:rPr>";

        public static void Identical_Passes()
        {
            var doc = Docx(P(R("Hello world")));
            Same(doc, doc, "the same file");
        }

        public static void RunSplitWithSameFormatting_Passes()
        {
            Same(Docx(P(R("Hello world", Bold))), Docx(P(R("Hel", Bold) + R("lo world", Bold))), "a run split in two");
            Same(Docx(P(R("Hel", Bold) + R("lo world", Bold))), Docx(P(R("Hello world", Bold))), "two runs joined");
        }

        public static void Bookkeeping_Passes()
        {
            var plain = Docx(P(R("Hello world")));
            var noisy = Docx(
                "<w:p w:rsidR=\"00A1\" w:rsidRDefault=\"00A2\" w14:paraId=\"1A2B3C4D\" w14:textId=\"77665544\">" +
                "<w:proofErr w:type=\"spellStart\"/><w:r w:rsidRPr=\"00B3\"><w:t>Hel</w:t></w:r><w:proofErr w:type=\"spellEnd\"/>" +
                "<w:r w:rsidR=\"00C4\"><w:lastRenderedPageBreak/><w:t xml:space=\"preserve\">lo world</w:t></w:r></w:p>");
            Same(plain, noisy, "rsids, paragraph ids, spelling markers and rendered page breaks");
        }

        public static void PropertySpellingAndOrder_Passes()
        {
            Same(Docx(P(R("x", "<w:rPr><w:b/><w:i/><w:sz w:val=\"24\"/></w:rPr>"))),
                 Docx(P(R("x", "<w:rPr><w:sz w:val=\"24\"/><w:i w:val=\"1\"/><w:b w:val=\"true\"/></w:rPr>"))),
                 "on/off spelled differently, children reordered");
        }

        public static void TextChange_IsCaught()
        {
            Caught(Docx(P(R("Hello world"))), Docx(P(R("Hello wurld"))), "text", "one letter changed");
        }

        public static void BoldAdded_IsCaught()
        {
            Caught(Docx(P(R("Hello world"))), Docx(P(R("Hello world", Bold))), "formatting", "bold added");
        }

        public static void FormattingBoundaryMoved_IsCaught()
        {
            Caught(Docx(P(R("Hello", Bold) + R(" world"))), Docx(P(R("Hell", Bold) + R("o world"))),
                "formatting", "one character moved out of the bold run (same text)");
        }

        public static void ExplicitOffVersusInherited_IsCaught()
        {
            Caught(Docx(P(R("x"))), Docx(P(R("x", "<w:rPr><w:b w:val=\"0\"/></w:rPr>"))),
                "formatting", "explicit off where nothing was set (strict: inherited bold would differ)");
        }

        public static void ColumnWidthsSwapped_IsCaught()
        {
            // tblGrid is a list, not a set of settings: its order is the column order.
            string Table(string a, string b) =>
                "<w:tbl><w:tblPr/><w:tblGrid><w:gridCol w:w=\"" + a + "\"/><w:gridCol w:w=\"" + b + "\"/></w:tblGrid>" +
                "<w:tr><w:tc>" + P(R("x")) + "</w:tc><w:tc>" + P(R("y")) + "</w:tc></w:tr></w:tbl>";
            Caught(Docx(Table("1000", "3000")), Docx(Table("3000", "1000")), "structure", "two column widths swapped");
        }

        public static void ContentInsideAnUnclosedPropertyElement_KeepsItsOrder()
        {
            // Seen in real files: a producer that leaves w:pPr open around the paragraph's runs.
            string Para(string first, string second) =>
                "<w:p><w:pPr><w:jc w:val=\"center\"/>" + R(first) + R(second, Bold) + "</w:pPr></w:p>";
            Same(Docx(Para("one ", "two")), Docx(Para("one ", "two")), "the same malformed paragraph");
            Caught(Docx(Para("one ", "two")), Docx(Para("two", "one ")), "structure", "two runs swapped inside an unclosed pPr");
        }

        public static void TabRemoved_IsCaught()
        {
            Caught(Docx(P("<w:r><w:t>a</w:t><w:tab/><w:t>b</w:t></w:r>")), Docx(P(R("ab"))), "text", "a tab dropped");
            Caught(Docx(P("<w:r><w:t>a</w:t><w:tab/><w:t>b</w:t></w:r>")), Docx(P(R("a\tb"))), "text", "a tab element became a tab character");
        }

        public static void BookmarkRemoved_IsCaught()
        {
            Caught(Docx(P("<w:bookmarkStart w:id=\"0\" w:name=\"_Ref1\"/>" + R("x") + "<w:bookmarkEnd w:id=\"0\"/>")),
                   Docx(P(R("x"))), "structure", "a bookmark removed");
        }

        public static void HyperlinkUnwrapped_IsCaught()
        {
            Caught(Docx(P("<w:hyperlink r:id=\"rId9\">" + R("site") + "</w:hyperlink>")), Docx(P(R("site"))),
                "structure", "a hyperlink unwrapped");
        }

        public static void ParagraphPropertyChange_IsCaught()
        {
            Caught(Docx(P(R("x"))), Docx(P(R("x"), "<w:pPr><w:jc w:val=\"center\"/></w:pPr>")), "structure", "paragraph centred");
            Caught(Docx(P(R("one two"))), Docx(P(R("one")) + P(R(" two"))), "structure", "a paragraph split in two");
        }

        private static string TextBox(string paragraphs) =>
            "<w:r><w:drawing><wp:inline><wp:extent cx=\"10\" cy=\"10\"/><wp:docPr id=\"1\" name=\"Box\"/>" +
            "<a:graphic><a:graphicData uri=\"http://schemas.microsoft.com/office/word/2010/wordprocessingShape\">" +
            "<wps:wsp><wps:txbx><w:txbxContent>" + paragraphs + "</w:txbxContent></wps:txbx></wps:wsp>" +
            "</a:graphicData></a:graphic></wp:inline></w:drawing></w:r>";

        public static void TextBox_IsComparedAsText()
        {
            var original = Docx(P(TextBox(P(R("Inside the box", Bold)))));
            Same(original, Docx(P(TextBox(P(R("Inside ", Bold) + R("the box", Bold))))), "a run split inside a text box");
            Caught(original, Docx(P(TextBox(P(R("Inside the bux", Bold))))), "text", "text changed inside a text box");
        }

        public static void DrawingChange_IsCaught()
        {
            var original = Docx(P(TextBox(P(R("x")))));
            var resized = Docx(P(TextBox(P(R("x"))).Replace("cx=\"10\"", "cx=\"20\"")));
            Caught(original, resized, "structure", "a drawing resized");
        }

        public static void BookkeepingInsideAnEquation_Passes()
        {
            const string m = "xmlns:m=\"http://schemas.openxmlformats.org/officeDocument/2006/math\"";
            string Equation(string extra) => "<m:oMathPara " + m + "><m:oMath><m:r>" + extra + "<m:t>x</m:t></m:r></m:oMath></m:oMathPara>";
            Same(Docx(P(Equation("<w:lastRenderedPageBreak/><w:proofErr w:type=\"spellStart\"/>"))), Docx(P(Equation(""))), "bookkeeping removed inside an equation");
            Caught(Docx(P(Equation(""))), Docx(P(Equation("").Replace(">x<", ">y<"))), "structure", "an equation changed");
        }

        public static void EmptyRunProperties_Pass()
        {
            // <w:rPr/> and no w:rPr both mean "no direct formatting" (three real files mix them).
            Same(Docx(P("<w:r><w:t>a</w:t></w:r><w:r><w:rPr/><w:t>b</w:t></w:r><w:r><w:rPr w:rsidR=\"00A1\"></w:rPr><w:t>c</w:t></w:r>")),
                Docx(P("<w:r><w:t>abc</w:t></w:r>")), "empty w:rPr joined with none");
        }

        public static void ChangedPrefix_IsCaught()
        {
            // Two prefixes bound to one namespace are the same name to XML, not to Trados: it
            // skipped every drawing whose mc: had become ve:, with the text inside it.
            const string both = "xmlns:mc=\"http://schemas.openxmlformats.org/markup-compatibility/2006\" " +
                                "xmlns:ve=\"http://schemas.openxmlformats.org/markup-compatibility/2006\"";
            string Drawing(string prefix) => "<w:r><" + prefix + ":AlternateContent " + both + "><" + prefix + ":Fallback><w:t>x</w:t></" +
                                             prefix + ":Fallback></" + prefix + ":AlternateContent></w:r>";
            var original = Docx(P(R("a") + R("b") + Drawing("mc")));
            Caught(original, Docx(P(R("a") + R("b") + Drawing("ve"))), "structure", "mc: rewritten as ve:");
            Same(original, Docx(P(R("ab") + Drawing("mc"))), "runs joined, prefixes kept");
        }

        public static void ChangedCharacterSpelling_IsCaught()
        {
            // &quot; and " are the same character to XML. Trados reads hyperlink field codes raw:
            // HYPERLINK &quot;url&quot; showed as 10 characters more than HYPERLINK "url".
            string Field(string q) => "<w:r><w:fldChar w:fldCharType=\"begin\"/></w:r><w:r><w:instrText xml:space=\"preserve\"> HYPERLINK " + q + "http://x" + q +
                                      " </w:instrText></w:r><w:r><w:fldChar w:fldCharType=\"end\"/></w:r>";
            var original = Docx(P(Field("&quot;")));
            Caught(original, Docx(P(Field("\""))), "structure", "&quot; written as \"");
            Caught(Docx(P(R("a&#160;b"))), Docx(P(R("a b"))), "structure", "&#160; written as the character itself");
            Same(original, Docx(P(Field("&quot;"))), "same spelling");
        }

        public static void ChangedProlog_IsCaught()
        {
            // A story part that lost its XML declaration (or byte-order mark) still opens in Word,
            // but Trados extracted less hyperlink text from it and added tags.
            var original = Docx(P(R("a")), declaration: "﻿" + Declaration + "\r\n");
            Caught(original, Docx(P(R("a")), declaration: ""), "structure", "declaration dropped");
            Caught(original, Docx(P(R("a")), declaration: Declaration + "\r\n"), "structure", "byte-order mark dropped");
            Same(original, Docx(P(R("a")), declaration: "﻿" + Declaration + "\r\n"), "same prolog");
        }

        public static void HeaderChange_IsCaught()
        {
            Caught(Docx(P(R("body")), header: P(R("Page header"))), Docx(P(R("body")), header: P(R("Page heater"))),
                "text", "header text changed");
        }

        public static void OtherPartChange_IsCaught()
        {
            Caught(Docx(P(R("x"))), Docx(P(R("x")), styles: Styles.Replace("<w:docDefaults/>", "<w:docDefaults> </w:docDefaults>")),
                "part-bytes", "styles.xml changed by one byte");
            Caught(Docx(P(R("x"))), Docx(P(R("x")), extraPart: "word/extra.xml"), "extra-part", "a part added");
            Caught(Docx(P(R("x")), extraPart: "word/extra.xml"), Docx(P(R("x"))), "missing-part", "a part dropped");
        }

        public static void NotADocx_IsAnErrorNotAPass()
        {
            var c = Compare(Encoding.UTF8.GetBytes("not a zip"), Docx(P(R("x"))));
            Assert.True(!c.Equivalent && c.Error != null, "an unreadable original is never equivalent");
            var broken = Docx(P(R("x"))).ToArray();
            var d = Compare(Docx(P(R("x"))), broken.Take(broken.Length / 2).ToArray());
            Assert.True(!d.Equivalent, "a truncated candidate is never equivalent");
        }

        public static void RunCounts_AreReported()
        {
            var c = Compare(Docx(P(R("a") + R("b") + R("c"))), Docx(P(R("abc"))));
            Assert.True(!c.Equivalent || (c.OriginalRuns == 3 && c.CandidateRuns == 1), "run counts");
            var d = Compare(Docx(P(R("a", Bold) + R("b", Bold))), Docx(P(R("ab", Bold))));
            Assert.True(d.Equivalent, "two bold runs joined: " + string.Join(" | ", d.Differences));
            Assert.Equal(2, d.OriginalRuns, "original runs");
            Assert.Equal(1, d.CandidateRuns, "candidate runs");
        }
    }
}
