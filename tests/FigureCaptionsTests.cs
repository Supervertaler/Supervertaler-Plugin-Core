using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Supervertaler.Core.Tests
{
    /// <summary>
    /// What the text says about each figure, read from a document's paragraphs
    /// or from the source segments (10 Dec 2026: a patent whose captions all
    /// opened "Fig. N" got "–" in every row of figures.md, because the sentence
    /// splitter cut each caption after "Fig.").
    ///
    /// <para>No AI request, no memory bank of the user's: temporary folders only.</para>
    /// </summary>
    [Tests]
    internal static class FigureCaptionsTests
    {
        private const string Tag = "￼";

        private static string Keys(IDictionary<int, List<string>> map) => string.Join(",", map.Keys);

        // ---- "Fig. N" with a full stop -----------------------------------------------------

        public static void FigWithAFullStop_IsACaption_NotTheEndOfASentence()
        {
            var map = FigureCaptions.Collect(new[]
            {
                "BESCHRIJVING VAN DE FIGUREN",
                "Fig. 1 weergeeft een perspectivisch vooraanzicht van de samengestelde inrichting.",
                "Fig. 2 toont een explosietekening van de afzonderlijke componenten.",
                "FIG. 3 is a section. The shaft (4) is visible.",
                "Figs. 4 en 5 tonen details.",
            });
            Assert.Equal("1,2,3,4,5", Keys(map), "every caption is found");
            Assert.Equal("Fig. 1 weergeeft een perspectivisch vooraanzicht van de samengestelde inrichting.", map[1].Single(), "the whole caption, quoted exactly");
            Assert.Equal("FIG. 3 is a section.", map[3].Single(), "one sentence, not the paragraph");
            Assert.Equal("Figs. 4 en 5 tonen details.", map[5].Single(), "a list gives each figure the sentence");
        }

        public static void Splitter_StillSplitsRealSentences()
        {
            var parts = FigureCaptions.Sentences("De behuizing is getoond in Fig. 3. Fig. 4 toont de as. Zie nr. 7 voor meer.");
            Assert.Equal(3, parts.Count, "three sentences\n" + string.Join("|", parts));
            Assert.Equal("Fig. 4 toont de as.", parts[1], "the second one opens with the figure");
            var map = FigureCaptions.Collect(new[] { "De behuizing is getoond in Fig. 3. Fig. 4 toont de as." });
            Assert.Equal("4", Keys(map), "a figure named at the end of a sentence is not described by it");
        }

        public static void ALabelAlone_SaysNothing()
        {
            Assert.Equal(0, FigureCaptions.Collect(new[] { "Fig. 3", "FIGS. 4-5.", "Figuur 7:" }).Count, "a plate label is not a description");
        }

        // ---- "figuren 6-11" and the tagged non-breaking hyphen ----------------------------

        public static void Figuren6To11_IsARange()
        {
            var map = FigureCaptions.Collect(new[]
            {
                "Figuren 6‑11 tonen varianten van de inrichting.",
                "Figuren 8 en 9 tonen respectievelijk de voorzijde en de achterzijde.",
            });
            Assert.Equal("6,7,8,9,10,11", Keys(map), "6 to 11, never figure 611");
            Assert.Equal(2, map[8].Count, "8 is in the range and in the list");
            Assert.Equal("1,2", Keys(FigureCaptions.Collect(new[] { "Figures 1-2 show it." })), "an ASCII hyphen too");
            Assert.Equal("2,3", Keys(FigureCaptions.Collect(new[] { "Figs. 3 to 2 show two views." })), "a backwards pair is the two figures written");
        }

        public static void AFigureNamedMidSentence_DescribesNothing()
        {
            var map = FigureCaptions.Collect(new[]
            {
                "In figuren 6‑11 is de behuizing (2) getoond.",
                "De klep is zichtbaar in respectievelijk figuren 8 en 9.",
            });
            Assert.Equal(0, map.Count, "only a sentence that opens with the figure describes it");
        }

        public static void ATaggedNonBreakingHyphen_InTheSegments_IsADash()
        {
            // Studio gives Word's non-breaking hyphen as a placeholder tag; the
            // host writes TagMark for it. Dropped, "6-11" would read "611".
            var map = FigureCaptions.Collect(new[] { "Figuren 6" + Tag + "11 tonen varianten." });
            Assert.Equal("6,7,8,9,10,11", Keys(map), "the tag between the numbers is a range dash");
            Assert.Equal("Figuren 6‑11 tonen varianten.", map[6].Single(), "quoted with the hyphen the tag stands for, no tag mark");

            var other = FigureCaptions.Collect(new[] { "Fig. 2 toont de " + Tag + "klep" + Tag + " (5)." });
            Assert.Equal("Fig. 2 toont de klep (5).", other[2].Single(), "any other tag leaves no mark in the quote");
        }

        public static void ANonBreakingHyphenInTheDocument_IsKept()
        {
            using (var f = new TempDocx())
            {
                var docx = f.Make(
                    "<w:p><w:r><w:t xml:space=\"preserve\">Figuren 6</w:t></w:r><w:r><w:noBreakHyphen/><w:t xml:space=\"preserve\">11 tonen varianten.</w:t></w:r></w:p>",
                    P("Fig. 1 weergeeft een vooraanzicht."));
                var set = DocxImageExtractor.Extract(docx);
                Assert.Equal("1,6,7,8,9,10,11", Keys(new SortedDictionary<int, List<string>>(set.FigureDescriptions)), "the docx path reads the range too");
                Assert.Equal("Figuren 6‑11 tonen varianten.", set.FigureDescriptions[6].Single(), "with its hyphen");
                Assert.Equal("Fig. 1 weergeeft een vooraanzicht.", set.FigureDescriptions[1].Single(), "and the Fig. N caption");
            }
        }

        // ---- no original found -------------------------------------------------------------

        public static void NoOriginal_TheSegmentsGiveTheText()
        {
            using (var f = new TempDocx())
            {
                for (int n = 1; n <= 11; n++) Png(Path.Combine(f.Dir, "Sheet " + n.ToString("00") + " - Fig. " + n + ".png"));
                var segments = FigureCaptions.Collect(Enumerable.Range(1, 11).Select(n => "Fig. " + n + " toont onderdeel " + n + "."));

                var plan = FolderFigures.Plan(f.Dir, FolderFigures.MergeDescriptions(new DocxImageSet[0], segments));
                Assert.Equal(11, plan.Matched, "every sheet gives its figure");
                Assert.True(!plan.TextDescribesNoFigure, "the text describes them");
                Assert.True(plan.Files.All(x => x.Descriptions.Count == 1), "every file has what the text says");
                var eleven = plan.Files.Single(x => x.Label == "FIG. 11");
                Assert.Equal("Fig. 11 toont onderdeel 11.", eleven.Descriptions.Single(), "sheet 11 is figure 11, with its caption");

                var result = Wait(FolderFigures.DescribeAndSaveAsync(plan, Answers, Path.Combine(f.Dir, "figures.md"), null, "", "FigureLens", null, CancellationToken.None));
                var text = File.ReadAllText(result.WrittenTo);
                Assert.True(text.Contains("| Fig. 1 toont onderdeel 1. |"), "the column is filled\n" + text);
                Assert.True(!text.Contains(FolderFigures.NoTextNote), "and no warning");
            }
        }

        public static void NoTextAnywhere_TheFileSaysSo_NotSilentDashes()
        {
            using (var f = new TempDocx())
            {
                Png(Path.Combine(f.Dir, "Sheet 01 - Fig. 1.png"));
                Png(Path.Combine(f.Dir, "Sheet 02 - Fig. 2.png"));
                var plan = FolderFigures.Plan(f.Dir, FolderFigures.MergeDescriptions(null, FigureCaptions.Collect(new string[0])));
                Assert.True(plan.TextDescribesNoFigure, "files name figures, the text describes none");

                var result = Wait(FolderFigures.DescribeAndSaveAsync(plan, Answers, Path.Combine(f.Dir, "figures.md"), null, "", "FigureLens", null, CancellationToken.None));
                var text = File.ReadAllText(result.WrittenTo);
                Assert.True(text.Contains(FolderFigures.NoTextNote), "the file says why the column is empty\n" + text);

                var unnumbered = FolderFigures.Plan(Path.Combine(f.Dir, "none"), null);
                Assert.True(!unnumbered.TextDescribesNoFigure, "no files with figure numbers, nothing to warn about");
            }
        }

        public static void DocumentAndSegments_Merge_DocumentFirst_NoDuplicates()
        {
            var fromDoc = new Dictionary<int, List<string>> { { 1, new List<string> { "Fig. 1 toont het geheel." } } };
            var fromSegments = FigureCaptions.Collect(new[] { "Fig. 1 toont het geheel", "Fig. 2 toont een detail." });
            var merged = FolderFigures.MergeDescriptions(new[] { new DocxImageSet { FigureDescriptions = fromDoc } }, fromSegments);
            Assert.Equal("1,2", Keys(merged), "both sources");
            Assert.Equal("Fig. 1 toont het geheel.", merged[1].Single(), "the same sentence once, the document's wording");
        }

        public static void EmbeddedImages_TakeTheSegmentsText()
        {
            var set = new DocxImageSet();
            set.Images.Add(new ExtractedImage { Ordinal = 1, Label = "Fig. 2" });
            set.Images.Add(new ExtractedImage { Ordinal = 2, Label = null });
            Assert.Equal(0, DocxImageExtractor.AddDescriptions(set, null), "nothing to add, nothing described");
            var with = DocxImageExtractor.AddDescriptions(set, FigureCaptions.Collect(new[] { "Fig. 2 toont een detail." }));
            Assert.Equal(1, with, "the labelled image takes its caption");
            Assert.Equal("Fig. 2 toont een detail.", set.Images[0].Descriptions.Single(), "quoted exactly");
            Assert.True(set.FigureDescriptions.ContainsKey(2), "and the set knows it");
        }

        // ---- helpers -----------------------------------------------------------------------

        private sealed class TempDocx : IDisposable
        {
            public readonly string Dir = Path.Combine(Path.GetTempPath(), "sv-captions-" + Guid.NewGuid().ToString("N"));
            public TempDocx() { Directory.CreateDirectory(Dir); }
            public string Make(params string[] paragraphs)
            {
                var docx = Path.Combine(Dir, "PROJ-001 description.docx");
                using (var zip = ZipFile.Open(docx, ZipArchiveMode.Create))
                {
                    Write(zip, "[Content_Types].xml",
                        "<?xml version=\"1.0\" encoding=\"UTF-8\"?><Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\">"
                        + "<Default Extension=\"xml\" ContentType=\"application/xml\"/>"
                        + "<Override PartName=\"/word/document.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml\"/></Types>");
                    Write(zip, "word/document.xml",
                        "<?xml version=\"1.0\" encoding=\"UTF-8\"?><w:document xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\"><w:body>"
                        + string.Concat(paragraphs) + "</w:body></w:document>");
                }
                return docx;
            }
            public void Dispose() { try { Directory.Delete(Dir, true); } catch { } }
        }

        private static string P(string text) => "<w:p><w:r><w:t xml:space=\"preserve\">" + text + "</w:t></w:r></w:p>";

        private static void Write(ZipArchive zip, string name, string content)
        {
            using (var s = zip.CreateEntry(name).Open())
            {
                var bytes = new UTF8Encoding(false).GetBytes(content);
                s.Write(bytes, 0, bytes.Length);
            }
        }

        private static void Png(string path)
        {
            using (var bmp = new Bitmap(40, 30))
            {
                using (var g = Graphics.FromImage(bmp)) g.Clear(Color.White);
                bmp.Save(path, ImageFormat.Png);
            }
        }

        private static Task<FigureVision> Answers(FigureRun.Job job, CancellationToken ct)
        {
            return Task.FromResult(new FigureVision
            {
                Label = job.Label,
                FileName = Path.GetFileName(job.Path),
                Caption = "A drawing.",
                SignsInDrawing = new List<string> { "12" },
            });
        }

        private static T Wait<T>(Task<T> task) => task.GetAwaiter().GetResult();
    }
}
