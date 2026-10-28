using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace Supervertaler.Core
{
    /// <summary>
    /// How an XML part spells the characters XML lets a producer write more than one way:
    /// " or &amp;quot;, a line break in an attribute as &amp;#xA;, &amp;#10; or &amp;#x0A;, a
    /// no-break space raw or as &amp;#x00a0;, &gt; raw or as &amp;gt;. To XML these are the same
    /// character. Trados reads some text raw (hyperlink field codes), so to it they are not.
    ///
    /// <para>A census of the raw part: for text and for attribute values separately, every
    /// character reference and entity, per character and form, counted, and every literal
    /// character counted. <see cref="DocxTagCleaner"/> learns from it which form to write;
    /// <see cref="DocxEquivalence"/> compares two censuses to prove nothing was respelled.</para>
    ///
    /// <para>The scanner only tells text, tags and attribute values apart - enough for
    /// spellings, not a parser. Scale: one pass over the part, counting into arrays, so memory
    /// is fixed and a 37 MB part takes about a second.</para>
    /// </summary>
    internal sealed class XmlSpelling
    {
        internal const int Text = 0, Attribute = 1;

        /// <summary>Per region, per character: reference form → count.</summary>
        internal readonly Dictionary<char, Dictionary<string, int>>[] References =
            { new Dictionary<char, Dictionary<string, int>>(), new Dictionary<char, Dictionary<string, int>>() };

        /// <summary>Per region, how often each character occurs as itself.</summary>
        internal readonly int[][] Literals = { new int[65536], new int[65536] };

        internal static XmlSpelling Of(Stream part)
        {
            var census = new XmlSpelling();
            var buffer = new char[65536];
            var reference = new StringBuilder();
            bool inTag = false, inReference = false;
            char quote = '\0';   // the delimiter of the attribute value we are in, or none
            using (var r = new StreamReader(part, Encoding.UTF8, true, buffer.Length, true))
            {
                int n;
                while ((n = r.Read(buffer, 0, buffer.Length)) > 0)
                {
                    for (int i = 0; i < n; i++)
                    {
                        char c = buffer[i];
                        int region = quote != '\0' ? Attribute : Text;
                        if (inReference)
                        {
                            reference.Append(c);
                            if (c == ';')
                            {
                                census.Count(reference.ToString(), region);
                                inReference = false;
                            }
                            else if (reference.Length > 12)
                            {
                                inReference = false;   // not a reference after all
                            }
                        }
                        else if (inTag && quote == '\0')
                        {
                            if (c == '"' || c == '\'') quote = c;
                            else if (c == '>') inTag = false;
                        }
                        else if (inTag && c == quote) quote = '\0';
                        else if (!inTag && c == '<') inTag = true;
                        else if (c == '&')
                        {
                            inReference = true;
                            reference.Clear().Append(c);
                        }
                        else census.Literals[region][c]++;
                    }
                }
            }
            return census;
        }

        private void Count(string form, int region)
        {
            var c = Decode(form);
            if (c == null) return;
            if (!References[region].TryGetValue(c.Value, out var forms)) References[region][c.Value] = forms = new Dictionary<string, int>(StringComparer.Ordinal);
            forms[form] = forms.TryGetValue(form, out var k) ? k + 1 : 1;
        }

        /// <summary>The character a reference stands for, or null (unknown entity, or beyond U+FFFF).</summary>
        private static char? Decode(string form)
        {
            switch (form)
            {
                case "&quot;": return '"';
                case "&apos;": return '\'';
                case "&amp;": return '&';
                case "&lt;": return '<';
                case "&gt;": return '>';
            }
            int code = -1;
            if (form.StartsWith("&#x", StringComparison.OrdinalIgnoreCase))
                int.TryParse(form.Substring(3, form.Length - 4), System.Globalization.NumberStyles.HexNumber, null, out code);
            else if (form.StartsWith("&#", StringComparison.Ordinal))
                int.TryParse(form.Substring(2, form.Length - 3), out code);
            return code > 0 && code <= 0xFFFF && (code < 0xD800 || code > 0xDFFF) ? (char)code : (char?)null;
        }

        /// <summary>
        /// Every form a character takes in a region: its references, and "" for itself when it
        /// occurs literally.
        /// </summary>
        internal Dictionary<string, int> Forms(int region, char c)
        {
            var forms = References[region].TryGetValue(c, out var refs) ? new Dictionary<string, int>(refs, StringComparer.Ordinal) : new Dictionary<string, int>(StringComparer.Ordinal);
            if (Literals[region][c] > 0) forms[""] = Literals[region][c];
            return forms;
        }

        /// <summary>
        /// What to write for each character in a region where the part's own spelling differs
        /// from what XmlWriter writes: its most frequent reference, or the character itself for a
        /// &gt; the part writes literally. A part mixing forms gets one form, and the safety check
        /// refuses the result.
        /// </summary>
        internal Dictionary<char, string> WriteForms(int region)
        {
            var forms = new Dictionary<char, string>();
            foreach (var entry in References[region])
            {
                var best = entry.Value.OrderByDescending(f => f.Value).ThenBy(f => f.Key, StringComparer.Ordinal).First();
                if (best.Value >= Literals[region][entry.Key]) forms[entry.Key] = best.Key;
            }
            if (!forms.ContainsKey('>') && Literals[region]['>'] > 0) forms['>'] = ">";
            return forms;
        }

        /// <summary>
        /// Null when <paramref name="candidate"/> spells every character as this part does, else
        /// why not. Text: for each character that is a reference anywhere, every form's count must
        /// match - joining runs moves text, never removes it. Attribute values: the set of forms,
        /// for characters both parts still use - joining runs removes duplicate formatting, and
        /// with it some attribute values.
        /// </summary>
        internal string Differs(XmlSpelling candidate)
        {
            foreach (var region in new[] { Text, Attribute })
            {
                var chars = References[region].Keys.Union(candidate.References[region].Keys).OrderBy(c => c);
                foreach (var c in chars)
                {
                    var a = Forms(region, c);
                    var b = candidate.Forms(region, c);
                    if (region == Attribute && (a.Count == 0 || b.Count == 0)) continue;
                    bool same = region == Text
                        ? a.Count == b.Count && a.All(f => b.TryGetValue(f.Key, out var k) && k == f.Value)
                        : a.Keys.OrderBy(k => k, StringComparer.Ordinal).SequenceEqual(b.Keys.OrderBy(k => k, StringComparer.Ordinal));
                    if (!same)
                        return "the spelling of " + Name(c) + " in " + (region == Text ? "text" : "attribute values") + " changed: "
                               + Describe(a) + " became " + Describe(b);
                }
            }
            return null;
        }

        private static string Name(char c) => c < 0x20 || c > 0x7E ? "U+" + ((int)c).ToString("X4") : "'" + c + "'";

        private static string Describe(Dictionary<string, int> forms) =>
            forms.Count == 0 ? "(none)" : string.Join(" ", forms.OrderBy(f => f.Key, StringComparer.Ordinal).Select(f => (f.Key.Length == 0 ? "literal" : f.Key) + "×" + f.Value));
    }
}
