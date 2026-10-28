using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Xml;
using System.Xml.Linq;

namespace Supervertaler.Core.CleanerCorpus
{
    /// <summary>
    /// CleanerCorpus &lt;identity|benign|damage&gt; &lt;collection folder&gt; [--sample N] [--serial]
    ///
    /// <para>identity: every file against itself must be equivalent (and must not crash the reader).
    /// benign: every file against a copy with its runs split at random points, Word
    /// bookkeeping added and every story part re-serialised must be equivalent - the exact
    /// inverse of what the cleaner does. damage: each of a list of real changes, planted one
    /// at a time, must be caught.</para>
    ///
    /// <para>Reports name files by their collection id only and never quote document text.</para>
    /// </summary>
    internal static class Program
    {
        private static readonly string[] Groups = { "dirty", "clean", "odd" };

        private static int Main(string[] args)
        {
            if (args.Length >= 4 && args[0] == "diagnose")
                return Diagnose(args[1], args[2], args.Skip(3).ToArray());
            if (args.Length >= 5 && args[0] == "write")
                return Write(args[1], args[2], args[3], args.Skip(4).ToArray());
            if (args.Length < 2 || !new[] { "identity", "benign", "damage", "clean" }.Contains(args[0]))
            {
                Console.Error.WriteLine("usage: CleanerCorpus <identity|benign|damage> <collection folder> [--sample N] [--serial] [--largest N]");
                return 2;
            }
            var mode = args[0];
            var root = args[1];
            int sample = Option(args, "--sample");
            int largest = Option(args, "--largest");
            bool serial = args.Contains("--serial");

            var files = Groups
                .SelectMany(g => Directory.Exists(Path.Combine(root, g))
                    ? Directory.GetFiles(Path.Combine(root, g), "*.docx").Select(f => (group: g, path: f))
                    : Enumerable.Empty<(string group, string path)>())
                .OrderBy(f => f.path, StringComparer.Ordinal)
                .ToList();
            if (largest > 0)
                files = files.OrderByDescending(f => new FileInfo(f.path).Length).Take(largest).ToList();
            if (sample > 0)
            {
                // Every dirty file, plus a fixed random sample of the rest.
                var rng = new Random(20261027);
                var dirty = files.Where(f => f.group == "dirty").ToList();
                var rest = files.Where(f => f.group != "dirty").OrderBy(_ => rng.Next()).Take(sample).ToList();
                files = dirty.Concat(rest).OrderBy(f => f.path, StringComparer.Ordinal).ToList();
            }

            var reports = Path.Combine(root, "reports");
            Directory.CreateDirectory(reports);
            var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
            var csvPath = Path.Combine(reports, $"checker-{mode}-{stamp}.csv");
            var rows = new ConcurrentBag<Row>();
            var clock = Stopwatch.StartNew();
            int done = 0;

            Console.WriteLine($"{mode}: {files.Count} files, {(Environment.Is64BitProcess ? 64 : 32)}-bit, {(serial ? "serial" : "parallel")}");
            var options = new ParallelOptions { MaxDegreeOfParallelism = serial ? 1 : Math.Max(2, Environment.ProcessorCount / 2) };
            Parallel.ForEach(files, options, f =>
            {
                foreach (var row in Run(mode, f.group, f.path)) rows.Add(row);
                int n = System.Threading.Interlocked.Increment(ref done);
                if (n % 500 == 0) Console.WriteLine($"  {n}/{files.Count}  {clock.Elapsed.TotalSeconds:F0}s");
            });

            var all = rows.OrderBy(r => r.Id, StringComparer.Ordinal).ThenBy(r => r.Test, StringComparer.Ordinal).ToList();
            using (var w = new StreamWriter(csvPath, false, new UTF8Encoding(false)))
            {
                w.WriteLine("id,group,bytes,test,expected,outcome,kind,ms,runs_original,runs_candidate,error");
                foreach (var r in all)
                    w.WriteLine(string.Join(",", r.Id, r.Group, r.Bytes, r.Test, r.Expected, r.Outcome, r.Kind, r.Ms, r.RunsA, r.RunsB, Csv(r.Error)));
            }

            var summary = Summary(mode, all, clock.Elapsed, files.Count);
            File.WriteAllText(Path.ChangeExtension(csvPath, ".txt"), summary);
            Console.WriteLine(summary);
            Console.WriteLine("report: " + csvPath);
            return all.Any(r => r.Bad) ? 1 : 0;
        }

        /// <summary>
        /// diagnose &lt;collection&gt; &lt;benign|test name&gt; &lt;id...&gt;: the first difference for each file,
        /// with document text redacted (letters become a, digits 0) so it can be shown anywhere.
        /// </summary>
        private static int Diagnose(string root, string test, string[] ids)
        {
            foreach (var id in ids)
            {
                var path = Groups.Select(g => Path.Combine(root, g, id + ".docx")).FirstOrDefault(File.Exists);
                if (path == null) { Console.WriteLine(id + ": not found"); continue; }
                var original = File.ReadAllBytes(path);
                var changed = test == "benign" ? Mutate(original, Benign(id))
                    : test == "clean" ? Cleaned(original)
                    : Damages.First(d => d.Name == test).Apply(original, new Random(id.GetHashCode() ^ test.GetHashCode()));
                // SV_DIAGNOSE_OUT=<folder> keeps the changed file for a closer look (it holds document text).
                var keep = Environment.GetEnvironmentVariable("SV_DIAGNOSE_OUT");
                if (!string.IsNullOrEmpty(keep)) File.WriteAllBytes(Path.Combine(keep, id + "-" + test + ".docx"), changed);
                var c = DocxEquivalence.Compare(new MemoryStream(original), new MemoryStream(changed));
                Console.WriteLine($"{id} {test}: {(c.Equivalent ? "same" : "different")} {Redact(c.Error ?? "")}");
                foreach (var d in c.Differences)
                    Console.WriteLine($"  {d.Part} p{d.Paragraph} {d.Kind}: {Redact(d.Detail)}");
            }
            return 0;
        }

        /// <summary>
        /// write &lt;collection&gt; &lt;option,option|none&gt; &lt;outDir&gt; &lt;id...&gt;: cleans with just those
        /// options, through the safe entry point, into outDir\&lt;id&gt;.docx - to see which option
        /// a difference found elsewhere (in Word, in Trados) comes from.
        /// </summary>
        private static int Write(string root, string optionList, string outDir, string[] ids)
        {
            var options = new HashSet<string>(optionList == "none" ? new string[0] : optionList.Split(','), StringComparer.Ordinal);
            Directory.CreateDirectory(outDir);
            foreach (var id in ids)
            {
                var path = Groups.Select(g => Path.Combine(root, g, id + ".docx")).FirstOrDefault(File.Exists);
                if (path == null) { Console.WriteLine(id + ": not found"); continue; }
                var r = DocxTagCleaner.CleanFile(path, Path.Combine(outDir, id + ".docx"), options);
                Console.WriteLine($"{id}: {(r.Cleaned ? "cleaned" : "original kept: " + r.Reason)}, runs {r.RunsBefore} -> {r.RunsAfter}");
            }
            return 0;
        }

        /// <summary>The cleaner's own output, before its safety check decides whether to keep it.</summary>
        private static byte[] Cleaned(byte[] original)
        {
            var output = new MemoryStream();
            DocxTagCleaner.Clean(new MemoryStream(original, false), output, DocxTagCleaner.DefaultOptions());
            return output.ToArray();
        }

        /// <summary>Hides document text inside '…' quotes and attribute values that could carry it.</summary>
        private static string Redact(string s)
        {
            var sb = new StringBuilder();
            bool inQuote = false;
            foreach (var ch in s)
            {
                if (ch == '\'') { inQuote = !inQuote; sb.Append(ch); continue; }
                sb.Append(!inQuote ? ch : char.IsLetter(ch) ? 'a' : char.IsDigit(ch) ? '0' : ch);
            }
            return sb.ToString();
        }

        private static int Option(string[] args, string name)
        {
            int i = Array.IndexOf(args, name);
            return i >= 0 && i + 1 < args.Length && int.TryParse(args[i + 1], out var n) ? n : 0;
        }

        private static string Csv(string s) => string.IsNullOrEmpty(s) ? "" : "\"" + s.Replace("\"", "'").Replace("\r", " ").Replace("\n", " ") + "\"";

        private sealed class Row
        {
            public string Id, Group, Test, Expected, Outcome, Kind = "", Error = "";
            public long Bytes, Ms;
            public int RunsA, RunsB;

            /// <summary>A result that breaks the safety promise or the "no false alarms" promise.</summary>
            public bool Bad => Outcome != "n/a" && Outcome != Expected && !(Group == "odd" && Outcome == "error");
        }

        private static IEnumerable<Row> Run(string mode, string group, string path)
        {
            var id = Path.GetFileNameWithoutExtension(path);
            var bytes = new FileInfo(path).Length;
            if (mode == "clean") return new[] { CleanOne(id, group, bytes, path) };
            byte[] original;
            try { original = File.ReadAllBytes(path); }
            catch (Exception ex) { return new[] { new Row { Id = id, Group = group, Bytes = bytes, Test = mode, Expected = "same", Outcome = "error", Error = ex.Message } }; }

            switch (mode)
            {
                case "identity":
                    return new[] { Check(id, group, bytes, "identity", "same", original, original) };
                case "benign":
                    if (group == "odd") return Enumerable.Empty<Row>();
                    byte[] split;
                    try { split = Mutate(original, Benign(id)); }
                    catch (Exception ex) { return new[] { new Row { Id = id, Group = group, Bytes = bytes, Test = "benign", Expected = "same", Outcome = "n/a", Error = "mutation failed: " + ex.Message } }; }
                    if (split == null) return new[] { new Row { Id = id, Group = group, Bytes = bytes, Test = "benign", Expected = "same", Outcome = "n/a", Error = "no story part to change" } };
                    return new[] { Check(id, group, bytes, "benign", "same", original, split) };
                default:
                    if (group == "odd") return Enumerable.Empty<Row>();
                    var rows = new List<Row>();
                    foreach (var damage in Damages)
                    {
                        byte[] damaged;
                        try { damaged = damage.Apply(original, new Random(id.GetHashCode() ^ damage.Name.GetHashCode())); }
                        catch (Exception ex) { damaged = null; rows.Add(new Row { Id = id, Group = group, Bytes = bytes, Test = damage.Name, Expected = "caught", Outcome = "n/a", Error = "mutation failed: " + ex.Message }); continue; }
                        if (damaged == null) { rows.Add(new Row { Id = id, Group = group, Bytes = bytes, Test = damage.Name, Expected = "caught", Outcome = "n/a" }); continue; }
                        rows.Add(Check(id, group, bytes, damage.Name, "caught", original, damaged));
                    }
                    return rows;
            }
        }

        /// <summary>
        /// The cleaner through its safe entry point, as a plugin will call it. Dirty files'
        /// outputs are kept in cleaned\dirty\ for measuring tags and opening in Word.
        /// </summary>
        private static Row CleanOne(string id, string group, long bytes, string path)
        {
            var root = Path.GetDirectoryName(Path.GetDirectoryName(path));
            string output;
            if (group == "dirty")
            {
                Directory.CreateDirectory(Path.Combine(root, "cleaned", "dirty"));
                output = Path.Combine(root, "cleaned", "dirty", id + ".docx");
            }
            else
            {
                output = Path.Combine(Path.GetTempPath(), "sv-clean-" + id + "-" + Guid.NewGuid().ToString("N") + ".docx");
            }
            var row = new Row { Id = id, Group = group, Bytes = bytes, Test = "clean", Expected = group == "odd" ? "original" : "cleaned" };
            try
            {
                var r = DocxTagCleaner.CleanFile(path, output, DocxTagCleaner.DefaultOptions());
                row.Outcome = r.Cleaned ? "cleaned" : "original";
                row.Kind = r.Reason == null ? "" : r.Reason.Split('(')[0].Trim();
                row.Error = r.Reason ?? "";
                row.RunsA = r.RunsBefore;
                row.RunsB = r.RunsAfter;
                row.Ms = r.Milliseconds;
                if (!r.Cleaned && !File.ReadAllBytes(output).SequenceEqual(File.ReadAllBytes(path)))
                {
                    row.Outcome = "BROKEN FALL-BACK";
                    row.Error = "the output is not the original";
                }
            }
            catch (Exception ex)
            {
                row.Outcome = "threw";
                row.Error = ex.GetType().Name + ": " + ex.Message;
            }
            finally
            {
                if (group != "dirty") File.Delete(output);
            }
            return row;
        }

        private static Row Check(string id, string group, long bytes, string test, string expected, byte[] a, byte[] b)
        {
            var sw = Stopwatch.StartNew();
            var c = DocxEquivalence.Compare(new MemoryStream(a, false), new MemoryStream(b, false));
            sw.Stop();
            return new Row
            {
                Id = id, Group = group, Bytes = bytes, Test = test, Expected = expected, Ms = sw.ElapsedMilliseconds,
                Outcome = c.Error != null ? "error" : c.Equivalent ? "same" : "caught",
                Kind = c.Differences.Count > 0 ? c.Differences[0].Kind : "",
                Error = c.Error ?? "", RunsA = c.OriginalRuns, RunsB = c.CandidateRuns,
            };
        }

        private static string Summary(string mode, List<Row> rows, TimeSpan elapsed, int files)
        {
            var sb = new StringBuilder();
            sb.AppendLine($"{mode} pass over {files} files in {elapsed.TotalMinutes:F1} min");
            foreach (var test in rows.Select(r => r.Test).Distinct().OrderBy(t => t, StringComparer.Ordinal))
            {
                var t = rows.Where(r => r.Test == test).ToList();
                var applied = t.Where(r => r.Outcome != "n/a").ToList();
                var expected = applied.Count(r => !r.Bad);
                sb.AppendLine($"  {test,-22} applied {applied.Count,6}  as expected {expected,6}  WRONG {applied.Count - expected,4}"
                    + $"  not applicable {t.Count - applied.Count,5}"
                    + (applied.Any(r => r.Kind != "") ? "  kinds: " + string.Join(", ", applied.Where(r => r.Kind != "").GroupBy(r => r.Kind).Select(g => g.Key + " " + g.Count())) : ""));
            }
            if (mode == "clean")
            {
                foreach (var g in rows.GroupBy(r => r.Group).OrderBy(g => g.Key, StringComparer.Ordinal))
                {
                    var cleaned = g.Where(r => r.Outcome == "cleaned").ToList();
                    long before = cleaned.Sum(r => (long)r.RunsA), after = cleaned.Sum(r => (long)r.RunsB);
                    var perFile = cleaned.Where(r => r.RunsA > 0).Select(r => 1.0 - (double)r.RunsB / r.RunsA).OrderBy(x => x).ToList();
                    sb.AppendLine($"  {g.Key,-6} files {g.Count(),5}  cleaned {cleaned.Count,5}  original kept {g.Count(r => r.Outcome == "original"),4}"
                        + (cleaned.Count > 0 ? $"  runs {before:N0} -> {after:N0} ({100.0 * (before - after) / Math.Max(1, before):F1}% fewer)"
                            + $"  per file: median {100 * perFile[perFile.Count / 2]:F0}% fewer, top tenth {100 * perFile[(int)(perFile.Count * 0.9)]:F0}%+" : ""));
                    foreach (var reason in g.Where(r => r.Outcome == "original").GroupBy(r => r.Kind).OrderByDescending(x => x.Count()))
                        sb.AppendLine($"           original kept: {reason.Count(),4}  {reason.Key}");
                }
            }
            var timed = rows.Where(r => r.Outcome != "n/a").OrderBy(r => r.Ms).ToList();
            if (timed.Count > 0)
            {
                sb.AppendLine($"  check time: median {timed[timed.Count / 2].Ms} ms, 99th pct {timed[(int)(timed.Count * 0.99)].Ms} ms, max {timed.Last().Ms} ms ({timed.Last().Id}, {timed.Last().Bytes / 1e6:F1} MB)");
            }
            var errors = rows.Where(r => r.Outcome == "error").GroupBy(r => r.Group);
            foreach (var g in errors) sb.AppendLine($"  read errors in {g.Key}: {g.Count()}");
            var wrong = rows.Where(r => r.Bad).Take(25).ToList();
            if (wrong.Count > 0)
            {
                sb.AppendLine("  first WRONG results (id, test, outcome, kind):");
                foreach (var r in wrong) sb.AppendLine($"    {r.Id} {r.Test} {r.Outcome} {r.Kind} {r.Error}");
            }
            return sb.ToString();
        }

        // ------------------------------------------------------------- mutation

        private static readonly XNamespace W = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";

        private static string PartName(ZipArchiveEntry e) => e.FullName.Replace('\\', '/');

        /// <summary>Same rule as the checker: an Override for the part, else the Default for its extension.</summary>
        private static HashSet<string> StoryParts(ZipArchive zip)
        {
            var ct = zip.Entries.First(e => e.FullName.Equals("[Content_Types].xml", StringComparison.OrdinalIgnoreCase));
            XDocument types;
            using (var s = ct.Open()) types = XDocument.Load(s);
            var overrides = types.Root.Elements().Where(e => e.Name.LocalName == "Override")
                .GroupBy(o => ((string)o.Attribute("PartName") ?? "").TrimStart('/'), StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => (string)g.Last().Attribute("ContentType") ?? "", StringComparer.OrdinalIgnoreCase);
            var defaults = types.Root.Elements().Where(e => e.Name.LocalName == "Default")
                .GroupBy(d => (string)d.Attribute("Extension") ?? "", StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => (string)g.Last().Attribute("ContentType") ?? "", StringComparer.OrdinalIgnoreCase);

            var parts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var entry in zip.Entries)
            {
                var name = PartName(entry);
                if (!overrides.TryGetValue(name, out var type))
                {
                    var dot = name.LastIndexOf('.');
                    if (dot < 0 || !defaults.TryGetValue(name.Substring(dot + 1), out type)) continue;
                }
                if (type.EndsWith(".main+xml") || type.EndsWith("header+xml") || type.EndsWith("footer+xml")
                    || type.EndsWith("footnotes+xml") || type.EndsWith("endnotes+xml") || type.EndsWith("comments+xml"))
                    parts.Add(name);
            }
            return parts;
        }

        /// <summary>A change to a package: gets each story part's XML (or null to keep it) and may replace other parts' bytes.</summary>
        private delegate bool Change(string part, bool isStory, ref XDocument xml, ref byte[] raw);

        /// <summary>
        /// A story part with every name's prefix noted, as the cleaner reads it: XDocument alone
        /// re-prefixes names in files that bind two prefixes to one namespace, which the checker
        /// (rightly - Trados cares) counts as a change, so a "benign" mutation would not be benign.
        /// </summary>
        private static XDocument LoadKeepingPrefixes(byte[] raw)
        {
            using (var r = XmlReader.Create(new MemoryStream(raw, false), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit }))
            {
                r.MoveToContent();
                return new XDocument(DocxTagCleaner.Load(r));
            }
        }

        /// <summary>Copies the package, applying the change; null when it changed nothing.</summary>
        private static byte[] Mutate(byte[] docx, Change change)
        {
            bool changed = false;
            var output = new MemoryStream();
            using (var src = new ZipArchive(new MemoryStream(docx, false), ZipArchiveMode.Read))
            using (var dst = new ZipArchive(output, ZipArchiveMode.Create, true))
            {
                var stories = StoryParts(src);
                foreach (var entry in src.Entries.OrderBy(e => stories.Contains(PartName(e)) ? 0 : 1))
                {
                    if (entry.FullName.EndsWith("/")) continue;
                    byte[] raw;
                    using (var s = entry.Open())
                    using (var m = new MemoryStream()) { s.CopyTo(m); raw = m.ToArray(); }
                    XDocument xml = null;
                    bool isStory = stories.Contains(PartName(entry));
                    if (isStory) xml = LoadKeepingPrefixes(raw);
                    var before = raw;
                    if (change(entry.FullName, isStory, ref xml, ref raw)) changed = true;
                    if (isStory && xml != null)
                    {
                        // Written the way the cleaner writes: the original prolog as bytes, then the
                        // content with each name's prefix and the part's spelling of quotes.
                        var m = new MemoryStream();
                        var prolog = DocxTagCleaner.Prolog(new MemoryStream(before, false));
                        m.Write(prolog, 0, prolog.Length);
                        var spelling = DocxTagCleaner.Spelling.Of(new MemoryStream(before, false));
                        using (var w = XmlWriter.Create(m, new XmlWriterSettings { Encoding = new UTF8Encoding(false), Indent = false, OmitXmlDeclaration = true, NewLineHandling = NewLineHandling.Entitize }))
                            DocxTagCleaner.Write(xml.Root, w, spelling);
                        raw = m.ToArray();
                    }
                    using (var d = dst.CreateEntry(entry.FullName, CompressionLevel.Fastest).Open())
                        d.Write(raw, 0, raw.Length);
                }
            }
            return changed ? output.ToArray() : null;
        }

        /// <summary>Splits every splittable run at a random point, adds rsids and spelling markers. Must stay equivalent.</summary>
        private static Change Benign(string id)
        {
            var rng = new Random(id.GetHashCode());
            return (string part, bool isStory, ref XDocument xml, ref byte[] raw) =>
            {
                if (!isStory) return false;
                foreach (var p in xml.Descendants(W + "p")) p.SetAttributeValue(W + "rsidR", "00C1EA01");
                foreach (var r in xml.Descendants(W + "r").ToList())
                {
                    // Only well-formed runs: rPr plus one w:t holding nothing but text. Splitting a
                    // run with loose text or markup inside w:t would really change it.
                    var content = r.Elements().Where(e => e.Name != W + "rPr").ToList();
                    if (content.Count != 1 || content[0].Name != W + "t" || content[0].HasElements) continue;
                    if (r.Nodes().OfType<XText>().Any(t => t.Value.Trim().Length > 0)) continue;
                    var text = content[0].Value;
                    if (text.Length < 2) continue;
                    int k = 1 + rng.Next(text.Length - 1);
                    if (char.IsHighSurrogate(text[k - 1])) k++;   // never split a character in two
                    if (k >= text.Length) continue;
                    var second = new XElement(r);
                    second.SetAttributeValue(W + "rsidRPr", "00C1EA02");
                    SetText(content[0], text.Substring(0, k));
                    SetText(second.Element(W + "t"), text.Substring(k));
                    if (rng.Next(3) == 0) r.AddAfterSelf(new XElement(W + "proofErr", new XAttribute(W + "type", "spellStart")), second);
                    else r.AddAfterSelf(second);
                }
                return true;
            };
        }

        private static void SetText(XElement t, string text)
        {
            t.Value = text;
            t.SetAttributeValue(XNamespace.Xml + "space", "preserve");
        }

        private sealed class Damage
        {
            public string Name;
            public Func<byte[], Random, byte[]> Apply;
        }

        private static Damage OnMain(string name, Func<XDocument, Random, bool> change) => new Damage
        {
            Name = name,
            Apply = (docx, rng) => Mutate(docx, (string part, bool isStory, ref XDocument xml, ref byte[] raw) =>
                isStory && xml.Root?.Name == W + "document" && change(xml, rng)),
        };

        private static T Pick<T>(IList<T> items, Random rng) => items.Count == 0 ? default : items[rng.Next(items.Count)];

        private static List<XElement> TextElements(XContainer root, bool inTextBoxes) =>
            root.Descendants(W + "t")
                .Where(t => t.Value.Any(char.IsLetter))
                .Where(t => t.Ancestors(W + "txbxContent").Any() == inTextBoxes)
                .ToList();

        private static bool ChangeALetter(XElement t, Random rng)
        {
            if (t == null) return false;
            var chars = t.Value.ToCharArray();
            var letters = Enumerable.Range(0, chars.Length).Where(i => char.IsLetter(chars[i])).ToList();
            int i0 = letters[rng.Next(letters.Count)];
            chars[i0] = chars[i0] == 'x' ? 'q' : 'x';
            t.Value = new string(chars);
            return true;
        }

        private static XElement RunProps(XElement run)
        {
            var rPr = run.Element(W + "rPr");
            if (rPr == null) { rPr = new XElement(W + "rPr"); run.AddFirst(rPr); }
            return rPr;
        }

        private static string PropsKey(XElement run)
        {
            var rPr = run.Element(W + "rPr");
            if (rPr == null) return "";
            return string.Join("|", rPr.Elements()
                .Select(e => e.Name.LocalName + "=" + string.Join(",", e.Attributes().Where(a => !a.Name.LocalName.StartsWith("rsid")).Select(a => a.Name.LocalName + ":" + a.Value).OrderBy(s => s)))
                .OrderBy(s => s));
        }

        private static readonly Damage[] Damages =
        {
            OnMain("text-letter", (doc, rng) => ChangeALetter(Pick(TextElements(doc, false), rng), rng)),
            OnMain("bold-toggle", (doc, rng) =>
            {
                var run = Pick(TextElements(doc, false).Select(t => t.Parent).Where(r => r.Name == W + "r").ToList(), rng);
                if (run == null) return false;
                var rPr = RunProps(run);
                var b = rPr.Element(W + "b");
                if (b != null) b.Remove(); else rPr.Add(new XElement(W + "b"));
                return true;
            }),
            OnMain("size-change", (doc, rng) =>
            {
                var run = Pick(TextElements(doc, false).Select(t => t.Parent).Where(r => r.Name == W + "r").ToList(), rng);
                if (run == null) return false;
                var rPr = RunProps(run);
                rPr.Elements(W + "sz").Remove();
                rPr.Add(new XElement(W + "sz", new XAttribute(W + "val", "77")));
                return true;
            }),
            OnMain("drop-tab-or-break", (doc, rng) =>
            {
                var e = Pick(doc.Descendants().Where(x => (x.Name == W + "tab" || x.Name == W + "br") && x.Parent?.Name == W + "r").ToList(), rng);
                if (e == null) return false;
                e.Remove();
                return true;
            }),
            OnMain("drop-bookmark", (doc, rng) =>
            {
                var start = Pick(doc.Descendants(W + "bookmarkStart").ToList(), rng);
                if (start == null) return false;
                var id = (string)start.Attribute(W + "id");
                start.Remove();
                doc.Descendants(W + "bookmarkEnd").Where(e => (string)e.Attribute(W + "id") == id).Remove();
                return true;
            }),
            OnMain("para-align", (doc, rng) =>
            {
                var p = Pick(doc.Descendants(W + "p").ToList(), rng);
                if (p == null) return false;
                var pPr = p.Element(W + "pPr");
                if (pPr == null) { pPr = new XElement(W + "pPr"); p.AddFirst(pPr); }
                var jc = pPr.Element(W + "jc");
                var value = (string)jc?.Attribute(W + "val") == "center" ? "right" : "center";
                pPr.Elements(W + "jc").Remove();
                pPr.Add(new XElement(W + "jc", new XAttribute(W + "val", value)));
                return true;
            }),
            OnMain("drop-drawing", (doc, rng) =>
            {
                var d = Pick(doc.Descendants().Where(x => x.Name == W + "drawing" || x.Name == W + "pict").ToList(), rng);
                if (d == null) return false;
                d.Remove();
                return true;
            }),
            OnMain("drop-run", (doc, rng) =>
            {
                var run = Pick(TextElements(doc, false).Select(t => t.Parent).Where(r => r.Name == W + "r").ToList(), rng);
                if (run == null) return false;
                run.Remove();
                return true;
            }),
            OnMain("unwrap-hyperlink", (doc, rng) =>
            {
                var h = Pick(doc.Descendants(W + "hyperlink").Where(x => x.Elements(W + "r").Any()).ToList(), rng);
                if (h == null) return false;
                h.ReplaceWith(h.Nodes().ToList());
                return true;
            }),
            OnMain("move-boundary", (doc, rng) =>
            {
                // Two neighbouring runs that really differ in formatting: move one letter across.
                var pairs = doc.Descendants(W + "r")
                    .Where(r => r.Elements().Count(e => e.Name != W + "rPr") == 1 && r.Element(W + "t")?.Value.Length >= 2)
                    .Select(r => (first: r, second: r.ElementsAfterSelf().FirstOrDefault()))
                    .Where(p => p.second != null && p.second.Name == W + "r"
                                && p.second.Elements().Count(e => e.Name != W + "rPr") == 1 && p.second.Element(W + "t") != null
                                && PropsKey(p.first) != PropsKey(p.second))
                    .ToList();
                if (pairs.Count == 0) return false;
                var (a, b) = pairs[rng.Next(pairs.Count)];
                var ta = a.Element(W + "t");
                var tb = b.Element(W + "t");
                var moved = ta.Value[ta.Value.Length - 1];
                SetText(ta, ta.Value.Substring(0, ta.Value.Length - 1));
                SetText(tb, moved + tb.Value);
                return true;
            }),
            OnMain("textbox-text", (doc, rng) => ChangeALetter(Pick(TextElements(doc, true), rng), rng)),
            new Damage
            {
                Name = "header-text",
                Apply = (docx, rng) => Mutate(docx, (string part, bool isStory, ref XDocument xml, ref byte[] raw) =>
                    isStory && (xml.Root?.Name == W + "hdr" || xml.Root?.Name == W + "ftr") && ChangeALetter(Pick(TextElements(xml, false), rng), rng)),
            },
            new Damage
            {
                Name = "styles-byte",
                Apply = (docx, rng) => Mutate(docx, (string part, bool isStory, ref XDocument xml, ref byte[] raw) =>
                {
                    if (!part.Equals("word/styles.xml", StringComparison.OrdinalIgnoreCase)) return false;
                    raw = raw.Concat(new byte[] { (byte)' ' }).ToArray();
                    return true;
                }),
            },
        };
    }
}
