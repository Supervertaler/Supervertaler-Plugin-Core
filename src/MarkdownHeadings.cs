// Headings of a Markdown file that is sent inside a section of a prompt.
//
// A prompt is one Markdown document, and its sections are its top-level
// headings (# SUPERMEMORY, # INSTRUCTIONS, # TERMBASE). A file put inside one
// of them with its own top-level heading - the project instructions'
// "# Instructions for ...", a project file's "# Project: ..." - starts what
// reads as a new section of the prompt, and everything after it, up to the
// next real section, seems to belong to that file. Found in Trados 214 (Dec
// 2026), in the request a Revise run sends.
using System;
using System.Text;

namespace Supervertaler.Core
{
    /// <summary>
    /// Moves a Markdown text's headings down, so that it sits under a heading of
    /// the prompt instead of beside it.
    /// </summary>
    public static class MarkdownHeadings
    {
        /// <summary>
        /// <paramref name="text"/> with every ATX heading (<c>#</c> to
        /// <c>######</c> at the start of a line) moved down by the same number of
        /// levels, so that its highest heading is at <paramref name="minLevel"/>:
        /// a file whose top heading is <c>#</c>, put under a <c>#</c> section,
        /// gets <c>##</c> with <paramref name="minLevel"/> 2. The levels below
        /// keep their order. A text whose headings are already at
        /// <paramref name="minLevel"/> or lower is returned unchanged, so a file
        /// written with <c>##</c> stays as it is. Never deeper than <c>######</c>,
        /// where Markdown stops.
        ///
        /// <para>Lines in a fenced code block (``` or ~~~) are not headings, and
        /// neither is <c>#hashtag</c> (no space after the marks). The text is
        /// otherwise returned as it was, line endings included.</para>
        /// </summary>
        public static string NestUnder(string text, int minLevel)
        {
            if (string.IsNullOrEmpty(text) || minLevel < 2) return text;
            if (minLevel > 6) minLevel = 6;

            var top = TopLevel(text);
            if (top == 0 || top >= minLevel) return text;
            var shift = minLevel - top;

            var sb = new StringBuilder(text.Length + 64);
            string fence = null;
            int start = 0;
            while (start < text.Length)
            {
                int nl = text.IndexOf('\n', start);
                int end = nl < 0 ? text.Length : nl + 1;
                var line = text.Substring(start, end - start);

                int indent = 0, level = 0;
                if (!UpdateFence(line, ref fence) && fence == null)
                    level = HeadingLevel(line, out indent);
                if (level > 0)
                {
                    var newLevel = Math.Min(6, level + shift);
                    sb.Append(line, 0, indent).Append('#', newLevel).Append(line, indent + level, line.Length - indent - level);
                }
                else
                {
                    sb.Append(line);
                }
                start = end;
            }
            return sb.ToString();
        }

        /// <summary>The level of the highest heading in <paramref name="text"/>
        /// outside code blocks, or 0 when it has none.</summary>
        public static int TopLevel(string text)
        {
            if (string.IsNullOrEmpty(text)) return 0;
            int top = 0;
            string fence = null;
            foreach (var raw in text.Split('\n'))
            {
                if (UpdateFence(raw, ref fence) || fence != null) continue;
                var level = HeadingLevel(raw, out _);
                if (level > 0 && (top == 0 || level < top)) top = level;
            }
            return top;
        }

        // An ATX heading: up to three spaces, one to six #, then a space, a tab
        // or the end of the line. 0 for any other line.
        private static int HeadingLevel(string line, out int indent)
        {
            indent = 0;
            while (indent < line.Length && indent < 4 && line[indent] == ' ') indent++;
            if (indent > 3) return 0;
            int n = 0;
            while (indent + n < line.Length && line[indent + n] == '#') n++;
            if (n == 0 || n > 6) return 0;
            int after = indent + n;
            if (after == line.Length) return n;
            var c = line[after];
            return c == ' ' || c == '\t' || c == '\r' || c == '\n' ? n : 0;
        }

        // True when the line opens or closes a fenced code block; fence holds
        // the opening marks while inside one.
        private static bool UpdateFence(string line, ref string fence)
        {
            var t = line.TrimStart(' ');
            if (line.Length - t.Length > 3) return false;
            if (fence == null)
            {
                foreach (var mark in new[] { "```", "~~~" })
                    if (t.StartsWith(mark, StringComparison.Ordinal))
                    {
                        int n = 0;
                        while (n < t.Length && t[n] == mark[0]) n++;
                        fence = new string(mark[0], n);
                        return true;
                    }
                return false;
            }
            if (t.StartsWith(fence, StringComparison.Ordinal) && t.Substring(fence.Length).Trim(fence[0]).Trim().Length == 0)
            {
                fence = null;
                return true;
            }
            return false;
        }
    }
}
