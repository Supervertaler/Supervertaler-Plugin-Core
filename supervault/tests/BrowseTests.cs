using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Xml;

namespace Supervertaler.Core.SuperVault.Tests
{
    /// <summary>The EverTM browser's query (VaultBrowser), the shared filter (VaultFilter) and the filtered export.</summary>
    static class BrowseTests
    {
        static readonly DateTime Jan = new DateTime(2026, 1, 10, 12, 0, 0, DateTimeKind.Utc);
        static readonly DateTime Jun = new DateTime(2026, 6, 10, 12, 0, 0, DateTimeKind.Utc);

        static VaultUnitInfo Info(DateTime? at, string user, params (string, string)[] fields)
        {
            var i = new VaultUnitInfo { Created = at, Changed = at, CreatedBy = user, ChangedBy = user };
            foreach (var (f, v) in fields) i.Add(f, v);
            return i;
        }

        /// <summary>Six en-nl units (stored in both directions), one de-nl, with fields, dates and users.</summary>
        static VaultLibrary Filled(string name)
        {
            var lib = VaultLibrary.For(Scratch.Folder(name));
            lib.Import((store, p, c) =>
            {
                using (var w = new VaultStore.Writer(store))
                {
                    w.Add("en-GB", "The pump starts.", "nl-NL", "De pomp start.", "studio", null, Info(Jan, "anna", (VaultFields.Client, "Acme"), (VaultFields.Project, "PROJ-001")));
                    w.Add("nl-NL", "De klep sluit.", "en-GB", "The valve closes.", "studio", null, Info(Jun, "bob", (VaultFields.Client, "Acme"), (VaultFields.Project, "PROJ-002")));
                    w.Add("en", "Press <g id=\"1\">Start</g id=\"1\">.", "nl", "Druk op <g id=\"1\">Start</g id=\"1\">.", "tmx:a.tmx", null, Info(null, null, (VaultFields.Client, "Other"), (VaultFields.Subject, "Patents")));
                    w.Add("en", "A 100% match_rate.", "nl", "Een 100% match_rate.", "tmx:a.tmx", null, Info(Jun, "anna"));
                    w.Add("en", "Zebra crossing.", "nl", "Zebrapad.", "workbench");
                    w.Add("en", "apple pie", "nl", "appeltaart", "workbench", null, Info(null, null, (VaultFields.Client, "Acme"), (VaultFields.Client, "Other")));
                    w.Add("de", "Die Pumpe.", "nl", "De pomp.", "workbench");
                    w.Commit();
                    return w.Result;
                }
            }, null, CancellationToken.None);
            return lib;
        }

        static void Settle(VaultLibrary lib)
        {
            var sw = Stopwatch.StartNew();
            while (sw.Elapsed.TotalSeconds < 30)
            {
                if (lib.LearnOnce() && lib.LearnWaiting() == 0 && lib.RemovalsWaiting() == 0) { lib.Refresh(); return; }
                Thread.Sleep(50);
            }
            throw new AssertFailed("the removal or edit did not finish: " + lib.LearnError);
        }

        static List<VaultBrowseRow> All(VaultBrowser b) => b.Rows(0, (int)b.Count + 5);
        static VaultFilter EnNl() => new VaultFilter { Pair = "en|nl", SourceLang = "en" };

        public static void FiltersAndCounts()
        {
            var lib = Filled("browse-filters");
            using (var b = new VaultBrowser(lib.StorePath))
            {
                A.Eq(7L, b.Run(new VaultFilter(), null, CancellationToken.None), "everything");
                A.Eq(6L, b.Run(EnNl(), null, CancellationToken.None), "en|nl");
                var f = EnNl(); f.Fields[VaultFields.Client] = new List<string> { "Acme" };
                A.Eq(3L, b.Run(f, null, CancellationToken.None), "Client Acme (one unit has two clients)");
                f.Fields[VaultFields.Project] = new List<string> { "PROJ-001", "PROJ-002" };
                A.Eq(2L, b.Run(f, null, CancellationToken.None), "Client Acme and Project either");
                f = EnNl(); f.Origins = new[] { "studio" };
                A.Eq(2L, b.Run(f, null, CancellationToken.None), "origin studio");
                f = EnNl(); f.Search = "pomp";
                A.Eq(1L, b.Run(f, null, CancellationToken.None), "search pomp (either side)");
                f.SearchIn = VaultSearchIn.Source;
                A.Eq(0L, b.Run(f, null, CancellationToken.None), "pomp is not in the English source");
                f.SearchIn = VaultSearchIn.Target;
                A.Eq(1L, b.Run(f, null, CancellationToken.None), "pomp is in the Dutch target, also for a unit stored nl>en");
                f = EnNl(); f.Search = "THE VALVE";
                A.Eq(1L, b.Run(f, null, CancellationToken.None), "search ignores case");
                f = EnNl(); f.Search = "100%";
                A.Eq(1L, b.Run(f, null, CancellationToken.None), "% is literal");
                f.Search = "h_r";
                A.Eq(1L, b.Run(f, null, CancellationToken.None), "_ is literal (match_rate)");
                f = EnNl(); f.ChangedFrom = new DateTime(2026, 6, 1, 0, 0, 0, DateTimeKind.Utc);
                A.Eq(2L, b.Run(f, null, CancellationToken.None), "changed from June");
                f.ChangedFrom = null; f.ChangedTo = new DateTime(2026, 6, 1, 0, 0, 0, DateTimeKind.Utc);
                A.Eq(1L, b.Run(f, null, CancellationToken.None), "changed before June (undated never match)");
                f = EnNl(); f.User = "anna";
                A.Eq(2L, b.Run(f, null, CancellationToken.None), "user anna");
                f = EnNl(); f.User = "ANN";
                A.Eq(2L, b.Run(f, null, CancellationToken.None), "user contains, case ignored");
                f = EnNl(); f.FieldsContaining[VaultFields.Project] = "proj-00";
                A.Eq(2L, b.Run(f, null, CancellationToken.None), "project contains");
                f.FieldsContaining[VaultFields.Client] = "cm";
                A.Eq(2L, b.Run(f, null, CancellationToken.None), "and client contains");
                f.FieldsContaining[VaultFields.Project] = "002";
                A.Eq(1L, b.Run(f, null, CancellationToken.None), "PROJ-002 only");
                A.Eq(1L, f.Count(lib.StorePath, CancellationToken.None), "Count agrees");
                f.FieldsContaining[VaultFields.Project] = "%";
                A.Eq(0L, b.Run(f, null, CancellationToken.None), "% is literal in a field filter");
                f = EnNl(); f.Fields[VaultFields.Client] = new List<string> { "Nobody" };
                A.Eq(0L, b.Run(f, null, CancellationToken.None), "no such client");
                A.Eq(0, All(b).Count, "no rows");
            }
        }

        public static void RowsAreOrientedAndSorted()
        {
            var lib = Filled("browse-sort");
            using (var b = new VaultBrowser(lib.StorePath))
            {
                b.Run(EnNl(), new VaultSort { By = VaultSortBy.Source }, CancellationToken.None);
                var rows = All(b);
                A.Eq(6, rows.Count, "six rows");
                A.True(rows.All(r => r.SourceLang == "en" && r.TargetLang == "nl"), "every row en > nl, also the one stored nl>en");
                A.Eq("A 100% match_rate.", rows[0].SourceRaw, "first by source, case ignored");
                A.Eq("apple pie", rows[1].SourceRaw, "apple after A 100%");
                A.Eq("Zebra crossing.", rows[5].SourceRaw, "Zebra last");
                var valve = rows.Single(r => r.SourceRaw == "The valve closes.");
                A.Eq("De klep sluit.", valve.TargetRaw, "flipped target");
                A.Eq("PROJ-002", valve.FieldText(VaultFields.Project), "fields");
                A.Eq("bob", valve.ChangedBy, "changed by");
                A.Eq(Jun, valve.Changed, "changed");
                A.Eq("studio", valve.Origin, "origin");
                A.Eq("Acme; Other", rows[1].FieldText(VaultFields.Client), "two clients");
                for (int i = 0; i < rows.Count; i++) A.Eq((long)i, rows[i].Index, "index");

                b.Run(new VaultFilter { Pair = "en|nl", SourceLang = "nl" }, new VaultSort { By = VaultSortBy.Source, Descending = true }, CancellationToken.None);
                rows = All(b);
                A.True(rows.All(r => r.SourceLang == "nl"), "nl > en");
                A.Eq("Zebrapad.", rows[0].SourceRaw, "descending by Dutch source");

                b.Run(EnNl(), new VaultSort { By = VaultSortBy.Changed, Descending = true }, CancellationToken.None);
                rows = All(b);
                A.True(rows[0].Changed == Jun && rows[1].Changed == Jun && rows[2].Changed == Jan, "newest first");
                A.True(rows.Skip(3).All(r => r.Changed == null), "undated last, also descending");
                b.Run(EnNl(), new VaultSort { By = VaultSortBy.Changed }, CancellationToken.None);
                A.Eq(Jan, All(b)[0].Changed, "oldest first");
                A.True(All(b).Skip(3).All(r => r.Changed == null), "undated last, ascending too");

                b.Run(EnNl(), new VaultSort { By = VaultSortBy.Field, Field = VaultFields.Client }, CancellationToken.None);
                rows = All(b);
                A.Eq("Acme", rows[0].FieldText(VaultFields.Client).Split(';')[0], "Acme first");
                A.Eq("", rows[5].FieldText(VaultFields.Client), "no client last");

                var page = b.Rows(2, 2);
                A.Eq(2, page.Count, "a page of two");
                A.Eq(2L, page[0].Index, "page starts at 2");
                A.Eq(1, b.Rows(5, 10).Count, "last page is short");
                A.Eq(0, b.Rows(6, 10).Count, "past the end");
            }
        }

        public static void RemovedUnitShowsAsMissingAndEditViaCandidate()
        {
            var lib = Filled("browse-remove");
            lib.Build(null, CancellationToken.None);
            using (var b = new VaultBrowser(lib.StorePath))
            {
                b.Run(EnNl(), new VaultSort { By = VaultSortBy.Source }, CancellationToken.None);
                var zebra = All(b).Single(r => r.SourceRaw == "Zebra crossing.");
                A.True(lib.Remove(zebra.ToCandidate(), "en", "nl", "tester") != null, "queued");
                Settle(lib);
                var again = b.Rows(zebra.Index, 1).Single();
                A.True(again.Missing, "gone from the store, shown as missing until the next run");
                A.Eq(5L, b.Run(EnNl(), null, CancellationToken.None), "the next run leaves it out");
                int total;
                A.Eq(1, lib.Removed(0, out total).Count, "in Removed translations");

                var pump = All(b).Single(r => r.SourceRaw == "The pump starts.");
                var c = pump.ToCandidate();
                var edit = lib.Edit(new VaultTranslationEdit
                {
                    SourceLang = "en", TargetLang = "nl", ShownSource = c.SourceRaw, ShownTarget = c.TargetRaw,
                    NewSource = c.SourceRaw, NewTarget = "De pomp begint.", Fields = c.Fields, OldFields = c.Fields, OldChanged = c.Changed, OldChangedBy = c.ChangedBy,
                }, "tester");
                A.True(edit != null && edit.TextChanged, "edit queued");
                Settle(lib);
                var f = EnNl(); f.Search = "begint";
                A.Eq(1L, b.Run(f, null, CancellationToken.None), "edited text in the store");
                var row = All(b).Single();
                A.Eq("PROJ-001", row.FieldText(VaultFields.Project), "fields kept");
                A.Eq("tester", row.ChangedBy, "changed by the editor");
                A.True(lib.Lookup(VaultMarkup.Parse("The pump starts."), "en", "nl", 70, 5).Any(m => VaultMarkup.Plain(m.Candidate.TargetRaw) == "De pomp begint."), "the index offers the edited text");
                A.True(!lib.Lookup(VaultMarkup.Parse("The pump starts."), "en", "nl", 70, 5).Any(m => VaultMarkup.Plain(m.Candidate.TargetRaw) == "De pomp start."), "and not the old one");
            }
        }

        public static void StopLeavesNoResult()
        {
            var lib = Filled("browse-stop");
            using (var b = new VaultBrowser(lib.StorePath))
            using (var cts = new CancellationTokenSource())
            {
                b.Run(EnNl(), null, CancellationToken.None);
                cts.Cancel();
                A.Throws<OperationCanceledException>(() => b.Run(EnNl(), null, cts.Token), "stopped");
                A.Eq(0L, b.Count, "no count");
                A.Eq(0, b.Rows(0, 10).Count, "no rows");
                A.Eq(6L, b.Run(EnNl(), null, CancellationToken.None), "runs again afterwards");
            }
        }

        public static void ValuesForFilterLists()
        {
            var lib = Filled("browse-values");
            A.Eq("Acme|Other", string.Join("|", VaultBrowser.Values(lib.StorePath, VaultFields.Client, null, 100)), "clients");
            A.Eq("Acme", string.Join("|", VaultBrowser.Values(lib.StorePath, VaultFields.Client, "cm", 100)), "typed narrows");
            A.Eq("Acme", string.Join("|", VaultBrowser.Values(lib.StorePath, VaultFields.Client, null, 1)), "at most max");
            A.Eq("anna|bob", string.Join("|", VaultBrowser.Values(lib.StorePath, "@user", null, 100)), "users");
            A.Eq(0, VaultBrowser.Values(Path.Combine(Scratch.Folder("browse-none"), "none.db"), VaultFields.Client, null, 100).Count, "no store: none");
        }

        public static void FilteredExportTakesWhatTheFilterTakes()
        {
            var lib = Filled("browse-export");
            var f = EnNl(); f.Fields[VaultFields.Client] = new List<string> { "Acme" }; f.Search = "p";
            long expected;
            using (var b = new VaultBrowser(lib.StorePath)) expected = b.Run(f, null, CancellationToken.None);
            A.Eq(3L, expected, "three Acme units with a p: pump, klep, apple pie");
            var tmx = Path.Combine(Scratch.Folder("browse-export-out"), "acme.tmx");
            var result = VaultExport.Export(lib.StorePath, tmx, f, null, CancellationToken.None);
            A.Eq(expected, result.Units, "export count = browser count");
            var doc = new XmlDocument(); doc.Load(tmx);
            A.Eq(3, doc.SelectNodes("//tu").Count, "three tu in the file");
            A.True(doc.InnerXml.Contains("appeltaart") && doc.InnerXml.Contains("De pomp start.") && doc.InnerXml.Contains("De klep sluit.") && !doc.InnerXml.Contains("Zebrapad"), "the right ones");
            // The old call (pair and origins) still works, through the filter.
            var all = VaultExport.Export(lib.StorePath, Path.Combine(Scratch.Folder("browse-export-out"), "all.tmx"), "en|nl", new[] { "workbench" }, null, CancellationToken.None);
            A.Eq(2L, all.Units, "pair + origin");
        }

        public static void CodesAreCountedPerLanguage()
        {
            var lib = Filled("browse-codes");
            var counts = EnNl().Codes(lib.StorePath, CancellationToken.None);
            A.Eq(6L, counts.Units, "six en-nl units");
            A.Eq("nl 4, nl-NL 2", counts.Describe("nl", CultureInfo.InvariantCulture), "Dutch codes as stored");
            A.Eq("en 4, en-GB 2", counts.Describe("en", CultureInfo.InvariantCulture), "English codes as stored");
            A.Eq(5L, counts.BySource["en"], "five stored English first");
            A.Eq(1L, counts.BySource["nl"], "one stored Dutch first");
            A.Eq("nl-NL", counts.DefaultCode("nl"), "the proposed code has a country, though plain nl is commoner");
            A.Eq("de", new VaultCodeCounts().DefaultCode("de"), "no units: the language itself");
            var acme = EnNl(); acme.Fields[VaultFields.Client] = new List<string> { "Other" };
            A.Eq("nl 2", acme.Codes(lib.StorePath, CancellationToken.None).Describe("nl", CultureInfo.InvariantCulture), "the filter applies");
        }

        public static void ExportOnePairWritesOneDirectionAndOneCodePerLanguage()
        {
            var lib = Filled("browse-onepair");
            var tmx = Path.Combine(Scratch.Folder("browse-onepair-out"), "nl-be.tmx");
            var codes = new VaultExportCodes { Source = "nl-BE", Target = "en-US" };   // codes none of the units has
            var r = VaultExport.Export(lib.StorePath, tmx, EnNl(), null, CancellationToken.None, codes);
            A.Eq(6L, r.Units, "six units");
            var doc = new XmlDocument(); doc.Load(tmx);
            A.Eq("nl-BE", doc.SelectSingleNode("/tmx/header/@srclang").Value, "the header names the one source language");
            foreach (XmlElement tu in doc.SelectNodes("//tu"))
            {
                var tuvs = tu.SelectNodes("tuv");
                A.Eq("nl-BE", tu.GetAttribute("srclang"), "every tu nl-BE first");
                A.Eq("nl-BE", ((XmlElement)tuvs[0]).GetAttribute("xml:lang"), "Dutch first");
                A.Eq("en-US", ((XmlElement)tuvs[1]).GetAttribute("xml:lang"), "English second");
            }
            var pump = doc.SelectSingleNode("//tu[tuv/seg='The pump starts.']");
            A.Eq("De pomp start.", pump.SelectSingleNode("tuv[1]/seg").InnerText, "a unit stored English first now has its Dutch first");
            var press = doc.SelectSingleNode("//tu[contains(tuv[1]/seg, 'Druk op')]");
            A.True(press != null && press.SelectNodes("tuv[1]/seg/bpt").Count == 1 && press.SelectNodes("tuv[2]/seg/bpt").Count == 1, "tags kept on both sides");

            // EverTM counts every variant as one language: the file gives back the same six units.
            var again = VaultLibrary.For(Scratch.Folder("browse-onepair-again"));
            var imp = again.Import((store, p, c) => VaultTmx.Import(store, tmx, p, c), null, CancellationToken.None);
            A.Eq(6L, imp.Added, "re-imported: six units");
            var dup = lib.Import((store, p, c) => VaultTmx.Import(store, tmx, p, c), null, CancellationToken.None);
            A.Eq(0L, dup.Added, "into the EverTM it came from: nothing new");
        }

        public static void ExportCodesThatDoNotFitAreRefused()
        {
            var lib = Filled("browse-badcodes");
            var folder = Scratch.Folder("browse-badcodes-out");
            var tmx = Path.Combine(folder, "x.tmx");
            void Refused(VaultFilter f, string s, string t, string what)
            {
                A.Throws<ArgumentException>(() => VaultExport.Export(lib.StorePath, tmx, f, null, CancellationToken.None, new VaultExportCodes { Source = s, Target = t }), what);
                A.True(!File.Exists(tmx) && Directory.GetFiles(folder).Length == 0, what + ": no file, not even a temporary one");
            }
            Refused(EnNl(), "de-DE", "en-GB", "German for an en-nl export");
            Refused(EnNl(), "nl-NL", "nl-BE", "Dutch twice");
            Refused(EnNl(), "nl NL", "en-GB", "not a code");
            Refused(new VaultFilter(), "nl-NL", "en-GB", "all language pairs");
            A.Eq(null, new VaultExportCodes { Source = "en-gb", Target = "NL" }.Problem("en|nl"), "case does not matter");
        }

        /// <summary>
        /// Timings on a COPY of a real store (never the user's own): "browsescale &lt;copy of evertm.db&gt;". Read-only.
        /// Prints counts and times only: field values can be client names.
        /// </summary>
        public static int Scale(string[] args)
        {
            var store = args.Length > 0 ? args[0] : null;
            if (store == null || !File.Exists(store)) { Console.WriteLine("usage: browsescale <copy of evertm.db>"); return 2; }
            if (Scratch.IsReal(store)) { Console.WriteLine("Refusing: that is the real EverTM. Pass a copy."); return 2; }
            string pair = null;
            using (var c = new Microsoft.Data.Sqlite.SqliteConnection("Data Source=" + store + ";Mode=ReadOnly;Pooling=False"))
            {
                c.Open();
                using (var cmd = c.CreateCommand()) { cmd.CommandText = "SELECT lang_a || '|' || lang_b FROM units GROUP BY 1 ORDER BY count(*) DESC LIMIT 1"; pair = (string)cmd.ExecuteScalar(); }
            }
            var src = pair.Split('|')[0];
            {
                var sw0 = Stopwatch.StartNew();
                var codes = new VaultFilter { Pair = pair }.Codes(store, CancellationToken.None);
                Console.WriteLine($"{"language codes of the pair",-40} {codes.Units,10:N0} units  {sw0.ElapsedMilliseconds,6} ms  ({codes.ByLanguage.Sum(l => l.Value.Count)} codes)");
            }
            var clients = VaultBrowser.Values(store, VaultFields.Client, null, 5);
            using (var b = new VaultBrowser(store))
            {
                void T(string what, VaultFilter f, VaultSort s)
                {
                    var sw = Stopwatch.StartNew();
                    long n = b.Run(f, s, CancellationToken.None);
                    long run = sw.ElapsedMilliseconds;
                    sw.Restart();
                    var rows = b.Rows(Math.Max(0, n / 2), 200);
                    Console.WriteLine($"{what,-40} {n,10:N0} units  run {run,6} ms  200 rows from the middle {sw.ElapsedMilliseconds,4} ms");
                }
                var all = new VaultFilter { Pair = pair, SourceLang = src };
                T("all, stored order", all, null);
                T("all, newest changed first", all, new VaultSort { By = VaultSortBy.Changed, Descending = true });
                T("all, by source", all, new VaultSort { By = VaultSortBy.Source });
                T("all, by target", all, new VaultSort { By = VaultSortBy.Target });
                T("all, by Client", all, new VaultSort { By = VaultSortBy.Field, Field = VaultFields.Client });
                foreach (var word in new[] { "the", "octrooi", "zwenkwiel" })
                {
                    var f = all.Copy(); f.Search = word;
                    T("search '" + word + "'", f, new VaultSort { By = VaultSortBy.Source });
                }
                if (clients.Count > 0)
                {
                    var f = all.Copy(); f.Fields[VaultFields.Client] = new List<string> { clients[0] };
                    T("first client, by changed", f, new VaultSort { By = VaultSortBy.Changed, Descending = true });
                }
                var d = all.Copy(); d.ChangedFrom = DateTime.UtcNow.AddDays(-90);
                T("changed in the last 90 days", d, null);
                using (var cts = new CancellationTokenSource(150))
                {
                    var sw3 = Stopwatch.StartNew();
                    try { b.Run(all, new VaultSort { By = VaultSortBy.Source }, cts.Token); Console.WriteLine("Stop: the run finished before it was stopped"); }
                    catch (OperationCanceledException) { Console.WriteLine($"{"Stop after 150 ms, by source",-40} stopped after {sw3.ElapsedMilliseconds} ms; rows now {b.Rows(0, 10).Count}"); }
                }
                var sw2 = Stopwatch.StartNew();
                var docs = VaultBrowser.Values(store, VaultFields.Document, "a", 200);
                Console.WriteLine($"{"Document values containing 'a'",-40} {docs.Count,10:N0} values in {sw2.ElapsedMilliseconds} ms");
            }
            return 0;
        }
    }
}
