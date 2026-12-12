using System;

namespace Supervertaler.Core
{
    /// <summary>
    /// What every translation request promises about its reply, whichever prompt
    /// is selected. One wording for every Supervertaler product.
    ///
    /// <para>Written after a live memoQ job, where the model appended an English
    /// note addressed to the translator, in markdown, to a Dutch target, and the
    /// plugin wrote it into the grid. memoQ has no base system prompt of its own -
    /// the library prompt IS the system prompt - so what a reply could contain was
    /// whatever the selected prompt happened to say, and the Default Translation
    /// Prompt said nothing firm. The base prompt Trados wraps around every prompt
    /// forbids commentary in one line, and gives a model no sanctioned place to
    /// put a remark it thinks matters.</para>
    ///
    /// <para>So a host puts this on the end of every system prompt, after the
    /// library prompt and anything else it adds, where a prompt cannot switch it
    /// off by accident. A prompt may add to it - its own examples of good
    /// comments, a different language for them - but the shape of the reply is
    /// fixed here. It is the same text on every request of a job, so it sits
    /// inside the provider's cached prefix.</para>
    ///
    /// <para>The words are backed by <see cref="ReplyCheck"/>, which refuses a
    /// reply that breaks them. Instructions alone were what failed.</para>
    /// </summary>
    public static class OutputContract
    {
        public const string Heading = "# OUTPUT CONTRACT";

        /// <summary>The block itself, heading included.</summary>
        public static readonly string Text = string.Join(Environment.NewLine, new[]
        {
            Heading,
            "",
            "Fixed. It applies whatever the instructions above say.",
            "",
            "- Return the translation of each segment you are given and nothing else: no preamble, no notes,",
            "  no explanations, no alternatives, no markdown, no quotation marks or code fences around it,",
            "  and never the source text again. When the request numbers the segments, start each",
            "  translation with its number as asked; otherwise return the translation alone.",
            "- Keep the number and order of segments exactly as delivered.",
            "- Reproduce every inline tag and placeholder exactly: the same tags, the same number of them,",
            "  each around the translated words that correspond to what it wrapped in the source.",
            "- If something must be brought to the translator's attention - a defect in the source, a real",
            "  ambiguity, an error you corrected in a 100% translation memory match, a deliberate departure",
            "  from the terminology - add ONE marker at the very end of that segment's translation, outside",
            "  any tag:",
            "      [[TC: <text>]]",
            "  At most one per segment, 5 to 20 words. Write it as the translator's comment to the client,",
            "  in English unless the instructions above say otherwise: state the fact and the fix, with no",
            "  reasoning and no \"I\". Example: [[TC: \"100 000 miljoen euro\" means EUR 100 billion. Please check.]]",
            "- A segment with nothing to flag gets no marker.",
            "- Never put commentary anywhere else in the reply.",
        });

        /// <summary>
        /// The same promise for a proofreading request, whose reply is a verdict on
        /// each segment rather than a translation. It goes on the end of the
        /// proofreading system prompt for the same reason <see cref="Text"/> goes
        /// on the end of a translation one: a prompt the translator chose cannot
        /// switch it off, and the format the host parses is written down once.
        ///
        /// <para>What it adds besides the format is the register of a source
        /// query - written as a <c>[[TC: ...]]</c> comment is written, to the
        /// client, so the translator can pass it on as it stands - and the
        /// <c>Corrected:</c> line: the whole translation with the fix made, so a
        /// host can write the fix into the segment at the translator's request
        /// instead of leaving them to retype advice. A host that does so checks
        /// first that the segment still reads as it did when it was sent and that
        /// the line carries the source's tags, and writes nothing otherwise
        /// (Trados: Apply on the Reports tab). A host that only shows the report
        /// can ignore the line.</para>
        /// </summary>
        public static readonly string ProofreadText = Proofread(withSource: true);

        /// <summary>
        /// <see cref="ProofreadText"/> for a check of the translation alone, sent
        /// without its source: a final read after post-editing, for typos, words
        /// left behind, grammar and punctuation, at roughly half the tokens. The
        /// verdict format is the same, so the same parser reads it and the same
        /// Corrected line can be applied. What goes is the source query, which a
        /// request with no source cannot raise; a line says so, because a prompt
        /// written for the full check may still ask for one.
        /// </summary>
        public static readonly string ProofreadTargetOnlyText = Proofread(withSource: false);

        private static string Proofread(bool withSource)
        {
            var lines = new System.Collections.Generic.List<string>
            {
                Heading,
                "",
                "Fixed. It applies whatever the instructions above say.",
                "",
                "- Give one verdict for every segment you are given, in the order given, each headed by the",
                "  segment's number exactly as it was given: [SEGMENT 0001]. Nothing before the first verdict and",
                "  nothing after the last: no preamble, no summary, no markdown, no code fences.",
                "- A segment with nothing wrong is one line: [SEGMENT 0001] OK",
                "- A segment with a problem is [SEGMENT 0001] ISSUE, followed by these lines, each on a line of its own:",
                "      Issue: <what is wrong>",
                "      Evidence: <the segment numbers that show it; leave this line out when there are none>",
                "      Suggestion: <how to fix it>",
                "      Corrected: <the segment's whole translation with the fix made>",
                "- The Corrected line comes last. It is the translation exactly as given, with only the fixes named",
                "  in the Issue line made: every other word, space and punctuation mark as it was, and every inline",
                "  tag and placeholder kept exactly as written and where it was, unless its place is the problem.",
                "  It may be written into the segment as it stands, so it holds the translation and nothing else.",
                "  A translation that runs over several lines keeps its line breaks.",
            };
            if (withSource)
            {
                lines.AddRange(new[]
                {
                    "- When the problem is in the SOURCE (a typo, a missing word, a contradiction), start the Issue line",
                    "  with \"Source query:\" and write the rest as the translator's comment to the client: 5 to 20 words,",
                    "  in English unless the instructions above say otherwise, stating the fact and the fix, with no",
                    "  reasoning and no \"I\". Say in the Suggestion line whether the translation needs to change, and",
                    "  leave the Corrected line out when it does not.",
                    "  Example: Issue: Source query: \"100 000 miljoen euro\" means EUR 100 billion. Please check.",
                });
            }
            else
            {
                lines.AddRange(new[]
                {
                    "- This request carries no source text, so no Issue line is a source query, and no issue may rest",
                    "  on what the source might say.",
                });
            }
            lines.Add("- Never put commentary anywhere else in the reply.");
            return string.Join(Environment.NewLine, lines);
        }

        /// <summary>
        /// The promise for a Revise request: the selected prompt describes a change
        /// to make to translations that exist (a form of address, a spelling
        /// convention, a client rule, a term whose change reaches the grammar), and
        /// the reply proposes a revised target for each segment the change applies
        /// to. Only the format and the "change nothing else" rule are fixed here;
        /// what to change is entirely the prompt's, with no reviewer persona or
        /// quality checks around it. A host shows each REVISED segment as a
        /// proposal and writes its Revised line only when the translator accepts
        /// it, after checking that the segment still reads as it did and that the
        /// line carries the source's tags (Trados: Apply on the Reports tab).
        /// </summary>
        public static readonly string ReviseText = Revise(withSource: true);

        /// <summary><see cref="ReviseText"/> for a request sent without the
        /// source: a change that needs only the translation, such as a spelling
        /// convention, at roughly half the tokens.</summary>
        public static readonly string ReviseTargetOnlyText = Revise(withSource: false);

        /// <summary>The words a Revise reply's verdicts use. A host's parser
        /// reads these, so they are written down once.</summary>
        public const string ReviseUnchanged = "UNCHANGED";
        public const string ReviseRevised = "REVISED";

        private static string Revise(bool withSource)
        {
            var lines = new System.Collections.Generic.List<string>
            {
                Heading,
                "",
                "Fixed. It applies whatever the instructions above say.",
                "",
                "- Give one answer for every segment you are given, in the order given, each headed by the",
                "  segment's number exactly as it was given: [SEGMENT 0001]. Nothing before the first answer and",
                "  nothing after the last: no preamble, no summary, no markdown, no code fences.",
                "- A segment the instructions do not ask you to change is one line: [SEGMENT 0001] " + ReviseUnchanged,
                "- A segment you change is [SEGMENT 0001] " + ReviseRevised + ", followed by these lines, each on a line of its own:",
                "      Change: <what you changed, 3 to 15 words>",
                "      Revised: <the segment's whole translation with the change made>",
                "- Change only what the instructions ask for, and what that change forces on the words around it",
                "  (articles, agreement, verb forms, possessives). Every other word, space and punctuation mark stays",
                "  exactly as it was, even where you would phrase it differently.",
                "- The Revised line comes last. Keep every inline tag and placeholder exactly as written, around the",
                "  same words. It may be written into the segment as it stands, so it holds the translation and",
                "  nothing else. A translation that runs over several lines keeps its line breaks.",
                "- Write the Change line in English unless the instructions above say otherwise.",
            };
            lines.Add(withSource
                ? "- The source is there for reference. Revise the translation, never the source."
                : "- This request carries no source text. Work from the translation alone.");
            lines.Add("- Never put commentary anywhere else in the reply.");
            return string.Join(Environment.NewLine, lines);
        }

        /// <summary>
        /// Said once more, in front of the segment, when the first reply broke the
        /// contract and the request is being made again.
        /// </summary>
        public const string Reminder =
            "Your previous reply to this request was rejected because it contained text that is not the "
            + "translation. Return the translation only. If something must be flagged, put ONE [[TC: ...]] "
            + "marker at the very end, written to the client, and nothing else.";
    }
}
