using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;

namespace Supervertaler.Core.Tests
{
    /// <summary>
    /// Project instructions (214): <c>supervertaler-instructions.md</c> at the top
    /// of the CAT tool's project folder, written before the work starts, ranked
    /// above the client's bank and below the bank's project notes. Asked for by an
    /// agency user whose project managers write them for their own tools too.
    /// </summary>
    [Tests]
    internal static class ProjectInstructionsTests
    {
        private sealed class Folder : IDisposable
        {
            public readonly string Dir = Path.Combine(Path.GetTempPath(), "sv-instructions-" + Guid.NewGuid().ToString("N"));
            public string Project => Path.Combine(Dir, "PROJ-001");
            public string Backups => Path.Combine(Dir, "backups");

            public Folder() { Directory.CreateDirectory(Project); }

            public string Write(string name, string text, Encoding encoding = null)
            {
                var path = Path.Combine(Project, name);
                File.WriteAllText(path, text, encoding ?? new UTF8Encoding(false));
                return path;
            }

            public void Dispose() { try { Directory.Delete(Dir, true); } catch { } }
        }

        private const string Plain = "# Instructions\r\n\r\nAudience: hospital pharmacists. Keep drug names in English.\r\n";
        private const string Dutch = "Use 'u', never 'je'.\r\n";
        private const string Flemish = "Use Belgian spelling of month names.\r\n";

        // ── Nothing to read ──────────────────────────────────────────────────

        public static void NoFolder_NoFile_Empty_AllMeanNothing()
        {
            Assert.True(!ProjectInstructions.Load(null, "nl-BE").HasContent, "no project folder: nothing");
            Assert.True(!ProjectInstructions.Load(@"C:\no\such\folder\" + Guid.NewGuid(), "nl-BE").HasContent, "a folder that moved away: nothing");
            Assert.True(ProjectInstructions.Load(@"C:\no\such\folder\" + Guid.NewGuid(), "nl-BE").Problems.Count == 0, "and no problem reported for it");

            using (var f = new Folder())
            {
                var none = ProjectInstructions.Load(f.Project, "nl-BE");
                Assert.True(!none.HasContent && none.Problems.Count == 0, "no file: nothing, and nothing wrong");
                Assert.True(ProjectInstructions.Describe(none) == null, "and nothing to say about it");

                f.Write(ProjectInstructions.FileName, "  \r\n\r\n ");
                Assert.True(!ProjectInstructions.Load(f.Project, "nl-BE").HasContent, "an empty file is no instructions");

                f.Write(ProjectInstructions.FileName, ProjectInstructions.Skeleton("PROJ-001"));
                Assert.True(!ProjectInstructions.Load(f.Project, "nl-BE").HasContent, "nor is the file as Create made it");

                f.Write(ProjectInstructions.FileName, ProjectInstructions.Skeleton("PROJ-001") + "\r\nAudience: patients.\r\n");
                var written = ProjectInstructions.Load(f.Project, "nl-BE");
                Assert.True(written.HasContent && written.Parts[0].Text.Contains("Audience: patients."), "written in, it is sent");
                Assert.True(!written.Parts[0].Text.Contains("<!--"), "without the note Create put there for the person");
            }
        }

        public static void OnlyTheRightNames_AreInstructions()
        {
            Assert.True(ProjectInstructions.IsInstructionsFile("supervertaler-instructions.md"), "the plain file");
            Assert.True(ProjectInstructions.IsInstructionsFile("Supervertaler-Instructions.nl-BE.md"), "a variant file, any case");
            Assert.True(ProjectInstructions.IsInstructionsFile("supervertaler-instructions.sr-Latn-RS.md"), "with a script");
            Assert.True(!ProjectInstructions.IsInstructionsFile("supervertaler-instructions-old.md"), "not a renamed copy");
            Assert.True(!ProjectInstructions.IsInstructionsFile("supervertaler-instructions.draft.md"), "not a draft");
            Assert.True(!ProjectInstructions.IsInstructionsFile("old.supervertaler-instructions.nl.md"), "not another stem");
        }

        // ── Reading ──────────────────────────────────────────────────────────

        public static void PlainFile_IsRead_AndReadFreshEachTime()
        {
            using (var f = new Folder())
            {
                f.Write(ProjectInstructions.FileName, Plain);
                var first = ProjectInstructions.Load(f.Project, "Dutch (Belgium)");
                Assert.True(first.HasContent && first.Parts[0].Text.Contains("hospital pharmacists"), "the file is read");
                Assert.True(!first.Truncated, "a short file is whole");

                // Edited outside while the CAT tool is open: the next request sees it.
                f.Write(ProjectInstructions.FileName, "Audience: patients.\r\n");
                var second = ProjectInstructions.Load(f.Project, "Dutch (Belgium)");
                Assert.True(second.Parts[0].Text == "Audience: patients.", "the next read has the edit");
            }
        }

        public static void LanguageFiles_FollowTheBanksRule()
        {
            using (var f = new Folder())
            {
                f.Write(ProjectInstructions.FileName, Plain);
                f.Write("supervertaler-instructions.nl.md", Dutch);
                f.Write("supervertaler-instructions.nl-BE.md", Flemish);
                f.Write("supervertaler-instructions.fr-FR.md", "Pas de majuscules.\r\n");

                var be = ProjectInstructions.Load(f.Project, "nl-BE");
                Assert.Equal("supervertaler-instructions.md|supervertaler-instructions.nl.md|supervertaler-instructions.nl-BE.md",
                    string.Join("|", be.Parts.Select(p => p.FileName)), "nl-BE gets plain, language, variant, in that order");
                Assert.True(be.OtherLanguageFiles.SequenceEqual(new[] { "supervertaler-instructions.fr-FR.md" }), "the French file is named as not sent");

                var nl = ProjectInstructions.Load(f.Project, "nl-NL");
                Assert.Equal(2, nl.Parts.Count, "nl-NL gets the plain and the Dutch file, not the Belgian one");

                var fr = ProjectInstructions.Load(f.Project, "French (France)");
                Assert.True(fr.Parts.Any(p => p.FileName.EndsWith(".fr-FR.md")) && !fr.Parts.Any(p => p.FileName.Contains(".nl")), "French work gets French");

                var unknown = ProjectInstructions.Load(f.Project, null);
                Assert.Equal(1, unknown.Parts.Count, "with no target known only the plain file goes");

                var section = ProjectInstructions.FormatSection(be, true, false);
                Assert.True(section.Contains("## supervertaler-instructions.nl-BE.md"), "several files are each headed by name");
                Assert.True(section.Contains("the file for the language variant wins"), "and the prompt says which wins");
            }
        }

        public static void HundredLanguageFiles_OnlyThoseThatApplyAreOpened()
        {
            using (var f = new Folder())
            {
                var codes = new[] { "de", "fr", "es", "it", "pt", "pl", "sv", "da", "fi", "cs" };
                var regions = new[] { "AT", "BE", "CH", "DE", "ES", "FR", "IT", "LU", "NL", "PT" };
                foreach (var c in codes)
                    foreach (var r in regions)
                        f.Write("supervertaler-instructions." + c + "-" + r + ".md", "For " + c + "-" + r + ".\r\n");
                f.Write(ProjectInstructions.FileName, Plain);

                // Every other file is locked: opening one would fail and show as a problem.
                var locks = Directory.GetFiles(f.Project, "supervertaler-instructions.*-*.md")
                    .Where(p => !p.EndsWith(".de-AT.md", StringComparison.Ordinal))
                    .Select(p => new FileStream(p, FileMode.Open, FileAccess.Read, FileShare.None))
                    .ToList();
                try
                {
                    var watch = Stopwatch.StartNew();
                    var loaded = ProjectInstructions.Load(f.Project, "de-AT");
                    watch.Stop();
                    Assert.Equal(2, loaded.Parts.Count, "the plain file and the de-AT file");
                    Assert.Equal(0, loaded.Problems.Count, "the 99 others were never opened");
                    Assert.Equal(99, loaded.OtherLanguageFiles.Count, "but they are named");
                    Assert.True(watch.ElapsedMilliseconds < 1000, "and it takes well under a second (" + watch.ElapsedMilliseconds + " ms)");
                }
                finally { foreach (var l in locks) l.Dispose(); }
            }
        }

        public static void LargeFile_IsCutAtALine_AndSaysSo()
        {
            using (var f = new Folder())
            {
                var sb = new StringBuilder();
                for (int i = 0; sb.Length < ProjectInstructions.MaxChars * 3; i++)
                    sb.Append("Rule ").Append(i).Append(": keep the register formal throughout the document.\r\n");
                f.Write(ProjectInstructions.FileName, sb.ToString());

                var loaded = ProjectInstructions.Load(f.Project, "nl-BE");
                var part = loaded.Parts.Single();
                Assert.True(part.Truncated && loaded.Truncated, "a file over the limit is cut");
                Assert.True(part.Text.Length <= ProjectInstructions.MaxChars, "to the limit");
                Assert.True(part.Text.EndsWith("document."), "at the end of a line, not in the middle of one");
                Assert.Equal((long)sb.Length, part.FullChars, "its full length is known");

                var section = ProjectInstructions.FormatSection(loaded, true, false);
                Assert.True(section.Contains("CUT SHORT"), "the prompt says it was cut");
                Assert.True(ProjectInstructions.Describe(loaded).Contains("cut short"), "and so does the log line");

                // Shared between files: the variant file, which wins, is never the one cut.
                f.Write("supervertaler-instructions.nl-BE.md", Flemish);
                var both = ProjectInstructions.Load(f.Project, "nl-BE");
                Assert.Equal("supervertaler-instructions.md|supervertaler-instructions.nl-BE.md",
                    string.Join("|", both.Parts.Select(p => p.FileName)), "both go, in sending order");
                Assert.True(!both.Parts[1].Truncated && both.Parts[1].Text == Flemish.Trim(), "the variant file whole");
                Assert.True(both.Parts[0].Truncated, "the general file cut");
                Assert.True(both.SentChars <= ProjectInstructions.MaxChars, "within the limit together");

                // A variant file that fills the limit alone: the general file is not sent, and that is said.
                f.Write("supervertaler-instructions.nl-BE.md", sb.ToString());
                var full = ProjectInstructions.Load(f.Project, "nl-BE");
                Assert.Equal(1, full.Parts.Count, "nothing is left for the general file");
                Assert.True(full.Problems.Any(p => p.Contains(ProjectInstructions.FileName + " was not sent")), "and the problem names it");
            }
        }

        public static void Unreadable_AndNotUtf8_AreReported_NotSkippedSilently()
        {
            using (var f = new Folder())
            {
                // Windows-1252: an é is one byte that is not UTF-8.
                File.WriteAllBytes(Path.Combine(f.Project, ProjectInstructions.FileName),
                    new byte[] { (byte)'C', (byte)'a', (byte)'f', 0xE9, (byte)'\r', (byte)'\n' });
                var ansi = ProjectInstructions.Load(f.Project, "nl-BE");
                Assert.True(!ansi.HasContent, "a file that is not UTF-8 is not sent garbled");
                Assert.True(ansi.Problems.Single().Contains("not UTF-8"), "and the problem says why");

                f.Write(ProjectInstructions.FileName, Plain, new UTF8Encoding(true));
                Assert.True(ProjectInstructions.Load(f.Project, "nl-BE").Parts[0].Text.StartsWith("# Instructions"), "UTF-8 with a BOM is read, BOM dropped");

                f.Write(ProjectInstructions.FileName, Plain, Encoding.Unicode);
                Assert.True(ProjectInstructions.Load(f.Project, "nl-BE").Parts[0].Text.Contains("pharmacists"), "UTF-16 with a BOM (Notepad's 'Unicode') is read");

                var path = f.Write(ProjectInstructions.FileName, Plain);
                using (new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                {
                    var locked = ProjectInstructions.Load(f.Project, "nl-BE");
                    Assert.True(!locked.HasContent && locked.Problems.Single().Contains("could not be read"), "a locked file is reported");
                }
                using (new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.Read))
                    Assert.True(ProjectInstructions.Load(f.Project, "nl-BE").HasContent, "a file merely open in an editor is read");
            }
        }

        // ── In the prompt ────────────────────────────────────────────────────

        public static void Prompt_InstructionsSitBetweenClientAndProjectNotes()
        {
            using (var f = new Folder())
            {
                var bank = Path.Combine(f.Dir, "memory-banks", "acme");
                Directory.CreateDirectory(Path.Combine(bank, "projects"));
                File.WriteAllText(Path.Combine(bank, "brief.md"), "# Acme\r\n\r\nFormal register.\r\n");
                File.WriteAllText(Path.Combine(bank, "projects", "PROJ-001.md"),
                    "# Project: PROJ-001\r\n\r\n## Notes\r\n\r\nThe client prefers 'tilt gauge'.\r\n");
                f.Write(ProjectInstructions.FileName, Plain);

                var ctx = new MemoryBankReader(bank).LoadContext("PROJ-001", null, "en", "nl-BE", tokenBudget: 0);
                var instructions = ProjectInstructions.Load(f.Project, "nl-BE");
                var block = MemoryBankReader.FormatForPrompt(ctx, instructions);

                int client = block.IndexOf("# Client:", StringComparison.Ordinal);
                int mine = block.IndexOf("# Project instructions", StringComparison.Ordinal);
                int notes = block.IndexOf("# Project: PROJ-001\r\n\r\n**", StringComparison.Ordinal);
                Assert.True(client > 0 && mine > client && notes > mine, "client, then instructions, then the project notes");
                Assert.True(block.Contains("hospital pharmacists"), "with the text");
                Assert.True(block.Contains("1. The project section") && block.Contains("2. The project instructions section")
                    && block.Contains("3. The client section"), "and the precedence list in the same order");
                Assert.True(block.Contains("Overrides the project instructions, the client section above.") == false
                    && block.Contains("Overrides the project instructions and the client section above."), "the notes say they override them");

                // Without the instructions the block is exactly as it was.
                Assert.Equal(MemoryBankReader.FormatForPrompt(ctx), MemoryBankReader.FormatForPrompt(ctx, ProjectInstructions.Load(null, "nl-BE")),
                    "no instructions, no change");
                Assert.True(!MemoryBankReader.FormatForPrompt(ctx).Contains("project instructions"), "and no line about them");
            }
        }

        public static void Prompt_WithNoBank_TheInstructionsStandAlone()
        {
            using (var f = new Folder())
            {
                f.Write(ProjectInstructions.FileName, Plain);
                var block = MemoryBankReader.FormatForPrompt(null, ProjectInstructions.Load(f.Project, "nl-BE"));
                Assert.True(block != null && block.StartsWith("# PROJECT INSTRUCTIONS"), "a section of their own");
                Assert.True(!block.Contains("# SUPERMEMORY"), "not dressed up as a memory bank");
                Assert.True(MemoryBankReader.FormatForPrompt(null, ProjectInstructions.Load(null, null)) == null, "and nothing at all without them");
            }
        }

        // ── Headings one level down (214) ─────────────────────────────────────

        /// <summary>Every heading of <paramref name="block"/> at the start of a
        /// line, in order, as "#..# text".</summary>
        private static string[] Headings(string block) =>
            block.Replace("\r\n", "\n").Split('\n').Where(l => l.StartsWith("#", StringComparison.Ordinal)).ToArray();

        public static void Prompt_TheFilesOwnHeadingsSitUnderTheSection()
        {
            using (var f = new Folder())
            {
                // A user's own file, with "#" for its title and "##" below it.
                f.Write(ProjectInstructions.FileName,
                    "# Brief for PROJ-001\r\n\r\nAudience: patients.\r\n\r\n## Terms\r\n\r\nKeep 'stent'.\r\n");
                var alone = MemoryBankReader.FormatForPrompt(null, ProjectInstructions.Load(f.Project, "nl-BE"));
                var h = Headings(alone);
                Assert.True(h.Count(x => x.StartsWith("# ", StringComparison.Ordinal)) == 1 && h[0] == "# PROJECT INSTRUCTIONS",
                    "standing alone: the section's is the only top-level heading, got " + string.Join(" | ", h));
                Assert.True(h.Contains("## Brief for PROJ-001") && h.Contains("### Terms"), "the file's, one level down, in order");
                Assert.True(alone.Contains("Audience: patients.") && alone.Contains("Keep 'stent'."), "and its text as it was");

                // Inside the bank: under # Project instructions, beside # Client.
                var bank = Path.Combine(f.Dir, "memory-banks", "acme");
                Directory.CreateDirectory(bank);
                File.WriteAllText(Path.Combine(bank, "brief.md"), "# Acme\r\n\r\nFormal register.\r\n");
                var ctx = new MemoryBankReader(bank).LoadContext("PROJ-001", null, "en", "nl-BE", tokenBudget: 0);
                var inBank = Headings(MemoryBankReader.FormatForPrompt(ctx, ProjectInstructions.Load(f.Project, "nl-BE")));
                int at = Array.IndexOf(inBank, "# Project instructions");
                Assert.True(at > 0 && inBank[at + 1] == "## Brief for PROJ-001" && inBank[at + 2] == "### Terms",
                    "in the bank: under # Project instructions, got " + string.Join(" | ", inBank));

                // Several files: each under its "## file name".
                f.Write("supervertaler-instructions.nl.md", "# Dutch\r\n\r\nUse 'u'.\r\n");
                var several = Headings(MemoryBankReader.FormatForPrompt(null, ProjectInstructions.Load(f.Project, "nl-BE")));
                Assert.True(several.Contains("## supervertaler-instructions.nl.md") && several.Contains("### Dutch")
                    && several.Contains("### Brief for PROJ-001") && several.Contains("#### Terms"),
                    "several files: under each file's name, got " + string.Join(" | ", several));
            }
        }

        public static void Template_IsLevelTwo_AndAnOldTemplateIsStillEmpty()
        {
            Assert.True(ProjectInstructions.Skeleton("PROJ-001").StartsWith("## Instructions for PROJ-001\r\n"), "the template's heading is ##");
            using (var f = new Folder())
            {
                // As the template is now: sent unchanged, no deeper.
                f.Write(ProjectInstructions.FileName, ProjectInstructions.Skeleton("PROJ-001") + "\r\nAudience: patients.\r\n");
                var block = MemoryBankReader.FormatForPrompt(null, ProjectInstructions.Load(f.Project, "nl-BE"));
                Assert.True(block.Contains("\n## Instructions for PROJ-001") && !block.Contains("### Instructions"), "a ## heading stays ##");

                // As 214's first builds wrote it, untouched: still no instructions.
                var old = ProjectInstructions.Skeleton("PROJ-001").Replace("## Instructions for", "# Instructions for");
                f.Write(ProjectInstructions.FileName, old);
                Assert.True(!ProjectInstructions.Load(f.Project, "nl-BE").HasContent, "an untouched file from the old template is empty");
            }
        }

        public static void BankFiles_TheirTitlesSitUnderTheirSection()
        {
            using (var f = new Folder())
            {
                var bank = Path.Combine(f.Dir, "memory-banks", "acme");
                Directory.CreateDirectory(Path.Combine(bank, "projects"));
                File.WriteAllText(Path.Combine(bank, "brief.md"), "# Acme\r\n\r\nFormal register.\r\n\r\n## Standing instructions\r\n\r\n- Metric.\r\n");
                File.WriteAllText(Path.Combine(bank, "projects", "PROJ-001.md"), MemoryBanks.ProjectSkeleton("PROJ-001")
                    + "\r\n## Notes\r\n\r\nThe client prefers 'tilt gauge'.\r\n");
                var ctx = new MemoryBankReader(bank).LoadContext("PROJ-001", null, "en", "nl-BE", tokenBudget: 0);
                var block = MemoryBankReader.FormatForPrompt(ctx);
                var h = Headings(block);
                var tops = h.Where(x => x.StartsWith("# ", StringComparison.Ordinal)).ToArray();
                Assert.True(tops.All(x => x == "# SUPERMEMORY" || x.StartsWith("# Client:", StringComparison.Ordinal)
                        || x.StartsWith("# Project: ", StringComparison.Ordinal) || x == "# House defaults"),
                    "only the block's own sections are top-level, got " + string.Join(" | ", tops));
                int notes = Array.IndexOf(h, "## Project notes");
                Assert.True(notes > 0 && h[notes + 1] == "### Project: PROJ-001" && h.Contains("#### Terminology") && h.Contains("#### Notes"),
                    "the project file under ## Project notes, got " + string.Join(" | ", h));
                int brief = Array.IndexOf(h, "## Brief");
                Assert.True(brief > 0 && h[brief + 1] == "### Acme" && h[brief + 2] == "#### Standing instructions", "the brief under ## Brief");
                Assert.True(block.Contains("The client prefers 'tilt gauge'."), "the text as it was");
            }
        }

        public static void NestUnder_LeavesCodeAndHashtags_AndStopsAtSix()
        {
            var text = "# A\n#hashtag\n```\n# not a heading\n```\n##### Deep\n###### Deepest\n  # Indented\n";
            var nested = MarkdownHeadings.NestUnder(text, 3);
            Assert.Equal("### A\n#hashtag\n```\n# not a heading\n```\n###### Deep\n###### Deepest\n  ### Indented\n", nested, "nested");
            Assert.Equal("## Already\nText\n", MarkdownHeadings.NestUnder("## Already\nText\n", 2), "deep enough: unchanged");
            Assert.Equal("No headings at all.\r\n", MarkdownHeadings.NestUnder("No headings at all.\r\n", 2), "no headings: unchanged");
            Assert.Equal("## T\r\n\r\nx\r\n", MarkdownHeadings.NestUnder("# T\r\n\r\nx\r\n", 2), "CR LF kept");
            Assert.True(MarkdownHeadings.NestUnder(null, 2) == null, "null stays null");

            // Scale: a file at the 32,000-character limit of 1,000 headings, in well under a second.
            var big = new StringBuilder();
            for (int i = 0; i < 1000; i++) big.Append("# H").Append(i).Append("\r\n").Append(new string('x', 25)).Append("\r\n");
            var sw = Stopwatch.StartNew();
            var outText = MarkdownHeadings.NestUnder(big.ToString(), 2);
            sw.Stop();
            Assert.True(outText.Split('\n').Count(l => l.StartsWith("## H", StringComparison.Ordinal)) == 1000, "every heading moved");
            Assert.True(sw.ElapsedMilliseconds < 500, "fast: " + sw.ElapsedMilliseconds + " ms");
        }

        // ── Writing ──────────────────────────────────────────────────────────

        public static void Save_CreatesKeepsLineEndings_AndRefusesAnOutsideEdit()
        {
            using (var f = new Folder())
            {
                var path = ProjectInstructions.PathFor(f.Project);
                Assert.True(!BankFileStore.LoadFile(path).Ok && BankFileStore.LoadFile(path).Error == null, "a missing file is not an error");

                var created = BankFileStore.SaveFile(path, ProjectInstructions.Skeleton("PROJ-001"), BankFileStore.NewFile, f.Backups);
                Assert.True(created.Ok && created.Created, "Create makes the file");
                Assert.True(!BankFileStore.SaveFile(path, "x", BankFileStore.NewFile, f.Backups).Ok, "and will not make it twice");

                // A project manager's LF-only file: an edit keeps it LF-only.
                File.WriteAllBytes(path, Encoding.UTF8.GetBytes("Line one\nLine two\n"));
                var read = BankFileStore.LoadFile(path);
                var saved = BankFileStore.SaveFile(path, "Line one\r\nLine 2\r\n", read.Version, f.Backups);
                Assert.True(saved.Ok, "the edit is saved");
                Assert.Equal("Line one\nLine 2\n", File.ReadAllText(path), "in the file's own line endings");
                Assert.True(saved.Backup != null && File.Exists(saved.Backup), "the previous version is kept");
                Assert.True(saved.Backup.StartsWith(f.Backups, StringComparison.OrdinalIgnoreCase), "outside the project folder");

                // Edited outside between reading and saving: not overwritten.
                var mine = BankFileStore.LoadFile(path);
                File.WriteAllText(path, "Their edit\n");
                var clash = BankFileStore.SaveFile(path, "My edit\n", mine.Version, f.Backups);
                Assert.True(!clash.Ok && clash.Conflict, "an outside edit is never overwritten");
                Assert.Equal("Their edit\n", File.ReadAllText(path), "their text stays");
                Assert.Equal("Their edit\n", clash.Content, "and comes back to merge");

                var gone = BankFileStore.SaveFile(Path.Combine(f.Dir, "moved", ProjectInstructions.FileName), "x", BankFileStore.NewFile, f.Backups);
                Assert.True(!gone.Ok && gone.Error.Contains("does not exist"), "a folder that moved is not recreated");

                File.WriteAllBytes(path, new byte[] { 0x43, 0xE9, 0x0A });
                Assert.True(BankFileStore.LoadFile(path).Error.Contains("not UTF-8"), "a file that is not UTF-8 is not opened for editing");
            }
        }
    }
}
