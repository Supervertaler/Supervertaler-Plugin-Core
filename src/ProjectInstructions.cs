// Project instructions: a Markdown file at the top of the CAT tool's project
// folder, written before the work starts (by a project manager, from the
// client's instructions). Product-neutral: it reads a folder, and both plugins
// hand it the folder and the target language.
//
// Asked for by an agency user (Dec 2026). Not the bank's project file
// (MemoryBanks.ProjectsFolder): that one lives inside the bank and holds what
// was decided DURING the work. This one lives with the project, is managed
// outside Supervertaler (the agency's own pre-translation tool reads it too),
// and is archived with the project.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace Supervertaler.Core
{
    /// <summary>
    /// Finds and reads <c>supervertaler-instructions.md</c> in a project folder,
    /// with the language files the memory banks use
    /// (<see cref="BankLanguageFiles"/>): <c>supervertaler-instructions.nl.md</c>
    /// goes with work into any Dutch, <c>supervertaler-instructions.nl-BE.md</c>
    /// with work into nl-BE only, and where they disagree the variant's file wins
    /// over the language's, which wins over the plain file. All that apply are
    /// sent, in that order, as the banks' language files are.
    ///
    /// <para>Read fresh on every call, never cached: the file is edited outside
    /// Supervertaler while the CAT tool is open, and a file of a few kilobytes is
    /// cheaper to read than a watcher is to keep right. The folder is listed by
    /// name only; at most three files are opened, however many language files
    /// the folder holds.</para>
    ///
    /// <para>Never throws, and nothing needs to exist: no folder, no file, an
    /// empty file all mean "no instructions". A file that cannot be read (locked,
    /// not UTF-8) is reported in <see cref="Loaded.Problems"/> rather than
    /// skipped silently.</para>
    /// </summary>
    public static class ProjectInstructions
    {
        /// <summary>The file name without <c>.md</c>; a language file adds <c>.nl-BE</c> before it.</summary>
        public const string BaseName = "supervertaler-instructions";

        /// <summary>The plain file: <c>supervertaler-instructions.md</c>.</summary>
        public const string FileName = BaseName + ".md";

        /// <summary>
        /// The most characters sent, all files together: about 8,000 tokens, a
        /// third of the memory bank's budget. A brief of purpose, audience and
        /// sensitive points is a page or two; past this the rest is cut, and the
        /// prompt and the product both say so.
        /// </summary>
        public const int MaxChars = 32000;

        /// <summary>Less room than this left for a file that does not fit: it is not sent at all, rather than as a stub.</summary>
        internal const int MinCutChars = 1000;

        /// <summary>One file that was read.</summary>
        public sealed class Part
        {
            /// <summary>The file name, as on disk.</summary>
            public string FileName;

            /// <summary>Its full path.</summary>
            public string Path;

            /// <summary>What is sent: trimmed, and cut short when <see cref="Truncated"/>.</summary>
            public string Text;

            /// <summary>The file's length in characters, before any cut.</summary>
            public long FullChars;

            /// <summary>Cut short to stay within <see cref="MaxChars"/>.</summary>
            public bool Truncated;
        }

        /// <summary>What a project folder holds for one target language.</summary>
        public sealed class Loaded
        {
            /// <summary>The folder looked in.</summary>
            public string Folder;

            /// <summary>The target language the files were chosen for, canonical (<c>nl-BE</c>), or null when not known.</summary>
            public string TargetLanguage;

            /// <summary>What is sent, in sending order: plain file, language file, variant file.</summary>
            public List<Part> Parts = new List<Part>();

            /// <summary>Instruction files in the folder that are for another target language, by name.</summary>
            public List<string> OtherLanguageFiles = new List<string>();

            /// <summary>Files that should have been sent and could not be, each with the reason, in words.</summary>
            public List<string> Problems = new List<string>();

            /// <summary>True when anything is sent.</summary>
            public bool HasContent => Parts.Count > 0;

            /// <summary>True when any part was cut short.</summary>
            public bool Truncated => Parts.Any(p => p.Truncated);

            /// <summary>Characters sent, all parts together.</summary>
            public int SentChars => Parts.Sum(p => p.Text?.Length ?? 0);
        }

        /// <summary>
        /// The path of the plain file in <paramref name="projectFolder"/>, or of
        /// the file for <paramref name="languageTag"/> (<c>nl-BE</c>) when given.
        /// Null when there is no folder.
        /// </summary>
        public static string PathFor(string projectFolder, string languageTag = null)
        {
            if (string.IsNullOrWhiteSpace(projectFolder)) return null;
            var name = string.IsNullOrWhiteSpace(languageTag) ? FileName : BaseName + "." + languageTag.Trim() + ".md";
            try { return Path.Combine(projectFolder, name); }
            catch { return null; }
        }

        /// <summary>
        /// True for <c>supervertaler-instructions.md</c> and its language files,
        /// and for nothing else - not <c>supervertaler-instructions-old.md</c>,
        /// not <c>supervertaler-instructions.draft.md</c>.
        /// </summary>
        public static bool IsInstructionsFile(string fileName)
        {
            if (string.IsNullOrEmpty(fileName)) return false;
            if (string.Equals(fileName, FileName, StringComparison.OrdinalIgnoreCase)) return true;
            return BankLanguageFiles.TagOf(fileName) != null
                && string.Equals(StemOf(fileName), BaseName, StringComparison.OrdinalIgnoreCase);
        }

        // "supervertaler-instructions.nl-BE.md" -> "supervertaler-instructions"
        private static string StemOf(string fileName)
        {
            var withoutMd = fileName.Substring(0, fileName.Length - 3);
            var dot = withoutMd.LastIndexOf('.');
            return dot < 0 ? withoutMd : withoutMd.Substring(0, dot);
        }

        /// <summary>
        /// Reads what <paramref name="projectFolder"/> holds for work into
        /// <paramref name="targetLang"/> (however the product spells it: nl-BE,
        /// Dutch (Belgium), dut-BE). With no target known, only the plain file is
        /// sent: a folder can hold a file for every language of the project, and
        /// sending them all would put every language's instructions in front of
        /// the model on a guess. Never returns null.
        /// </summary>
        public static Loaded Load(string projectFolder, string targetLang, int maxChars = MaxChars)
        {
            var result = new Loaded
            {
                Folder = projectFolder,
                TargetLanguage = BankLanguageFiles.ResolveTarget(targetLang),
            };
            if (string.IsNullOrWhiteSpace(projectFolder)) return result;

            string[] names;
            try
            {
                if (!Directory.Exists(projectFolder)) return result;
                // By name only: nothing is opened that is not sent.
                names = Directory.GetFiles(projectFolder, BaseName + "*.md", SearchOption.TopDirectoryOnly)
                    .Select(Path.GetFileName)
                    .Where(IsInstructionsFile)
                    .ToArray();
            }
            catch (Exception ex)
            {
                result.Problems.Add("The project folder " + projectFolder + " could not be listed: " + ex.Message);
                return result;
            }
            Array.Sort(names, StringComparer.OrdinalIgnoreCase);

            var chosen = new List<KeyValuePair<int, string>>();
            foreach (var name in names)
            {
                if (string.Equals(name, FileName, StringComparison.OrdinalIgnoreCase))
                {
                    chosen.Add(new KeyValuePair<int, string>(0, name));
                    continue;
                }
                var fit = BankLanguageFiles.Classify(name, targetLang);
                if (fit == BankLanguageFiles.Fit.Language || fit == BankLanguageFiles.Fit.Variant)
                    chosen.Add(new KeyValuePair<int, string>(BankLanguageFiles.Rank(fit), name));
                else
                    result.OtherLanguageFiles.Add(name);
            }

            // The limit is shared, and the most specific file - the one that wins
            // where they disagree - is given room first, so it is never the one cut.
            // Sent in the other order: general first, the winner last.
            var left = Math.Max(0, maxChars);
            foreach (var name in chosen.OrderByDescending(kv => kv.Key).Select(kv => kv.Value))
            {
                var path = Path.Combine(projectFolder, name);
                var part = ReadPart(path, name, left, out var problem);
                if (problem != null) { result.Problems.Add(problem); continue; }
                if (part == null) continue;   // empty
                result.Parts.Insert(0, part);
                left = Math.Max(0, left - part.Text.Length);
            }
            return result;
        }

        /// <summary>
        /// One file, cut to <paramref name="maxChars"/> at a line break where it is
        /// longer. Null with no problem for an empty file. Read with sharing, so a
        /// file open in an editor can still be read; a UTF-16 file with a byte-order
        /// mark is read as such, and anything else must be UTF-8.
        /// </summary>
        private static Part ReadPart(string path, string name, int maxChars, out string problem)
        {
            problem = null;
            try
            {
                string text;
                long fullChars;
                using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (var reader = new StreamReader(stream, new UTF8Encoding(false, true), true))
                {
                    // One character more than may be sent, to know whether it was cut.
                    var buffer = new char[Math.Max(0, maxChars) + 1];
                    var read = 0;
                    int n;
                    while (read < buffer.Length && (n = reader.Read(buffer, read, buffer.Length - read)) > 0) read += n;
                    text = new string(buffer, 0, read);
                    fullChars = read;
                    // Past the limit: count the rest without keeping it, so the
                    // message can say how much was left out.
                    if (read == buffer.Length)
                    {
                        var skip = new char[8192];
                        while ((n = reader.Read(skip, 0, skip.Length)) > 0) fullChars += n;
                    }
                }

                if (string.IsNullOrWhiteSpace(text) || IsSkeletonOnly(text)) return null;
                text = WithoutSkeletonNote(text);

                var part = new Part { FileName = name, Path = path, FullChars = fullChars };
                if (fullChars > maxChars)
                {
                    // A few lines of a long file read as the whole of it: not sent.
                    if (maxChars < MinCutChars)
                    {
                        problem = name + " was not sent: the other instruction files already fill the "
                            + MaxChars.ToString("N0", System.Globalization.CultureInfo.InvariantCulture) + " characters sent.";
                        return null;
                    }
                    var cut = text.Substring(0, maxChars);
                    var lastBreak = cut.LastIndexOf('\n');
                    if (lastBreak > maxChars / 2) cut = cut.Substring(0, lastBreak);
                    part.Text = cut.Trim();
                    part.Truncated = true;
                }
                else
                {
                    part.Text = text.Trim();
                }
                return part;
            }
            catch (DecoderFallbackException)
            {
                problem = name + " is not UTF-8 text, so it was not sent. Save it as UTF-8 in an editor.";
                return null;
            }
            catch (FileNotFoundException) { return null; }        // removed between listing and reading
            catch (DirectoryNotFoundException) { return null; }
            catch (Exception ex)
            {
                problem = name + " could not be read, so it was not sent: " + ex.Message;
                return null;
            }
        }

        /// <summary>
        /// True when every non-blank line is one <see cref="Skeleton"/> writes, for
        /// any project name: a file created and never filled in is not instructions.
        /// </summary>
        internal static bool IsSkeletonOnly(string text)
        {
            var skeleton = new HashSet<string>(
                Skeleton("x").Replace("\r\n", "\n").Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0),
                StringComparer.Ordinal);
            foreach (var raw in text.Replace("\r\n", "\n").Split('\n'))
            {
                var line = raw.Trim();
                if (line.Length == 0) continue;
                // The heading names the project, so any name will do: "##" from
                // 214, "#" in a file made before.
                if (line.StartsWith("## Instructions for ", StringComparison.Ordinal)
                    || line.StartsWith("# Instructions for ", StringComparison.Ordinal)) continue;
                if (!skeleton.Contains(line)) return false;
            }
            return true;
        }

        /// <summary>
        /// <paramref name="text"/> without the note <see cref="Skeleton"/> starts a
        /// file with, when it is still there word for word: it tells the person
        /// what to write, not the model what to do.
        /// </summary>
        internal static string WithoutSkeletonNote(string text)
        {
            var skeleton = Skeleton("x").Replace("\r\n", "\n");
            var start = skeleton.IndexOf("<!--", StringComparison.Ordinal);
            var note = skeleton.Substring(start).TrimEnd('\n');
            var lf = text.Replace("\r\n", "\n");
            var at = lf.IndexOf(note, StringComparison.Ordinal);
            if (at < 0) return text;
            return lf.Remove(at, note.Length);
        }

        /// <summary>
        /// The section for a prompt, or null when there is nothing to send.
        /// <paramref name="withinBank"/>: it goes inside the # SUPERMEMORY block,
        /// after the client section and before the project notes, whose order of
        /// precedence the block's own list states. Otherwise it stands alone, for a
        /// request with no memory bank.
        /// </summary>
        public static string FormatSection(Loaded loaded, bool withinBank, bool hasProjectNotes)
        {
            if (loaded == null || !loaded.HasContent) return null;

            var sb = new StringBuilder(loaded.SentChars + 1024);
            sb.AppendLine(withinBank ? "# Project instructions" : "# PROJECT INSTRUCTIONS");
            sb.AppendLine();
            sb.AppendLine("Instructions for this project, written before the work started (for example the");
            sb.AppendLine("client's instructions, or a brief on purpose, audience and sensitive points).");
            if (withinBank)
            {
                sb.AppendLine("**They take precedence over the memory bank above"
                    + (hasProjectNotes
                        ? ". The project notes below were recorded during the work and take precedence over them.**"
                        : ".**"));
            }
            else
            {
                sb.AppendLine("**Where they disagree with the termbase or translation memory matches, follow these instructions.**");
            }

            var several = loaded.Parts.Count > 1;
            if (several)
            {
                sb.AppendLine();
                sb.AppendLine("Where these files disagree, the file for the language variant wins over the file");
                sb.AppendLine("for the language, and both win over the general file.");
            }

            foreach (var part in loaded.Parts)
            {
                sb.AppendLine();
                if (several)
                {
                    sb.AppendLine("## " + part.FileName);
                    sb.AppendLine();
                }
                // The file's own headings go under the section's (and under the
                // file's name when there are several): a "# Instructions for ..."
                // left as it is reads as a new section of the prompt.
                sb.AppendLine(MarkdownHeadings.NestUnder(part.Text, several ? 3 : 2));
                if (part.Truncated)
                {
                    sb.AppendLine();
                    sb.AppendLine("> CUT SHORT: " + part.FileName + " is longer than what could be sent ("
                        + part.Text.Length.ToString("N0", System.Globalization.CultureInfo.InvariantCulture) + " of "
                        + part.FullChars.ToString("N0", System.Globalization.CultureInfo.InvariantCulture)
                        + " characters). If a question turns on the part left out, say so rather than guessing.");
                }
            }
            return sb.ToString().TrimEnd();
        }

        /// <summary>
        /// The heading a block made by <see cref="MemoryBankReader.FormatForPrompt(KbContext, Loaded)"/>
        /// starts with: <c># PROJECT INSTRUCTIONS</c> when it holds only the
        /// instructions, else <c># SUPERMEMORY</c>. For a prompt's rules that name
        /// the section, so they name one that is there.
        /// </summary>
        public static string HeadingOf(string block) =>
            (block ?? "").TrimStart().StartsWith("# PROJECT INSTRUCTIONS", StringComparison.Ordinal)
                ? "# PROJECT INSTRUCTIONS" : "# SUPERMEMORY";

        /// <summary>
        /// One line for a log or a status line: what was sent, what was cut, what
        /// could not be read. Null when the folder holds no instruction files at all.
        /// </summary>
        public static string Describe(Loaded loaded)
        {
            if (loaded == null) return null;
            var lines = new List<string>();
            if (loaded.HasContent)
            {
                lines.Add("Project instructions: " + string.Join(", ", loaded.Parts.Select(p => p.FileName))
                    + " (" + loaded.SentChars.ToString("N0", System.Globalization.CultureInfo.InvariantCulture) + " characters)"
                    + (loaded.Truncated
                        ? ", cut short to the " + MaxChars.ToString("N0", System.Globalization.CultureInfo.InvariantCulture) + " characters sent"
                        : "")
                    + ".");
            }
            foreach (var problem in loaded.Problems) lines.Add("Project instructions: " + problem);
            return lines.Count == 0 ? null : string.Join(" ", lines);
        }

        /// <summary>
        /// What a new file starts with: a level-2 heading and a short note on what goes
        /// in, which a project manager overwrites. Only headings and the note:
        /// nothing in it reads as an instruction, so an untouched file instructs
        /// the model to do nothing in particular.
        /// </summary>
        public static string Skeleton(string projectName)
        {
            var title = string.IsNullOrWhiteSpace(projectName) ? "this project" : projectName.Trim();
            // "##": the file is sent under a heading of the prompt's own
            // (FormatSection), and a "#" would read as a section beside it.
            return "## Instructions for " + title + "\r\n"
                + "\r\n"
                + "<!-- Written before the work starts: the client's instructions, the purpose and audience\r\n"
                + "     of the text, and anything sensitive. Supervertaler sends this file with every AI task\r\n"
                + "     in this project, above the memory bank. Delete this comment when you write here. -->\r\n";
        }
    }
}
