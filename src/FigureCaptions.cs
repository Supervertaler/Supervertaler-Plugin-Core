using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace Supervertaler.Core
{
    /// <summary>
    /// What a text says each figure shows: figure number to every sentence that
    /// opens by naming it ("Fig. 1 weergeeft ...", "Figuur 3 toont ...",
    /// "FIG. 12 is ...", "Figuren 6-11 tonen ..."). Used on a .docx's paragraphs
    /// and on a CAT tool's source segments alike, so FigureLens has the text
    /// whether or not the original document can be read.
    ///
    /// <para>10 Dec 2026: every caption of a patent opened "Fig. N", and the
    /// sentence splitter cut each one after "Fig.", so no sentence ever opened
    /// with a figure and figures.md said "–" for every row. The splitter now
    /// never splits after an abbreviation that is followed by a number.</para>
    ///
    /// <para>Scale: one regex pass per paragraph and a linear merge per added
    /// sentence; a 300-segment patent with a dozen figures is microseconds.
    /// The merge compares each new sentence with that figure's few others, so it
    /// is quadratic only in sentences per figure, which stays in single digits.</para>
    /// </summary>
    public static class FigureCaptions
    {
        /// <summary>Stands for an inline tag in a segment's text (a host writes
        /// it where a CAT tool has a placeholder, such as Word's non-breaking
        /// hyphen). Between two figure numbers it is read as a range dash, so
        /// "6[tag]11" is figures 6 to 11 and never figure 611.</summary>
        public const char TagMark = '￼';

        /// <summary>The widest range read as a range; beyond it the numbers are
        /// taken as the two figures written, not everything between.</summary>
        private const int MaxRange = 50;

        // A figure number with an optional letter that is not the start of a word:
        // "3A" yes, "1 weergeeft" is 1.
        private const string Num = @"\d+(?:[A-Za-z](?![A-Za-z]))?";
        // Between two numbers: a dash of any kind, a tag, or a word.
        private const string Sep = @"\s*(?:[-‐‑‒–—￼]|,|/)\s*|\s+(?:en|and|tot|to|t/m|of|or)\s+|\s*,\s*(?:en|and)\s+";

        private static readonly Regex Opener = new Regex(
            @"^\s*(?:Figuren|Figuur|Figures|Figure|Figs|Fig|FIGS|FIG|Fign)\.?\s*(?<list>" + Num + @"(?:(?:" + Sep + @")" + Num + @")*)",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex NumberOrSep = new Regex(
            @"(?<n>\d+)(?:[A-Za-z](?![A-Za-z]))?|(?<dash>[-‐‑‒–—￼]|\b(?:tot|to|t/m)\b)",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        // Abbreviations a full stop does not end a sentence after, when a number
        // follows: "Fig. 1", "Figs. 6 en 7", "nr. 3", "bijv. 5 mm".
        private static readonly HashSet<string> Abbreviations = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "fig", "figs", "fign", "nr", "nrs", "no", "nos", "bijv", "resp", "vgl", "ca", "approx", "ref", "art", "p", "pp", "zie", "cf", "e.g", "i.e",
        };

        private static readonly Regex SentenceEnd = new Regex(@"[.!?]\s+", RegexOptions.Compiled);
        private static readonly Regex WordBefore = new Regex(@"([A-Za-z](?:[A-Za-z.]*[A-Za-z])?)$", RegexOptions.Compiled);

        /// <summary>
        /// Figure number to the sentences that open by naming it, from
        /// <paramref name="paragraphs"/> (document paragraphs or source
        /// segments). A sentence that is only a label ("Fig. 3") says nothing
        /// and is skipped. Never throws; null and blank entries are skipped.
        /// </summary>
        public static SortedDictionary<int, List<string>> Collect(IEnumerable<string> paragraphs)
        {
            var map = new SortedDictionary<int, List<string>>();
            foreach (var raw in paragraphs ?? Enumerable.Empty<string>())
            {
                if (string.IsNullOrWhiteSpace(raw)) continue;
                foreach (var sentence in Sentences(raw.Replace('\n', ' ').Trim()))
                {
                    var figures = OpeningFigures(sentence);
                    if (figures.Count == 0) continue;
                    var text = Clean(sentence);
                    foreach (var n in figures) Add(map, n, text);
                }
            }
            return map;
        }

        /// <summary>Several sources merged, the first's sentences first; a sentence
        /// another already contains is not added twice.</summary>
        public static SortedDictionary<int, List<string>> Merge(params IDictionary<int, List<string>>[] sources)
        {
            var merged = new SortedDictionary<int, List<string>>();
            foreach (var source in sources ?? new IDictionary<int, List<string>>[0])
            {
                if (source == null) continue;
                foreach (var pair in source)
                    foreach (var sentence in pair.Value ?? new List<string>())
                        Add(merged, pair.Key, sentence);
            }
            return merged;
        }

        /// <summary>The figures a sentence opens with: one, a list, or a range. Empty when it opens with none, or is only a label.</summary>
        public static List<int> OpeningFigures(string sentence)
        {
            var result = new List<int>();
            if (string.IsNullOrWhiteSpace(sentence)) return result;
            var m = Opener.Match(sentence);
            if (!m.Success) return result;

            // Only a label: "Fig. 3", "FIGS. 4-5." - nothing is said about it.
            var rest = sentence.Substring(m.Index + m.Length).Trim().TrimEnd('.', ':', ';', ',', ' ');
            if (rest.Length == 0) return result;

            int? previous = null;
            var dash = false;
            foreach (Match t in NumberOrSep.Matches(m.Groups["list"].Value))
            {
                if (t.Groups["dash"].Success) { dash = previous.HasValue; continue; }
                int n;
                if (!int.TryParse(t.Groups["n"].Value, out n)) continue;
                if (dash && previous.HasValue && n > previous.Value && n - previous.Value <= MaxRange)
                {
                    for (int k = previous.Value + 1; k <= n; k++) if (!result.Contains(k)) result.Add(k);
                }
                else if (!result.Contains(n)) result.Add(n);
                previous = n;
                dash = false;
            }
            return result;
        }

        /// <summary>
        /// Split into sentences at ". ", "! " and "? ", but not after an
        /// abbreviation followed by a number ("Fig. 1", "nr. 3"): that full stop
        /// ends the abbreviation, not the sentence.
        /// </summary>
        public static List<string> Sentences(string text)
        {
            var result = new List<string>();
            if (string.IsNullOrWhiteSpace(text)) return result;
            int start = 0;
            foreach (Match m in SentenceEnd.Matches(text))
            {
                var next = m.Index + m.Length;
                if (text[m.Index] == '.' && next < text.Length && char.IsDigit(text[next]))
                {
                    var w = WordBefore.Match(text.Substring(start, m.Index - start));
                    if (w.Success && Abbreviations.Contains(w.Groups[1].Value)) continue;
                }
                var piece = text.Substring(start, m.Index + 1 - start).Trim();
                if (piece.Length > 0) result.Add(piece);
                start = next;
            }
            if (start < text.Length)
            {
                var tail = text.Substring(start).Trim();
                if (tail.Length > 0) result.Add(tail);
            }
            return result;
        }

        /// <summary>The sentence as it reads: a tag mark becomes the dash it stands for between numbers, and goes elsewhere.</summary>
        private static string Clean(string sentence)
        {
            if (sentence.IndexOf(TagMark) < 0) return sentence.Trim();
            var sb = new StringBuilder(sentence.Length);
            for (int i = 0; i < sentence.Length; i++)
            {
                var c = sentence[i];
                if (c != TagMark) { sb.Append(c); continue; }
                var betweenDigits = i > 0 && char.IsLetterOrDigit(sentence[i - 1]) && i + 1 < sentence.Length && char.IsDigit(sentence[i + 1]);
                if (betweenDigits) sb.Append('‑');
            }
            return Regex.Replace(sb.ToString(), @"\s{2,}", " ").Trim();
        }

        private static void Add(SortedDictionary<int, List<string>> map, int figure, string text)
        {
            List<string> list;
            if (!map.TryGetValue(figure, out list)) { list = new List<string>(); map[figure] = list; }
            AddDescription(list, text);
        }

        /// <summary>
        /// Add <paramref name="text"/> unless an existing description already
        /// contains it, in which case keep the longer one. A patent states each
        /// figure twice - briefly in the figure list, at length in the detailed
        /// description - often differing only by a trailing full stop, so
        /// containment of the normalised form is the test rather than equality.
        /// </summary>
        internal static void AddDescription(List<string> list, string text)
        {
            var key = NormaliseForCompare(text);
            if (key.Length == 0) return;
            for (int i = 0; i < list.Count; i++)
            {
                var existing = NormaliseForCompare(list[i]);
                if (existing.Contains(key))
                {
                    if (key.Length == existing.Length && text.Length > list[i].Length) list[i] = text;
                    return;
                }
                if (key.Contains(existing)) { list[i] = text; return; }
            }
            list.Add(text);
        }

        /// <summary>Whitespace collapsed, dashes made one, trailing punctuation dropped, casefolded.</summary>
        private static string NormaliseForCompare(string s)
        {
            if (string.IsNullOrWhiteSpace(s)) return "";
            var collapsed = Regex.Replace(s.Trim(), @"\s+", " ");
            collapsed = Regex.Replace(collapsed, @"[‐‑‒–]", "-");
            return collapsed.TrimEnd('.', ',', ';', ':', ' ').ToLowerInvariant();
        }
    }
}
