using System;
using System.Text;
using UglyToad.PdfPig;
using UglyToad.PdfPig.DocumentLayoutAnalysis.TextExtractor;
using UglyToad.PdfPig.Exceptions;

namespace Supervertaler.Core
{
    /// <summary>
    /// The text of a PDF, for the chat's "Send as text only" (27 Nov 2026).
    ///
    /// <para><b>Not compiled into core.</b> This file sits outside <c>src\</c>, so
    /// <c>Supervertaler.Core.props</c> does not pick it up and core stays free of
    /// packages. A host that ships PdfPig (the official NuGet package "PdfPig",
    /// Apache-2.0; never the look-alike "UglyToad.PdfPig") links this file
    /// explicitly. The Trados plugin ships it beside its own DLLs; the memoQ
    /// editor keeps it in a subfolder, because memoQ loads every DLL in its
    /// Addins folder at start-up.</para>
    /// </summary>
    public static class ChatPdfText
    {
        /// <summary>A page with fewer letters and digits than this is counted as having no text (a scan).</summary>
        private const int MinCharsPerPage = 10;

        public sealed class Result
        {
            /// <summary>The text, with a "[Page n]" line before each page; empty when no page has text.</summary>
            public string Text = "";
            public int Pages;
            /// <summary>Pages that look scanned: no text the reader could find.</summary>
            public int PagesWithoutText;
            /// <summary>Why the PDF could not be read at all (password, damaged); null when it was read.</summary>
            public string Problem;

            public bool HasText => Text.Length > 0;
        }

        /// <summary>
        /// Reads the text of every page. Never throws for a bad PDF: the reason is
        /// in <see cref="Result.Problem"/>. Slow on very large files (seconds for
        /// hundreds of pages), so call it off the window's thread.
        /// </summary>
        public static Result Read(byte[] pdf)
        {
            var result = new Result();
            if (pdf == null || pdf.Length == 0) { result.Problem = "The file is empty."; return result; }
            try
            {
                using (var doc = PdfDocument.Open(pdf))
                {
                    result.Pages = doc.NumberOfPages;
                    var sb = new StringBuilder();
                    var any = false;
                    foreach (var page in doc.GetPages())
                    {
                        string text;
                        try { text = ContentOrderTextExtractor.GetText(page) ?? ""; }
                        catch (Exception) { text = page.Text ?? ""; }
                        if (CountLettersAndDigits(text) < MinCharsPerPage)
                        {
                            result.PagesWithoutText++;
                            continue;
                        }
                        any = true;
                        sb.Append("[Page ").Append(page.Number).Append("]\n").Append(text.Trim()).Append("\n\n");
                    }
                    if (any) result.Text = sb.ToString().TrimEnd() + "\n";
                }
            }
            catch (PdfDocumentEncryptedException)
            {
                result.Problem = "The PDF is protected with a password, so its text cannot be read.";
            }
            catch (Exception ex) when (!(ex is OutOfMemoryException))
            {
                result.Problem = "The PDF's text could not be read (" + ex.Message + ").";
            }
            return result;
        }

        private static int CountLettersAndDigits(string s)
        {
            var n = 0;
            foreach (var c in s) if (char.IsLetterOrDigit(c)) n++;
            return n;
        }

        /// <summary>
        /// What to tell the translator about a PDF's text, or null when it all
        /// reads: no text at all (a scan), some pages without text, or the reason
        /// it could not be read.
        /// </summary>
        public static string Remark(Result r)
        {
            if (r == null) return null;
            if (r.Problem != null) return r.Problem;
            if (!r.HasText) return "No text found: this looks like a scanned PDF. Send it as a PDF so the AI can read the pages as pictures.";
            if (r.PagesWithoutText > 0)
                return r.PagesWithoutText + " of " + r.Pages + " pages have no text (scanned?). As text only, the AI will not see them.";
            return null;
        }
    }
}
