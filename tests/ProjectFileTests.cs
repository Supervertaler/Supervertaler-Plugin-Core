using System;
using System.IO;
using System.Linq;
using System.Text;

namespace Supervertaler.Core.Tests
{
    /// <summary>
    /// The project file (212): <c>projects/&lt;project&gt;.md</c> inside the
    /// client's bank, read with that project's jobs only and winning over the
    /// bank; and the approved mark, <c>approved: true</c> in a bank's brief.md,
    /// which stops every Supervertaler write to the bank's own files while
    /// leaving its project files writable. Asked for by an agency whose banks
    /// hold only client-approved rules.
    /// </summary>
    [Tests]
    internal static class ProjectFileTests
    {
        private const string Project = "PROJ-001 Acme";

        private sealed class Banks : IDisposable
        {
            public readonly string Dir = Path.Combine(Path.GetTempPath(), "sv-project-" + Guid.NewGuid().ToString("N"));
            public string Root => Path.Combine(Dir, "memory-banks");
            public readonly BankFileStore Store;

            public Banks()
            {
                Directory.CreateDirectory(Root);
                Store = new BankFileStore(Root, Path.Combine(Dir, "backups"), null);
            }

            public string Bank(string name, params (string File, string Text)[] files)
            {
                var dir = Path.Combine(Root, name);
                Directory.CreateDirectory(dir);
                foreach (var f in files)
                {
                    var path = Path.Combine(dir, f.File.Replace('/', '\\'));
                    Directory.CreateDirectory(Path.GetDirectoryName(path));
                    File.WriteAllBytes(path, Encoding.UTF8.GetBytes(f.Text));
                }
                return dir;
            }

            public string Text(string bank, string file) =>
                File.ReadAllText(Path.Combine(Root, bank, file.Replace('/', '\\')));

            public bool Exists(string bank, string file) =>
                File.Exists(Path.Combine(Root, bank, file.Replace('/', '\\')));

            public void Dispose() { try { Directory.Delete(Dir, true); } catch { } }
        }

        private const string Brief = "# Acme\r\n\r\nFormal register.\r\n";
        private const string ApprovedBrief = "---\r\napproved: true\r\n---\r\n# Acme\r\n\r\nFormal register.\r\n";
        private const string Terms =
            "# Terminology - acme\r\n\r\n| Source | Target | Scope | Note |\r\n|---|---|---|---|\r\n" +
            "| hellingmeter | inclinometer | client | |\r\n";
        private const string ProjectNotes =
            "# Project: PROJ-001 Acme\r\n\r\n## Terminology\r\n\r\n| Source | Target | Scope | Note |\r\n|---|---|---|---|\r\n" +
            "| hellingmeter | tilt gauge | project | the client asked for it in this job |\r\n";

        // ── Reading ──────────────────────────────────────────────────────────

        public static void ProjectFile_IsSentWithItsProjectOnly()
        {
            using (var b = new Banks())
            {
                var dir = b.Bank("acme", ("brief.md", Brief), ("terminology.md", Terms),
                    ("projects/" + Project + ".md", ProjectNotes));
                var reader = new MemoryBankReader(dir);

                var mine = reader.LoadContext(Project, null, "nl", "en", tokenBudget: 0);
                Assert.True(mine.ProjectText != null && mine.ProjectText.Contains("tilt gauge"), "the project's own file is loaded");
                Assert.Equal("projects/" + Project + ".md", mine.ProjectPath, "and its path is known");

                var block = MemoryBankReader.FormatForPrompt(mine);
                Assert.True(block.Contains("# Project: " + Project), "the block has a project section");
                Assert.True(block.Contains("1. The project section"), "which is first in the order of who wins");
                Assert.True(block.IndexOf("# Client:", StringComparison.Ordinal) < block.IndexOf("# Project: " + Project + "\r\n\r\n**", StringComparison.Ordinal),
                    "and comes after the client section, as the more specific one");

                var other = reader.LoadContext("PROJ-002 Acme", null, "nl", "en", tokenBudget: 0);
                Assert.True(other.ProjectText == null, "another project of the same client does not get it");
                Assert.True(!MemoryBankReader.FormatForPrompt(other).Contains("tilt gauge"), "nor anything from it");
                Assert.True(!MemoryBankReader.FormatForPrompt(other).Contains("The project section"), "nor a line about it");

                var none = reader.LoadContext(null, null, "nl", "en", tokenBudget: 0);
                Assert.True(none.ProjectText == null && none.ProjectPath == null, "no project, no project file");
            }
        }

        public static void ProjectFile_OnItsOwn_IsContent()
        {
            using (var b = new Banks())
            {
                var dir = b.Bank("acme", ("projects/" + Project + ".md", ProjectNotes));
                var ctx = new MemoryBankReader(dir).LoadContext(Project, null, "nl", "en", tokenBudget: 0);
                Assert.True(ctx != null && ctx.HasContent, "a bank with only a project file still sends it");
                Assert.True(ctx.GetSummary().Contains("project file"), "and the summary says so");
            }
        }

        public static void ProjectFile_SkeletonOnly_IsNotSent()
        {
            using (var b = new Banks())
            {
                var dir = b.Bank("acme", ("brief.md", Brief),
                    ("projects/" + Project + ".md", MemoryBanks.ProjectSkeleton(Project)));
                var ctx = new MemoryBankReader(dir).LoadContext(Project, null, "nl", "en", tokenBudget: 0);
                Assert.True(ctx.ProjectText == null, "a project file nobody has written in is not content");
            }
        }

        public static void ProjectFile_MarkedForAssistants_IsLeftOutOfTranslation()
        {
            using (var b = new Banks())
            {
                var dir = b.Bank("acme", ("brief.md", Brief),
                    ("projects/" + Project + ".md", "---\r\naudience: assistant\r\n---\r\n" + ProjectNotes));
                var reader = new MemoryBankReader(dir);
                Assert.True(reader.LoadContext(Project, null, "nl", "en", 0, null, forTranslation: true).ProjectText == null,
                    "a translation leaves out a project file for the assistants");
                Assert.True(reader.LoadContext(Project, null, "nl", "en", 0).ProjectText != null, "the chat still reads it");
            }
        }

        public static void SharedBank_HasNoProjectFile()
        {
            using (var b = new Banks())
            {
                var dir = b.Bank(MemoryBankReader.SharedBankName, ("brief.md", Brief),
                    ("projects/" + Project + ".md", ProjectNotes));
                var ctx = new MemoryBankReader(dir).LoadContext(Project, null, "nl", "en", tokenBudget: 0);
                Assert.True(ctx == null || ctx.ProjectText == null, "_shared goes with every client, so it has no project files");
            }
        }

        public static void Budget_DropsTheProjectFileAfterTheClientsOwnFiles()
        {
            var ctx = new KbContext
            {
                ClientProfileText = new string('b', 400),
                StyleGuideText = new string('s', 4000),
                ProjectName = Project,
                ProjectPath = "projects/" + Project + ".md",
                ProjectText = new string('p', 4000),
            };
            ctx.TerminologyArticles.Add(new string('t', 4000));
            ctx.TerminologyPaths.Add("terminology.md");

            ctx.TrimToTokenBudget(1200);   // brief 100 + project 1000 fit; nothing else does
            Assert.True(ctx.ProjectText != null, "the project file is kept while the client's style and terminology go");
            Assert.True(ctx.StyleGuideText == null && ctx.TerminologyArticles.Count == 0, "the client's files went first");

            ctx.TrimToTokenBudget(500);
            Assert.True(ctx.ProjectText == null, "it is dropped when even that is not enough");
            Assert.True(ctx.TrimmedPaths.Contains("projects/" + Project + ".md"), "and the drop is reported by path");
            Assert.True(ctx.ClientProfileText != null, "before the brief is cut");
        }

        public static void Extract_NarrowsTheProjectTable_KeepsItsProse()
        {
            var ctx = new KbContext
            {
                ClientName = "acme",
                ClientProfileText = new string('b', 40000),   // well over the selection threshold
                ProjectName = Project,
                ProjectPath = "projects/" + Project + ".md",
                ProjectText = "# Project: x\r\n\r\n## Terminology\r\n\r\n| Source | Target | Scope | Note |\r\n|---|---|---|---|\r\n" +
                              "| hellingmeter | tilt gauge | project | |\r\n| aandrijving | drive | project | |\r\n\r\n" +
                              "## Reference translations\r\n\r\n**12**\r\n- Source: De behuizing.\r\n- Translation: The housing.\r\n",
            };

            var result = BankExtract.Build(ctx, "De hellingmeter meet de hoek.", "nl", "en", 0, null);
            Assert.True(result.Context.ProjectText.Contains("tilt gauge"), "a project row whose term is in the document stays");
            Assert.True(!result.Context.ProjectText.Contains("aandrijving"), "a row whose term is not is left out");
            Assert.True(result.Context.ProjectText.Contains("The housing."), "reference translations are prose, kept whole");
            Assert.True(result.Report.Any(l => l.Contains("projects/" + Project + ".md") && l.Contains("1 of 2")),
                "and the report says what was kept");
        }

        // ── The path ─────────────────────────────────────────────────────────

        public static void ProjectFilePath_IsTheProjectsOwnName()
        {
            Assert.Equal("projects/PROJ-001 Acme.md", MemoryBanks.ProjectFilePath(" PROJ-001 Acme "), "the name as Studio shows it");
            Assert.Equal("projects/PROJ001Acme.md", MemoryBanks.ProjectFilePath("PROJ:001/Acme"), "less what a file name cannot hold");
            Assert.True(MemoryBanks.ProjectFilePath("") == null && MemoryBanks.ProjectFilePath(null) == null
                && MemoryBanks.ProjectFilePath("...") == null, "no name, no file");
            Assert.Equal("projects/" + new string('a', 100) + ".md", MemoryBanks.ProjectFilePath(new string('a', 300)),
                "a very long name is cut, so the path still works");
            Assert.True(MemoryBanks.IsProjectFilePath("projects\\x.md") && !MemoryBanks.IsProjectFilePath("projects/a/x.md")
                && !MemoryBanks.IsProjectFilePath("terminology.md"), "a project file is one level down, in projects");
        }

        public static void CheckPath_AllowsProjectFiles_AndNothingDeeper()
        {
            Assert.True(BankFileStore.CheckPath("projects/PROJ-001.md", true, out var rel) == null && rel == "projects/PROJ-001.md",
                "a project file can be written");
            Assert.True(BankFileStore.CheckPath("projects/a/PROJ-001.md", true, out _) != null, "a deeper folder cannot");
            Assert.True(BankFileStore.CheckPath("projects/../brief.md", true, out _) != null, "nor a way out");
            Assert.True(BankFileStore.CheckPath("other/x.md", true, out _) != null, "nor another folder");
            Assert.True(BankFileStore.CheckPath("reference/x.md", true, out _) != null, "reference/ stays unwritten");
        }

        // ── Writing ──────────────────────────────────────────────────────────

        public static void ApprovedBank_RefusesEveryWriteToItsOwnFiles()
        {
            using (var b = new Banks())
            {
                b.Bank("acme", ("brief.md", ApprovedBrief), ("terminology.md", Terms));
                var before = b.Text("acme", "terminology.md");

                var row = b.Store.AppendTerminologyRow("acme", "behuizing", "housing", "client", null, false);
                Assert.True(!row.Ok && row.Error.Contains("approved"), "Quick Add's row into terminology.md is refused, and says why");
                Assert.True(row.Error.Contains("projects/"), "and where to write instead");

                var read = b.Store.Read("acme", "brief.md");
                Assert.True(read.Ok, "an approved bank can still be read");
                var section = b.Store.ReplaceSection("acme", "brief.md", "Reference translations", "x", read.Version, false);
                Assert.True(!section.Ok, "Add segments' section in brief.md is refused");
                var write = b.Store.Write("acme", "notes.md", "# Notes\n\nx", "new", false);
                Assert.True(!write.Ok && !b.Exists("acme", "notes.md"), "a new file at the root is refused too");
                Assert.Equal(before, b.Text("acme", "terminology.md"), "nothing changed");
            }
        }

        public static void ApprovedBank_TakesRowsInItsProjectFile()
        {
            using (var b = new Banks())
            {
                b.Bank("acme", ("brief.md", ApprovedBrief), ("terminology.md", Terms));
                var path = MemoryBanks.ProjectFilePath(Project);

                var first = b.Store.AppendTerminologyRow("acme", path, "hellingmeter", "tilt gauge", "project", "asked for in this job", false);
                Assert.True(first.Ok && first.Created, "the project file is made, though the bank has the term: the project's row overrides it");
                var text = b.Text("acme", path);
                Assert.True(text.StartsWith("# Project: " + Project), "it starts as every project file does");
                Assert.True(text.Contains("| hellingmeter | tilt gauge | project | asked for in this job |"), "with the row in its table");
                Assert.True(!text.Contains("|  |  |  |  |"), "the placeholder row filled, not left");

                var again = b.Store.AppendTerminologyRow("acme", path, "hellingmeter", "other", "project", null, false);
                Assert.True(!again.Ok && again.Error.Contains(path), "one row per decision within the project file");

                var other = b.Store.AppendTerminologyRow("acme", "figures.md", "a", "b", "project", null, false);
                Assert.True(!other.Ok, "rows go only into terminology.md or a project file");

                var ctx = new MemoryBankReader(Path.Combine(b.Root, "acme")).LoadContext(Project, null, "nl", "en", 0);
                Assert.True(ctx.ProjectText.Contains("tilt gauge"), "and it is read for the project");
            }
        }

        public static void ProjectFile_NewSection_StartsFromTheSkeleton()
        {
            using (var b = new Banks())
            {
                b.Bank("acme", ("brief.md", ApprovedBrief));
                var path = MemoryBanks.ProjectFilePath(Project);

                var r = b.Store.ReplaceSection("acme", path, "Reference translations", "**12**\n- Source: a\n- Translation: b", BankFileStore.NewFile, false);
                Assert.True(r.Ok && r.Created, "Add segments can make the project file");
                var text = b.Text("acme", path);
                Assert.True(text.StartsWith("# Project: " + Project) && text.Contains("## Terminology"), "with its title and table");
                Assert.True(text.Contains("## Reference translations") && text.Contains("- Translation: b"), "and the section");

                var read = b.Store.Read("acme", path);
                var replaced = b.Store.ReplaceSection("acme", path, "Reference translations", "**13**\n- Source: c\n- Translation: d", read.Version, false);
                Assert.True(replaced.Ok, "a second run replaces the section");
                text = b.Text("acme", path);
                Assert.True(text.Contains("- Translation: d") && !text.Contains("- Translation: b"), "and only that");
            }
        }

        public static void NotApproved_WritesAsBefore()
        {
            using (var b = new Banks())
            {
                b.Bank("acme", ("brief.md", "---\r\napproved: false\r\n---\r\n# Acme\r\n"), ("terminology.md", Terms));
                Assert.True(b.Store.AppendTerminologyRow("acme", "behuizing", "housing", "client", null, false).Ok,
                    "approved: false is not approved");

                b.Bank("beta", ("terminology.md", Terms));
                Assert.True(b.Store.AppendTerminologyRow("beta", "behuizing", "housing", "client", null, false).Ok,
                    "nor is a bank without a brief");

                b.Bank("gamma", ("brief.md", "# Gamma\r\n\r\napproved: true is only a mark in the front matter.\r\n"), ("terminology.md", Terms));
                Assert.True(b.Store.AppendTerminologyRow("gamma", "behuizing", "housing", "client", null, false).Ok,
                    "the words in the body are not the mark");
            }
        }

        public static void SharedBank_TakesNoProjectFile()
        {
            using (var b = new Banks())
            {
                b.Bank(MemoryBankReader.SharedBankName, ("brief.md", Brief));
                var r = b.Store.AppendTerminologyRow(MemoryBankReader.SharedBankName, MemoryBanks.ProjectFilePath(Project),
                    "a", "b", "project", null, true);
                Assert.True(!r.Ok && !Directory.Exists(Path.Combine(b.Root, MemoryBankReader.SharedBankName, "projects")),
                    "a project file never goes into _shared");
            }
        }

        public static void Precedence_OldOverloadIsUnchanged()
        {
            var old = MemoryBankReader.PrecedenceLayers(true, true);
            var noProject = MemoryBankReader.PrecedenceLayers(false, true, true);
            Assert.Equal(string.Join("|", old), string.Join("|", noProject), "without a project the order is as before");
            Assert.Equal(old.Count + 1, MemoryBankReader.PrecedenceLayers(true, true, true).Count, "with one, one more line, at the top");
        }
    }
}
