using System.Collections.Generic;
using System.Linq;

namespace Supervertaler.Core.Tests
{
    /// <summary>
    /// The layout of figures.md (28 Nov 2026, Michael's run on the example
    /// project): signs listed in reading order ("8, 6, 7, 9, 10"), the caption
    /// repeated under "What the document says", and the Figure column cut at
    /// the caption's comma ("Figuur 2 – Aansluitingen"). Pure rendering: no
    /// files, no AI.
    /// </summary>
    [Tests]
    internal static class FiguresFileLayoutTests
    {
        private const string Caption2 = "Figuur 2 – Aansluitingen, van onderen gezien";
        private const string Shows2 = "Figuur 2 toont de onderkant van het toestel met de koudwaterinlaat (6).";

        // The image as DocxImageExtractor gives it for the example project: the
        // label cut at the comma, the whole caption, and the caption collected
        // among the "Figure 2 shows" sentences because it names figure 2.
        private static ExtractedImage Image2() => new ExtractedImage
        {
            Ordinal = 2,
            Label = "Figuur 2 – Aansluitingen",
            Caption = Caption2,
            PartName = "/word/media/image2.png",
            Descriptions = new List<string> { Shows2, Caption2 },
        };

        private static string Row(string markdown, string startsWith) =>
            markdown.Replace("\r\n", "\n").Split('\n').FirstOrDefault(l => l.StartsWith(startsWith)) ?? "(no row starting " + startsWith + ")\n" + markdown;

        private static string RenderOne(ExtractedImage img, FigureVision v, IList<string> notInText = null)
        {
            var doc = new FiguresFile.FigureDocument { Name = "guide.docx" };
            doc.Images.Add(img);
            doc.Visions.Add(v);
            return FiguresFile.RenderWithVision(new List<FiguresFile.FigureDocument> { doc }, notInText ?? new List<string>(), null);
        }

        public static void SortSigns_NumberOrder_NotReadingOrder()
        {
            Assert.Equal("6, 7, 8, 9, 10", string.Join(", ", FiguresFile.SortSigns(new[] { "8", "6", "7", "9", "10" })), "plain numbers");
            Assert.Equal("2, 10, 100", string.Join(", ", FiguresFile.SortSigns(new[] { "100", "10", "2" })), "10 after 2, not before it");
        }

        public static void SortSigns_LettersAndOddSigns_SortSensibly()
        {
            Assert.Equal("12, 12a, 12b, 13", string.Join(", ", FiguresFile.SortSigns(new[] { "13", "12b", "12", "12a" })), "a suffix follows its number");
            Assert.Equal("3, 12A, 12b, A, X'", string.Join(", ", FiguresFile.SortSigns(new[] { "X'", "12b", "A", "3", "12A" })),
                "suffixes ignore case; signs without a number come last, alphabetically");
            Assert.Equal("7, 007a", string.Join(", ", FiguresFile.SortSigns(new[] { "007a", "7" })), "leading zeros do not change the number");
            Assert.Equal("5, 123456789012345678901234567890",
                string.Join(", ", FiguresFile.SortSigns(new[] { "123456789012345678901234567890", "5" })), "a number too long for any integer type still sorts");
            Assert.Equal(0, FiguresFile.SortSigns(null).Count, "null gives an empty list");
            Assert.Equal("1", string.Join(", ", FiguresFile.SortSigns(new[] { null, "1" })), "a null sign is dropped");
        }

        public static void RenderWithVision_SignsColumn_IsSorted()
        {
            var v = new FigureVision { Label = "Figuur 2 – Aansluitingen", FileName = "Figure 02.png", Caption = "Underside.", SignsInDrawing = new List<string> { "8", "6", "7", "9", "10" } };
            var md = RenderOne(Image2(), v);
            Assert.True(Row(md, "| Figuur 2").EndsWith("| 6, 7, 8, 9, 10 |"), "signs in number order\n" + Row(md, "| Figuur 2"));
        }

        public static void SignsNotInText_IsInNumberOrder()
        {
            var v = new FigureVision { SignsInDrawing = new List<string> { "14", "9", "12a", "12" } };
            var missing = FiguresFile.SignsNotInText(new[] { v }, new HashSet<string>(), "");
            Assert.Equal("9, 12, 12a, 14", string.Join(", ", missing), "the finding lists signs in number order too");
            var md = RenderOne(Image2(), new FigureVision { Label = "x" }, missing);
            Assert.True(md.Contains("**9, 12, 12a, 14**"), "and figures.md shows them so");
        }

        public static void RenderWithVision_CaptionWithComma_ShownWhole_AndNotRepeated()
        {
            var v = new FigureVision { Label = "Figuur 2 – Aansluitingen", FileName = "Figure 02.png", Caption = "Underside.", SignsInDrawing = new List<string> { "6" } };
            var row = Row(RenderOne(Image2(), v), "| Figuur 2");
            Assert.True(row.StartsWith("| " + Caption2 + " | Figure 02.png | "), "the Figure column holds the whole caption, comma and all\n" + row);
            Assert.True(row.Contains("| " + Shows2 + " | Underside. |"), "'What the document says' holds the 'shows' sentence and nothing else\n" + row);
            Assert.Equal(1, CountOf(row, "van onderen gezien"), "the caption appears once in the row");
        }

        public static void RenderWithVision_CaptionSpacing_StillRecognisedAsTheSame()
        {
            var img = Image2();
            img.Descriptions = new List<string> { Shows2, "Figuur 2 –  Aansluitingen,\nvan onderen gezien " };
            var row = Row(RenderOne(img, new FigureVision { Label = img.Label, FileName = "f.png" }), "| Figuur 2");
            Assert.Equal(1, CountOf(row, "van onderen gezien"), "a caption differing only in spaces or line breaks is still left out\n" + row);
        }

        public static void RenderWithVision_NoCaption_LabelAndAllSentencesKept()
        {
            var img = new ExtractedImage { Ordinal = 1, Label = "FIG. 1", Descriptions = new List<string> { "FIG. 1 shows the housing (12)." } };
            var row = Row(RenderOne(img, new FigureVision { Label = "FIG. 1", FileName = "Figure 01.png" }), "| FIG. 1");
            Assert.True(row.StartsWith("| FIG. 1 | Figure 01.png | FIG. 1 shows the housing (12). |"), "no caption: label and description as before\n" + row);
        }

        public static void RenderWithVision_CaptionWithoutTheLabel_LabelKept_SentencesKept()
        {
            // The label came from a plate paragraph; the Caption-styled paragraph
            // after the image does not name the figure. Showing it instead of the
            // label would lose the number, so the label stays - and since the
            // caption is then not shown, a sentence equal to it is not dropped.
            var img = new ExtractedImage { Ordinal = 3, Label = "FIG. 3", Caption = "Schematic overview, from above", Descriptions = new List<string> { "Schematic overview, from above" } };
            var row = Row(RenderOne(img, new FigureVision { Label = "FIG. 3", FileName = "f3.png" }), "| FIG. 3");
            Assert.True(row.StartsWith("| FIG. 3 | f3.png | Schematic overview, from above |"), "label kept, sentence kept\n" + row);
        }

        public static void RenderWithVision_OnlyTheCaption_SaysDash()
        {
            var img = Image2();
            img.Descriptions = new List<string> { Caption2 };
            var row = Row(RenderOne(img, new FigureVision { Label = img.Label, FileName = "f.png" }), "| Figuur 2");
            Assert.True(row.StartsWith("| " + Caption2 + " | f.png | – |"), "a caption that was the only sentence leaves the cell as a dash, not empty\n" + row);
        }

        public static void RenderFromText_CaptionWithComma_ShownWhole_AndNotRepeated()
        {
            var set = new DocxImageSet();
            set.Images.Add(Image2());
            int wrote, refused;
            var md = FiguresFile.RenderFromText(new List<KeyValuePair<string, DocxImageSet>> { new KeyValuePair<string, DocxImageSet>("guide.docx", set) }, null, out wrote, out refused);
            var row = Row(md, "| Figuur 2");
            Assert.True(row == "| " + Caption2 + " | media/image2.png | " + Shows2 + " |", "text-only file: whole caption, caption not repeated\n" + row);
        }

        private static int CountOf(string s, string what)
        {
            int n = 0, i = 0;
            while ((i = s.IndexOf(what, i, System.StringComparison.Ordinal)) >= 0) { n++; i += what.Length; }
            return n;
        }
    }
}
