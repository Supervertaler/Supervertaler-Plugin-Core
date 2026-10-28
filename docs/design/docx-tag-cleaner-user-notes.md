# SuperCleaner – notes for the user guide (draft)

Running notes, written from the translator's point of view, kept up to date while
the feature is built. When it ships, the help pages are written from this file.
The technical design is in `docx-tag-cleaner.md`. Anything not built yet is marked
*(planned)*.

**Help pages** (Supervertaler-Help repo, docs.supervertaler.com):

- **Trados:** `trados/supercleaner.md`, listed under *More Tools*. It was written
  2026-10-27 on branch `help-supercleaner` and published ahead of the feature,
  under a "Not released yet" notice. A hidden checklist at its top lists what to
  settle when SuperCleaner ships. Keep it in step with this file.
- **memoQ** *(planned)*: a page next to *The Supervertaler Editor*
  (`memoq/prompt-editor.md`), under *Features (memoQ)*, once the editor can clean
  files.

The name is **SuperCleaner**, like SuperSearch, SuperVoice and SuperMemory. The
retired Workbench tool spelled it "Supercleaner".

## What it is for

Word documents made from PDFs (ABBYY FineReader, Acrobat, Word's own PDF import),
and documents edited by many people, are full of invisible formatting
differences: a slightly different character spacing here, an editing-session
marker there. Trados and memoQ turn each of those into a tag pair. SuperCleaner
removes them **before** the file reaches the CAT tool. You get fewer tags, cleaner
segments and better TM matches, and the finished document looks the same as the
original.

Background, kept low-key on purpose (a short note near the end of a page, not the
lead):
- Translators have cleaned Word files like this for a long time. Dave Turner's
  CodeZapper macros came first for many, and TransTools' Document Cleaner later.
  Both run in Word.
- "Some CAT tools also have a setting for reducing tags in Word files, aimed mainly
  at files converted from PDF by OCR" (Michael's wording: keep it general, name no
  tools). On the Trados page it's fine to point
  to Trados's own Word setting, "Skip advanced font formatting (tracking,
  kerning, etc.)". Background for us only: CafeTran has an "Ms Word OCR" filter
  (from a ProZ thread), and memoQ once had a DOCX import option to ignore minor
  formatting changes (2010).
- SuperCleaner does it as the file goes in, and checks the result against the
  original.

## Where you find it *(planned)*

- **Supervertaler for Trados:** a setting, **off by default**. When it is on,
  every Word file (.docx) you add to a project is cleaned on the way in. There's
  nothing to click per file. Trados stores and translates the cleaned version,
  and the translated file you deliver is built from it. Your original file on
  disk is never changed.
- **Supervertaler for memoQ:** in the Supervertaler for memoQ editor, which runs
  without memoQ. Pick the Word file(s), clean them, check the result in Word if
  you like, then import the cleaned copy into memoQ. The cleaned copy is saved
  next to the original as `<name> (cleaned).docx`.
- **The SuperCleaner settings page** *(planned)*, in both plugins:
  - every option has its own tick box;
  - each has a short explanation (a tooltip or info box) saying what it does,
    when to use it, and whether it changes how the document looks;
  - the invisible clean-up is on by default, and every OCR option is off.

  Trados and memoQ show the same names and wording. Write the help pages' option
  descriptions from those same texts, so the app and the docs never disagree.

## What it changes *(planned)*

Two levels:

1. **Invisible clean-up (always on).** Only changes that cannot alter how the
   document looks or prints. Mainly it joins pieces of text whose formatting is
   already identical, which Word often stores as separate pieces. It also removes
   Word's internal bookkeeping (editing-session IDs, spelling-check markers).
   **Don't promise Trados users fewer tags from this level** (measured
   2026-10-28): Trados already ignores exactly these things, so on its own it
   changes nothing there. memoQ is not measured yet. Hidden text is left as it
   is.
2. **OCR clean-up (each option off unless you tick it).** For documents converted
   from PDF, where the formatting is junk anyway. These options do change the
   formatting, slightly and on purpose:
   - reset character spacing, scaling, kerning and position;
   - remove text and paragraph shading;
   - remove text highlighting;
   - change black text to "automatic" (skipped where the text sits on a dark
     background, where automatic would turn it white);
   - remove unneeded bookmarks;
   - use one font, size or colour per paragraph when the differences are tiny;
   - turn Symbol/Wingdings characters into normal Unicode characters;
   - turn superscript 2 and 3 into ² and ³.

## Why it is safe *(the check is built and tested; the rest is planned)*

- **Your original is never touched.** SuperCleaner always works on a copy.
- **Every cleaned file is checked automatically before it is used.** The
  check confirms three things:
  - the text is identical, character for character;
  - every character has the same final formatting as before, apart from the OCR
    options you chose;
  - the same paragraphs, tables, images, footnotes, fields and links are all
    there.

  If anything else would change, the cleaned copy is thrown away, the original
  is used as it is, and you get a note saying which paragraph caused it.
- **A failure never blocks your work.** If cleaning fails for any reason, the
  file goes into Trados or memoQ exactly as it was.
- **You can look for yourself.**
  - Trados: the editor's Preview, or File → Save Target As, opened in Word.
  - memoQ: open the cleaned copy in Word before importing it.

## What you see afterwards *(planned)*

A short report per file, for example: "1,240 text pieces joined into 310;
45 bookmarks removed; 0 paragraphs left as they were". If paragraphs were left
alone, the report says why.

## Limits *(planned)*

- Word 2007+ files (.docx, .docm, .dotx, .dotm) only. In Trados, old .doc files
  are not cleaned: Trados converts them internally, past the point where
  SuperCleaner runs.
- Tracked changes: decide before release whether to accept them first or to leave
  such documents untouched.

## Facts established so far (for the "how it works" page)

- 2026-10-27: the Trados route works in Trados Studio 2022, 2024 and 2026. A
  prototype cleaned a file as it was added to a project, with no Supervertaler
  window open. Studio previewed it normally, the translated file was built from
  the cleaned copy, and it opened cleanly in Word.
- 2026-10-27: the safety check is built, and tested on all 9,381 real documents
  plus 20,407 deliberately damaged copies:
  - **Every planted change was caught**, down to a single character moved out
    of a bold word.
  - **Harmless rearrangements passed** in all but 12 files. Those 12 come from
    one program that writes malformed Word files; the check refuses them, so
    they would go into the CAT tool unchanged. Three genuinely corrupt files are
    refused too.
  - **Speed:** a typical document is checked in a few hundredths of a second.
    The largest (75 MB) takes under 4 seconds.

  Wording for the guide: "Before SuperCleaner hands a file to Trados or memoQ,
  it compares the cleaned file with your original, character by character. If
  anything looks different, it uses your original instead."
- 2026-10-28: the invisible clean-up is built and tested on the whole
  collection:
  - **8,551 of 8,576 ordinary files and all 763 tag-heavy files were
    cleaned.** The rest went through untouched because the check refused them.
  - **Word:** in 40 sampled files, every cleaned copy opened, with the same
    number of pages, words and characters as the original. Word's own document
    comparison found nothing that it doesn't also find between the original and
    an exact copy of itself.
  - **Trados:** the cleaned files give Trados the same text, context by
    context. They give the same tags too, because Trados already ignores what
    this level removes. Over 757 tag-heavy documents it read 278,113 tags
    before and 278,113 after. The tag savings in Trados will come from the OCR
    options.
  - **Lesson for the guide's "why it is safe":** the check now covers how a CAT
    tool reads the file, not only how Word shows it. Trados reads some details
    Word ignores: how a few characters are spelled inside field codes, and which
    abbreviation a drawing is marked with. Testing caught these, and they're
    covered.

  Wording for the guide: "SuperCleaner checks its work twice over: against
  your original, character by character, before the file is used; and, during
  development, by having Trados itself read thousands of real documents before
  and after cleaning to confirm it sees exactly the same text."
- The test collection: 9,381 distinct real Word files from 15 years of past jobs
  (11,614 before removing duplicates), 763 of them still full of tag-causing
  formatting. On top of that come fresh conversions of 40 PDFs and a TransTools
  comparison set of 20 files. The finished cleaner has to pass the safety check on
  all of them. Only counts are recorded, never document content.
