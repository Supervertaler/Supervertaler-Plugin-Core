using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace Supervertaler.Core
{
    /// <summary>
    /// Renders <c>figures.md</c>: the file in a memory bank that tells the model
    /// what each image in a document shows. Two shapes - from the text alone,
    /// and with what a vision model saw - and the diff that is the point of the
    /// second: signs printed in a figure that the text never cites. The host
    /// decides where the file goes and asks before replacing one; this only
    /// writes the words.
    /// </summary>
    public static class FiguresFile
    {
        /// <summary>The heading only the text-only shape carries; a host uses it to tell the two apart.</summary>
        public const string TextOnlyMarker = "## What is not here";

        /// <summary>True when a figures.md was written from the text alone, without the AI pass.</summary>
        public static bool IsTextOnly(string markdown) => markdown != null && markdown.Contains(TextOnlyMarker);

        /// <summary>
        /// The signs a vision model read in the figures that the text never
        /// cites - neither in the reference-number inventory nor anywhere in the
        /// raw text as a whole word. The second gate errs towards suppressing: a
        /// false accusation costs more than a missed hint in a list the file
        /// already tells the reader to verify.
        /// </summary>
        public static List<string> SignsNotInText(IList<FigureVision> visions, ISet<string> textSigns, string rawSourceText)
        {
            var seen = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
            if (visions == null) return new List<string>();
            foreach (var v in visions)
                foreach (var s in v.SignsInDrawing ?? new List<string>())
                {
                    var sign = (s ?? "").Trim();
                    if (sign.Length == 0) continue;
                    if (textSigns != null && textSigns.Contains(sign)) continue;
                    if (AppearsInText(rawSourceText, sign)) continue;
                    seen.Add(sign);
                }
            return SortSigns(seen);
        }

        /// <summary>
        /// Reference signs in number order - 6, 7, 8, 9, 10, not the order a model
        /// happened to read them in, nor 10 before 6. A sign that starts with a
        /// number sorts by that number and then by what follows it (12, 12a, 12b,
        /// 13); signs with no leading number ("A", "X'") come after, alphabetically.
        /// Digits are compared by length and then text, so no sign is too long to sort.
        /// </summary>
        public static List<string> SortSigns(IEnumerable<string> signs)
        {
            return (signs ?? Enumerable.Empty<string>())
                .Where(s => s != null)
                .OrderBy(s => s, SignOrder.Instance)
                .ToList();
        }

        private sealed class SignOrder : IComparer<string>
        {
            internal static readonly SignOrder Instance = new SignOrder();

            public int Compare(string a, string b)
            {
                a = (a ?? "").Trim(); b = (b ?? "").Trim();
                var da = LeadingDigits(a); var db = LeadingDigits(b);
                if (da.Length > 0 != db.Length > 0) return da.Length > 0 ? -1 : 1;
                if (da.Length > 0)
                {
                    var na = da.TrimStart('0'); var nb = db.TrimStart('0');
                    var c = na.Length.CompareTo(nb.Length);
                    if (c == 0) c = string.CompareOrdinal(na, nb);
                    if (c != 0) return c;
                }
                var r = StringComparer.OrdinalIgnoreCase.Compare(a.Substring(da.Length), b.Substring(db.Length));
                return r != 0 ? r : string.CompareOrdinal(a, b);
            }

            private static string LeadingDigits(string s)
            {
                int n = 0;
                while (n < s.Length && s[n] >= '0' && s[n] <= '9') n++;
                return s.Substring(0, n);
            }
        }

        /// <summary>
        /// What the Figure column shows: the image's whole caption ("Figure 2 –
        /// Connections, seen from below") when the document has one that names
        /// the figure, else the label alone. The label is cut at the first comma
        /// or full stop on purpose - it is what figure numbers are matched on -
        /// so showing it here cut a caption short. A caption that does not
        /// contain the label is not shown instead of it: the label is the one
        /// thing a reader matches against the drawing.
        /// </summary>
        internal static string FigureCell(string label, ExtractedImage img)
        {
            var caption = Flat(img?.Caption);
            if (caption.Length > 0 && !string.IsNullOrWhiteSpace(label)
                && caption.IndexOf(label.Trim(), StringComparison.OrdinalIgnoreCase) >= 0)
                return caption;
            return label;
        }

        /// <summary>
        /// The image's "Figure N shows ..." sentences, without the one that is
        /// the caption itself when <paramref name="figureCell"/> already shows
        /// it: the caption names its figure, so it is collected as one of them.
        /// </summary>
        internal static string Said(ExtractedImage img, string figureCell)
        {
            if (img?.Descriptions == null || img.Descriptions.Count == 0) return "";
            var shown = Flat(figureCell);
            return string.Join(" ", img.Descriptions
                .Where(d => !string.IsNullOrWhiteSpace(d))
                .Where(d => !string.Equals(Flat(d), shown, StringComparison.OrdinalIgnoreCase)));
        }

        private static string Flat(string s) =>
            string.IsNullOrWhiteSpace(s) ? "" : Regex.Replace(s, @"\s+", " ").Trim();

        private static bool AppearsInText(string rawSourceText, string sign)
        {
            if (string.IsNullOrEmpty(rawSourceText) || string.IsNullOrEmpty(sign)) return false;
            try
            {
                return Regex.IsMatch(rawSourceText, @"(?<![\w])" + Regex.Escape(sign) + @"(?![\w])", RegexOptions.IgnoreCase);
            }
            catch { return false; }
        }

        /// <summary>
        /// One document's images and what the AI saw in each, for
        /// <see cref="RenderWithVision(IList{FigureDocument}, IList{string}, string)"/>.
        ///
        /// <para><see cref="Images"/> and <see cref="Visions"/> are parallel and hold
        /// only the images actually shown to the model: an image that could not be
        /// written to a file is left out of both rather than shifting every row after
        /// it, which is what a single flat list did.</para>
        /// </summary>
        public sealed class FigureDocument
        {
            public string Name;
            /// <summary>The document's extraction, for the labelling note; may be null.</summary>
            public DocxImageSet Set;
            public List<ExtractedImage> Images = new List<ExtractedImage>();
            public List<FigureVision> Visions = new List<FigureVision>();
            /// <summary>Figures the text describes for which there was no image to
            /// look at: label and what the text says. Listed after the rows that
            /// were looked at, so a missing drawing is visible, not absent.</summary>
            public List<KeyValuePair<string, string>> WithoutImage = new List<KeyValuePair<string, string>>();
            /// <summary>A line above the table saying where the images came from
            /// and how they were given their figure numbers; may be null.</summary>
            public string Intro;
        }

        /// <summary>
        /// figures.md with what the AI saw, for one document. The multi-document
        /// overload is the one to use when a project has several: this one renders
        /// exactly what it is given.
        /// </summary>
        public static string RenderWithVision(string docName, DocxImageSet set, IList<FigureVision> visions,
            IList<string> signsNotInText, string regenerateHint)
        {
            var doc = new FigureDocument { Name = docName, Set = set };
            if (visions != null) doc.Visions.AddRange(visions);
            for (int i = 0; i < doc.Visions.Count; i++)
                doc.Images.Add(set != null && i < set.Images.Count ? set.Images[i] : null);
            return RenderWithVision(new List<FigureDocument> { doc }, signsNotInText, regenerateHint);
        }

        /// <summary>
        /// figures.md with what the AI saw: the diff first, then one row per figure
        /// with what the document says and what the model read, one table per
        /// document. <paramref name="regenerateHint"/> names the host's own button.
        ///
        /// <para>Every document is rendered. Passing only the last one - which is
        /// what a single-set signature invited - dropped the rows for every document
        /// before it while the count above the table went on including them.</para>
        /// </summary>
        public static string RenderWithVision(IList<FigureDocument> documents,
            IList<string> signsNotInText, string regenerateHint)
        {
            var docs = (documents ?? new List<FigureDocument>()).Where(d => d != null).ToList();
            var anyLabelled = docs.Any(d => (d.Set != null && d.Set.Images.Any(i => !string.IsNullOrEmpty(i.Label)))
                                          || d.Images.Any(i => i != null && !string.IsNullOrEmpty(i.Label)));
            var sb = new StringBuilder();
            sb.AppendLine("# " + VisualNoun(anyLabelled, true, true));
            sb.AppendLine();
            var source = docs.Count == 1 && !string.IsNullOrEmpty(docs[0].Name) ? docs[0].Name
                       : docs.Count > 1 ? docs.Count + " documents"
                       : "the project";
            sb.AppendLine("*Written by Supervertaler on " + DateTime.Now.ToString("yyyy-MM-dd HH:mm")
                + " from " + source
                + ", with the images examined by AI."
                + (string.IsNullOrEmpty(regenerateHint) ? "" : " Regenerate from " + regenerateHint + ".") + "*");
            sb.AppendLine();

            // The finding first.
            sb.AppendLine("## Reference signs in the " + VisualNoun(anyLabelled, true, false) + " but not in the text");
            sb.AppendLine();
            if (signsNotInText == null || signsNotInText.Count == 0)
            {
                sb.AppendLine("None. Every sign read in the images also appears in the description.");
            }
            else
            {
                sb.AppendLine("**" + string.Join(", ", signsNotInText) + "**");
                sb.AppendLine();
                sb.AppendLine("A reference sign printed in an image with no basis in the text is a defect in the "
                            + "document. Raise it with the client rather than inventing a description for it.");
                sb.AppendLine();
                sb.AppendLine("*Read off the images by an AI. Check each one against the image before relying on it.*");
            }
            sb.AppendLine();

            var noun = VisualNoun(anyLabelled, false, false);
            sb.AppendLine("## The " + VisualNoun(anyLabelled, true, false));
            sb.AppendLine();

            foreach (var d in docs)
            {
                // One document keeps the plain shape it has always had; several get a
                // heading each, so a row can be traced back to the file it came from.
                if (docs.Count > 1)
                {
                    sb.AppendLine("### " + (string.IsNullOrEmpty(d.Name) ? "(unnamed document)" : d.Name));
                    sb.AppendLine();
                }
                if (d.Set != null && d.Set.Method == LabelingMethod.Ordinal)
                {
                    sb.AppendLine("Image *N* carries figure *N*, checked for all " + d.Set.Images.Count + ".");
                    sb.AppendLine();
                }
                if (!string.IsNullOrWhiteSpace(d.Intro))
                {
                    sb.AppendLine(d.Intro.Trim());
                    sb.AppendLine();
                }
                sb.AppendLine("| " + VisualNoun(anyLabelled, false, true) + " | File | What the document says | What the " + noun + " shows | Signs on the " + noun + " |");
                sb.AppendLine("|---|---|---|---|---|");
                for (int i = 0; i < d.Visions.Count; i++)
                {
                    var v = d.Visions[i];
                    var img = i < d.Images.Count ? d.Images[i] : null;
                    var figure = FigureCell(v.Label, img);
                    var said = Said(img, figure);
                    if (said.Length == 0) said = "–";
                    var saw = !string.IsNullOrEmpty(v.Error) ? "*not analysed: " + v.Error + "*"
                            : (string.IsNullOrWhiteSpace(v.Caption) ? "–" : v.Caption);
                    if (string.IsNullOrEmpty(v.Error) && !string.IsNullOrWhiteSpace(v.Note)) saw += " *(" + v.Note + ")*";
                    var signs = v.SignsInDrawing != null && v.SignsInDrawing.Count > 0 ? string.Join(", ", SortSigns(v.SignsInDrawing)) : "–";
                    sb.AppendLine("| " + Cell(figure) + " | " + Cell(v.FileName) + " | " + Cell(said) + " | " + Cell(saw) + " | " + Cell(signs) + " |");
                }
                foreach (var w in d.WithoutImage)
                    sb.AppendLine("| " + Cell(w.Key) + " | – | " + Cell(w.Value) + " | *no image file for this figure* | – |");
                sb.AppendLine();
            }

            var failed = docs.Sum(d => d.Visions.Count(x => !string.IsNullOrEmpty(x.Error)));
            if (failed > 0)
            {
                sb.AppendLine("*" + failed + " figure(s) could not be analysed; their rows say why. They are listed rather than dropped, so the gap is visible.*");
                sb.AppendLine();
            }

            sb.AppendLine("## How to read this");
            sb.AppendLine();
            sb.AppendLine("\"What the document says\" is quoted from the source text and is exact. "
                        + "\"What the " + noun + " shows\" and \"Signs on the " + noun + "\" were produced by "
                        + "an AI looking at the image, and can be wrong. This file is read into every "
                        + "prompt, so correct anything that is wrong here rather than leaving it: a "
                        + "mistaken caption would otherwise be repeated into every request silently.");
            return sb.ToString();
        }

        /// <summary>
        /// figures.md from the documents' own text, without looking at the
        /// images: one section per document, one row per image. Null when no
        /// document had an image; <paramref name="wrote"/> and <paramref name="refused"/>
        /// count rows and documents whose labels were withheld.
        /// </summary>
        public static string RenderFromText(IList<KeyValuePair<string, DocxImageSet>> documents, string regenerateHint,
            out int wrote, out int refused)
        {
            wrote = 0; refused = 0;
            var anyLabelled = documents != null && documents.Any(d => d.Value != null && d.Value.Images.Any(i => !string.IsNullOrEmpty(i.Label)));
            var sb = new StringBuilder();
            sb.AppendLine("# " + VisualNoun(anyLabelled, true, true));
            sb.AppendLine();
            sb.AppendLine("*Written by Supervertaler on " + DateTime.Now.ToString("yyyy-MM-dd HH:mm") + " from the documents' own text, without looking at the images."
                + (string.IsNullOrEmpty(regenerateHint) ? "" : " Regenerate from " + regenerateHint + ".") + "*");
            sb.AppendLine();

            foreach (var d in documents ?? new List<KeyValuePair<string, DocxImageSet>>())
            {
                var set = d.Value;
                if (set == null || set.Images.Count == 0) continue;
                sb.AppendLine("## " + d.Key);
                sb.AppendLine();
                if (set.Method == LabelingMethod.Refused)
                {
                    refused++;
                    sb.AppendLine("**Figure labels could not be established.** " + set.Warning);
                    sb.AppendLine();
                    sb.AppendLine("The images are listed in document order, unlabelled. Do not assume image *N* is figure *N* here.");
                    sb.AppendLine();
                }
                else if (set.Method == LabelingMethod.Ordinal)
                {
                    sb.AppendLine("Image *N* carries figure *N*, checked for all " + set.Images.Count + ".");
                    sb.AppendLine();
                }
                sb.AppendLine("| " + VisualNoun(anyLabelled, false, true) + " | Source part | What the document says it shows |");
                sb.AppendLine("|---|---|---|");
                foreach (var img in set.Images)
                {
                    // Not truncated: this file is read by the model and by a Markdown
                    // previewer, and both want the whole sentence.
                    var figure = FigureCell(img.Label ?? ("image " + img.Ordinal), img);
                    var desc = Said(img, figure);
                    if (string.IsNullOrWhiteSpace(desc)) desc = "–";
                    desc = desc.Replace("\r", " ").Replace("\n", " ").Replace("|", "\\|").Trim();
                    var part = (img.PartName ?? "").Replace("/word/", "").Replace("|", "\\|");
                    sb.AppendLine("| " + Cell(figure) + " | " + part + " | " + desc + " |");
                    wrote++;
                }
                sb.AppendLine();
            }
            if (wrote == 0) return null;

            sb.AppendLine(TextOnlyMarker);
            sb.AppendLine();
            sb.AppendLine("What each image **actually shows** – the parts visible in it, and any reference sign "
                        + "printed in it but absent from the text – is not in this file. That needs the AI to look "
                        + "at the images. Everything above comes from the documents' own text.");
            return sb.ToString();
        }

        /// <summary>
        /// figures.md from the documents' own text when the documents hold no
        /// images at all: one row per figure the text describes, with the image
        /// file whose name gives that figure, where there is one. Needs no image
        /// files; <paramref name="files"/> may be null or empty. Null when the
        /// text describes no figure - there is then nothing true to write.
        /// </summary>
        public static string RenderFromTextFigures(IDictionary<int, List<string>> textFigures, IList<ReferenceImage> files,
            string regenerateHint, out int wrote)
        {
            wrote = 0;
            if (textFigures == null || textFigures.Count == 0) return null;
            var rows = new StringBuilder();
            foreach (var number in textFigures.Keys.OrderBy(k => k))
            {
                var said = textFigures[number];
                if (said == null || said.Count == 0) continue;
                var names = (files ?? new List<ReferenceImage>())
                    .Where(f => f != null && f.Figures != null && f.Figures.Any(x => x.Number == number))
                    .Select(f => f.DisplayName).ToList();
                rows.AppendLine("| FIG. " + number + " | " + (names.Count > 0 ? Cell(string.Join(", ", names)) : "–") + " | " + Cell(string.Join(" ", said)) + " |");
                wrote++;
            }
            if (wrote == 0) return null;

            var sb = new StringBuilder();
            sb.AppendLine("# Figures");
            sb.AppendLine();
            sb.AppendLine("*Written by Supervertaler on " + DateTime.Now.ToString("yyyy-MM-dd HH:mm") + " from the documents' own text, without looking at the images."
                + (string.IsNullOrEmpty(regenerateHint) ? "" : " Regenerate from " + regenerateHint + ".") + "*");
            sb.AppendLine();
            sb.AppendLine("The documents hold no images themselves. Each row is a figure the text describes; the file is the image file whose name gives that figure number, where there is one.");
            sb.AppendLine();
            sb.AppendLine("| Figure | File | What the document says it shows |");
            sb.AppendLine("|---|---|---|");
            sb.Append(rows);
            sb.AppendLine();
            sb.AppendLine(TextOnlyMarker);
            sb.AppendLine();
            sb.AppendLine("What each image **actually shows** – the parts visible in it, and any reference sign "
                        + "printed in it but absent from the text – is not in this file. That needs the AI to look "
                        + "at the images. Everything above comes from the documents' own text.");
            return sb.ToString();
        }

        /// <summary>
        /// Writes the file with CRLF throughout and no BOM: the text it wraps
        /// arrives with bare LF, and a mixed file makes Markdown editors complain.
        /// </summary>
        public static void Save(string path, string markdown)
        {
            var text = (markdown ?? "").Replace("\r\n", "\n").Replace("\r", "\n").Replace("\n", "\r\n");
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllText(path, text, new UTF8Encoding(false));
        }

        /// <summary>Table-cell safe: pipes escaped, newlines flattened.</summary>
        internal static string Cell(string s)
        {
            if (string.IsNullOrEmpty(s)) return "–";
            return s.Replace("\r", " ").Replace("\n", " ").Replace("|", "\\|").Trim();
        }

        /// <summary>
        /// "Figures" or "Images", by what was actually identified. A document
        /// whose pictures carry no figure labels should not be handed a file
        /// headed "Figures" listing "Image 03".
        /// </summary>
        internal static string VisualNoun(bool anyLabelled, bool plural, bool capital)
        {
            var word = anyLabelled ? (plural ? "figures" : "figure") : (plural ? "images" : "image");
            return capital ? char.ToUpperInvariant(word[0]) + word.Substring(1) : word;
        }
    }
}
