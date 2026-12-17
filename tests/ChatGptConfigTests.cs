using System;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace Supervertaler.Core.Tests
{
    /// <summary>
    /// The "Set up ChatGPT desktop" button rewrites our block in Codex's
    /// config.toml. An organisation that limits which tools ChatGPT may use
    /// does it with disabled_tools / enabled_tools inside that block, so a
    /// rewrite that dropped them lifted the limit silently. These pin what a
    /// rewrite keeps and what it drops. Every file here is a temporary one;
    /// nothing reads or writes the real %USERPROFILE%\.codex\config.toml.
    /// </summary>
    [Tests]
    internal static class ChatGptConfigTests
    {
        private static ChatGptMcpSetup.Options Opts() => new ChatGptMcpSetup.Options
        {
            ProductName = "Trados",
            BlockName = "mcp_servers.supervertaler",
            ServerDir = @"X:\Example\Supervertaler\trados\mcp",
            Environment = null,
            BlockComment = "# Supervertaler for Trados - test.\n# Second comment line."
        };

        /// <summary>Through a real file, as the button does: write, read back, rewrite.</summary>
        private static string RewriteViaTempFile(string existing)
        {
            var dir = Path.Combine(Path.GetTempPath(), "sv-codex-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                var path = Path.Combine(dir, "config.toml");
                File.WriteAllText(path, existing, new UTF8Encoding(false));
                var updated = ChatGptMcpSetup.RewriteConfig(File.ReadAllText(path), Opts());
                File.WriteAllText(path, updated, new UTF8Encoding(false));
                return File.ReadAllText(path);
            }
            finally { try { Directory.Delete(dir, true); } catch { } }
        }

        private static int Count(string text, string pattern)
            => Regex.Matches(text, pattern, RegexOptions.Multiline).Count;

        private const string OtherServerBefore =
            "model = \"gpt-5\"\n\n[mcp_servers.someone_elses]\ncommand = 'C:\\tools\\other.exe'\ndisabled_tools = [\"not_ours\"]\n";

        private const string AfterOurs =
            "\n[mcp_servers.supervertaler_memoq]\ncommand = 'C:\\memoq\\SupervertalerMcpServer.exe'\nenv = { SUPERVERTALER_HOST = \"memoq\" }\n\n[profiles.work]\nmodel = \"o3\"\n";

        private static string OurOldBlock(string userLines) =>
            "\n# Supervertaler for Trados - old comment.\n" +
            "[mcp_servers.supervertaler]\n" +
            "type = \"stdio\"\n" +
            "command = 'C:\\Old\\SupervertalerMcpServer.exe'\n" +
            "args = []\n" +
            userLines +
            "enabled = true\n" +
            "startup_timeout_sec = 60\n";

        public static void AFreshWrite_HasNoTypeLine()
        {
            var fresh = RewriteViaTempFile("");
            Assert.True(fresh.Contains("[mcp_servers.supervertaler]\n"), "the block is written");
            Assert.True(!fresh.Contains("type ="), "no type line in a fresh write");
            Assert.True(!ChatGptMcpSetup.BuildBlock(Opts()).Contains("type ="), "BuildBlock writes no type line either");
            Assert.True(!fresh.Contains("disabled_tools") && !fresh.Contains("enabled_tools"), "nothing invented");
        }

        public static void ARewrite_DropsAnOldTypeLine()
        {
            var after = RewriteViaTempFile(OtherServerBefore + OurOldBlock("") + AfterOurs);
            Assert.True(!Regex.IsMatch(after, @"^type\s*=", RegexOptions.Multiline), "the old type line is gone");
            Assert.True(!after.Contains(@"C:\Old\"), "the old server path is gone");
            Assert.Equal(1, Count(after, @"^\[mcp_servers\.supervertaler\]$"), "one copy of our block");
        }

        public static void ARewrite_KeepsAOneLineDisabledTools_AndEnabledTools()
        {
            const string user =
                "disabled_tools = [\"pretranslate\", \"update_tm\"]  # set by IT\n" +
                "enabled_tools = ['get_segments', \"lookup_term\"]\n";
            var after = RewriteViaTempFile(OtherServerBefore + OurOldBlock(user) + AfterOurs);

            Assert.True(after.Contains("disabled_tools = [\"pretranslate\", \"update_tm\"]  # set by IT\n"),
                "disabled_tools kept exactly, trailing comment included");
            Assert.True(after.Contains("enabled_tools = ['get_segments', \"lookup_term\"]\n"), "enabled_tools kept exactly");
            Assert.Equal(1, Count(after, @"^disabled_tools = \[""pretranslate"""), "kept once, not twice");

            // And they sit inside our block, not in whatever follows it.
            var ours = after.Substring(after.IndexOf("[mcp_servers.supervertaler]\n", StringComparison.Ordinal));
            var next = ours.IndexOf("\n[", 1, StringComparison.Ordinal);   // none: ours is last
            if (next > 0) ours = ours.Substring(0, next);
            Assert.True(ours.Contains("disabled_tools") && ours.Contains("enabled_tools"), "both inside our block");
        }

        public static void ARewrite_KeepsAMultiLineDisabledTools()
        {
            const string user =
                "disabled_tools = [\n" +
                "    \"pretranslate\",   # writes to the document\n" +
                "    \"update_tm\",\n" +
                "    \"name with ] in it\",\n" +
                "    'and [ another',\n" +
                "]\n";
            var after = RewriteViaTempFile(OtherServerBefore + OurOldBlock(user) + AfterOurs);
            Assert.True(after.Contains(user), "the whole array kept, line for line");
            Assert.True(!after.Contains("type ="), "while the type line still goes");

            // Twice in a row changes nothing more.
            Assert.Equal(after, RewriteViaTempFile(after), "a second rewrite is byte for byte the first");
        }

        public static void ARewrite_LeavesOtherBlocksAndWhatFollowsUntouched()
        {
            const string user = "disabled_tools = [\"pretranslate\"]\n";
            var after = RewriteViaTempFile(OtherServerBefore + OurOldBlock(user) + AfterOurs);

            Assert.True(after.StartsWith(OtherServerBefore.TrimEnd('\n')), "everything before our block is unchanged");
            Assert.True(after.Contains("disabled_tools = [\"not_ours\"]"), "another server's disabled_tools stays with it");
            Assert.Equal(1, Count(after, @"^disabled_tools = \[""not_ours""\]$"), "and is not copied into ours");
            Assert.True(after.Contains(AfterOurs.Trim('\n')), "the memoQ block and the profile after ours are unchanged");
            Assert.Equal(1, Count(after, @"^\[mcp_servers\.supervertaler_memoq\]$"), "memoQ's block, whose name starts like ours, is kept");
        }

        public static void ARewrite_OfACrlfFile_KeepsTheUserLines()
        {
            var crlf = (OtherServerBefore + OurOldBlock("disabled_tools = [\r\n  \"a\",\r\n]\r\n") + AfterOurs)
                .Replace("\r\n", "\n").Replace("\n", "\r\n");
            var after = RewriteViaTempFile(crlf);
            Assert.True(after.Contains("disabled_tools = [\n  \"a\",\n]\n"), "the array survives a CRLF file");
        }

        public static void Removal_RemovesTheWholeBlock_UserLinesIncluded()
        {
            const string user =
                "disabled_tools = [\n  \"pretranslate\",\n]\n" +
                "enabled_tools = [\"get_segments\"]\n";
            var text = OtherServerBefore + OurOldBlock(user) + AfterOurs;
            var removed = ChatGptMcpSetup.RemoveOurBlock(text, "mcp_servers.supervertaler");

            Assert.True(!removed.Contains("[mcp_servers.supervertaler]"), "our header is gone");
            Assert.True(!removed.Contains("pretranslate") && !removed.Contains("get_segments"), "and so are the user's lines in it");
            Assert.True(!removed.Contains("Supervertaler for Trados"), "and our comment");
            Assert.True(removed.Contains("disabled_tools = [\"not_ours\"]"), "another server's lines stay");
            Assert.True(removed.Contains("[mcp_servers.supervertaler_memoq]") && removed.Contains("[profiles.work]"), "and what came after");
        }
    }
}
