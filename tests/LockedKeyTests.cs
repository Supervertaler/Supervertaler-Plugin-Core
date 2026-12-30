using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

namespace Supervertaler.Core.Tests
{
    /// <summary>
    /// The locked key file, step 2 of docs/design/api-key-protection.md: every save
    /// goes to the locked file only; a read takes the locked file, else a plain
    /// file that has not been imported yet; the start-up import locks every key in
    /// a plain file, reads each one back, and only then deletes it. Mostly the ways
    /// it can go wrong - a key locked under another account, a damaged or
    /// half-written file of either kind, a file someone else holds or that cannot
    /// be deleted, products at different steps - because the rule is that none of
    /// them costs the user a key that worked, and none ends as an empty box or a
    /// blank or older key sent to a provider. Every test works in a temporary data
    /// root and a temporary locked file; the run as a whole checks the user's own
    /// are untouched.
    /// </summary>
    [Tests]
    internal static class LockedKeyTests
    {
        private const string K1 = "sk-ant-test-K1-PROJ-001";
        private const string K2 = "sk-ant-test-K2-PROJ-001";
        private const string Place = "AI Settings";

        // Design note §7, M1 and M2, for the Anthropic key; the en dashes spelt
        // out, so a source file read in the wrong encoding cannot pass.
        private const string M1 = "Your Anthropic key can't be read on this computer \u2013 it was saved under another Windows sign-in, "
                                + "or your Windows password was reset. Paste the key in again; nothing else is affected.";
        private const string M2 = "Can't use your Anthropic key \u2013 it can't be read on this computer (saved under another Windows sign-in, "
                                + "or your Windows password was reset). Paste it in again in AI Settings.";

        // Design note §7 as rewritten on 29 Dec 2026, every word spelt out here so
        // that a change of wording in core cannot pass unnoticed: the other
        // products mirror these sentences and are checked against core.
        private const string Advice1 = "If your data folder has ever been synced, shared or copied to another computer or a cloud service, "
                                     + "the old file may still exist there, so it is worth replacing that key at the provider.";
        private const string AdviceN = "If your data folder has ever been synced, shared or copied to another computer or a cloud service, "
                                     + "the old file may still exist there, so it is worth replacing those keys at the provider.";

        private static string M4Heading(int keys) =>
            keys == 1 ? "New: your API key is now stored more safely." : "New: your API keys are now stored more safely.";

        private static string M4Body(int keys, string replaced = "") =>
            (keys == 1
                ? "Until now it was also kept as readable text in your Supervertaler data folder. "
                  + "It is now kept only on this computer, encrypted and locked to your Windows sign-in. Your key was moved and the old file was removed. "
                : "Until now they were also kept as readable text in your Supervertaler data folder. "
                  + "They are now kept only on this computer, encrypted and locked to your Windows sign-in. Your " + keys + " keys were moved and the old file was removed. ")
            + "Nothing changes in how you work." + replaced;

        /// <summary>M4 as one string: heading, body (with the replaced-key sentence, if any), advice. The path is no longer in it.</summary>
        private static string M4(int keys, string plainPath, string replaced = "") =>
            M4Heading(keys) + " " + M4Body(keys, replaced) + " " + (keys == 1 ? Advice1 : AdviceN);

        private static string M5(string plainPath, string why) =>
            "Your API keys could not be moved to safer storage. They are still kept as readable text in " + plainPath
            + " and are still used from there, so nothing changes for now. Supervertaler tries again at its next start. Reason: " + why + ".";

        private static string M6(string setAside) =>
            "The file holding your locked API keys was damaged and has been set aside as " + setAside + ". Please paste your keys in again.";

        public static void RoundTrip_TheKeyAppearsNowhereOnDiskUnlocked()
        {
            using (var s = new KeyScene())
            {
                const string key = "sk-ant-test-RoundTrip-PROJ-001";
                Assert.True(ApiKeyStore.Set("claude", key), "saved");
                Assert.Equal(key, s.Unlocked("claude"), "the locked file holds it, locked");

                var raw = s.LockedBytes();
                Assert.True(IndexOf(raw, new UTF8Encoding(false).GetBytes(key)) < 0, "the key is not in the locked file as UTF-8");
                Assert.True(IndexOf(raw, Encoding.Unicode.GetBytes(key)) < 0, "nor as UTF-16");
                Assert.True(raw[0] == (byte)'{', "no byte-order mark");

                var blob = s.LockedEntries()["claude"];
                Assert.True(Regex.IsMatch(blob, "^[A-Za-z0-9+/]+={0,2}$"), "standard base64, no line breaks");
                Assert.True(blob.StartsWith("AQAAANCMnd8BFdERjHoAwE/Cl+sB", StringComparison.Ordinal), "a Windows DPAPI blob");
                Assert.True(s.LockedEntries().ContainsKey("_comment"), "the file says what it is");

                // Step 2: nothing else was written. No plain file, and the key's text
                // in no file anywhere under the data root.
                Assert.True(!File.Exists(s.PlainPath), "no plain key file");
                foreach (var file in Directory.GetFiles(s.Dir, "*", SearchOption.AllDirectories))
                    Assert.True(IndexOf(File.ReadAllBytes(file), new UTF8Encoding(false).GetBytes(key)) < 0, "the key is not in " + file);

                Assert.Equal(key, ApiKeyStore.Get("claude"), "read from the locked file");
                Assert.Equal(ApiKeyStatus.Present, ApiKeyStore.Status("claude"), "present");
                Assert.Equal(null, ApiKeyStore.MissingKeyMessage("claude", Place), "nothing to say");
                Assert.Equal(null, ApiKeyStore.UnreadableKeyNote("claude"), "no note");
                Assert.Equal(0, Directory.GetFiles(s.LockedDir, "*.tmp").Length, "no temporary file left");

                Assert.True(ApiKeyStore.Set("claude", ""), "removed");
                Assert.Equal(ApiKeyStatus.Absent, ApiKeyStore.Status("claude"), "gone");
                Assert.True(!s.LockedEntries().ContainsKey("claude"), "from the locked file");
            }
        }

        /// <summary>
        /// A key locked under another account, made for real: locked with an entropy
        /// value, so the contract's call without one is refused. Reported by name,
        /// kept through other saves and through an empty one, replaced by a new key.
        /// </summary>
        public static void UnreadableEntry_IsReportedKeptAndOnlyReplacedByANewKey()
        {
            using (var s = new KeyScene())
            {
                const string other = "sk-ant-test-Elsewhere-PROJ-001";
                var elsewhere = Locked.LockedElsewhere(other);
                s.WriteLocked(Locked.Json("claude", elsewhere, "openai", Locked.Lock("sk-test-O1")));
                var before = s.LockedBytes();

                Assert.Equal(ApiKeyStatus.Unreadable, ApiKeyStore.Status("claude"), "unreadable, not absent");
                Assert.Equal(null, ApiKeyStore.Get("claude"), "no key handed out");
                Assert.Equal(M2, ApiKeyStore.MissingKeyMessage("claude", Place), "M2 when an action needs it");
                Assert.Equal(M1, ApiKeyStore.UnreadableKeyNote("claude"), "M1 beside the key box");
                Assert.True(s.LoggedAny("claude key cannot be unlocked") && s.LoggedAny("Windows error 0x"), "the Windows error code is logged: " + s.Log());
                Assert.True(!s.LoggedAny(other), "no key in the log");
                Console.WriteLine("      logged: " + s.Log());
                Assert.True(KeyScene.Same(before, s.LockedBytes()), "reading changes nothing");

                Assert.True(ApiKeyStore.Set("openai", "sk-test-O2"), "another provider's key saved");
                Assert.Equal(elsewhere, s.LockedEntries()["claude"], "the unreadable entry kept through another save");

                Assert.True(ApiKeyStore.Set("claude", ""), "an empty save - a dialog's OK on the empty box - succeeds");
                Assert.Equal(elsewhere, s.LockedEntries()["claude"], "and keeps the unreadable entry");
                Assert.Equal(ApiKeyStatus.Unreadable, ApiKeyStore.Status("claude"), "still reported");

                Assert.True(ApiKeyStore.Set("claude", K2), "a new key saved");
                Assert.Equal(K2, s.Unlocked("claude"), "the new key replaced it");
                Assert.Equal(K2, ApiKeyStore.Get("claude"), "and reads");
                Assert.True(!File.Exists(s.PlainPath), "no plain file written along the way");
            }
        }

        /// <summary>A flipped byte, or a value that is not base64 at all: unreadable, never absent. A blank value is no key.</summary>
        public static void TamperedOrGarbledEntries_AreUnreadable()
        {
            using (var s = new KeyScene())
            {
                s.WriteLocked(Locked.Json("claude", Locked.Tampered(K1), "openai", "not base64 at all!", "gemini", ""));
                Assert.Equal(ApiKeyStatus.Unreadable, ApiKeyStore.Status("claude"), "a flipped byte");
                Assert.Equal(M2, ApiKeyStore.MissingKeyMessage("claude", Place), "M2 for it");
                Assert.True(s.LoggedAny("Windows error 0x"), "Windows' refusal logged: " + s.Log());
                Assert.Equal(ApiKeyStatus.Unreadable, ApiKeyStore.Status("openai"), "not base64");
                Assert.True(s.LoggedAny("openai key cannot be unlocked by this Windows account (not base64)"), "said so: " + s.Log());
                Assert.Equal(ApiKeyStatus.Absent, ApiKeyStore.Status("gemini"), "a blank value is no key");
                Console.WriteLine("      logged: " + s.Log());
                Assert.Equal("No API key set for Gemini. Add one in AI Settings.", ApiKeyStore.MissingKeyMessage("gemini", Place), "today's wording when there is none");
            }
        }

        /// <summary>
        /// Design note §8, test 3, for step 2: every combination of the plain file
        /// (absent, K1, K2, damaged, cut short after a whole key, empty) and the
        /// locked file (absent, K1, K2, unreadable entry, damaged). What a read
        /// yields before the import, what the import leaves in both files and
        /// reports, and what a read yields after. It is the mixed-version test and
        /// the crash test too: plain K2 with locked K1 is a step-1 save that died
        /// between its two writes, or a save by a product not yet updated; plain K1
        /// with locked K1 is an import killed before its delete; a damaged file of
        /// either kind is a half-written one. It asserts the key each state yields.
        /// </summary>
        public static void StateTable_Step2_EveryPlainAndLockedFile()
        {
            var plains = new[] { "absent", "K1", "K2", "damaged", "cutShort", "empty" };
            var lockeds = new[] { "absent", "K1", "K2", "unreadable", "damaged" };
            var deepl = Locked.Lock("deepl-test-D1");   // Sidekick's, which core must keep

            foreach (var p in plains)
                foreach (var l in lockeds)
                    using (var s = new KeyScene())
                    {
                        var where = "plain " + p + ", locked " + l;
                        switch (p)
                        {
                            case "K1": s.WritePlain(Locked.Json("claude", K1)); break;
                            case "K2": s.WritePlain(Locked.Json("claude", K2)); break;
                            case "damaged": s.WritePlain("{\n  \"claude\": \"" + K2.Substring(0, 12)); break;
                            case "cutShort": s.WritePlain("{\n  \"claude\": \"" + K2 + "\",\n  \"openai\": \"sk-te"); break;
                            case "empty": s.WritePlain(""); break;
                        }
                        switch (l)
                        {
                            case "K1": s.WriteLocked(Locked.Json("claude", Locked.Lock(K1), "deepl", deepl)); break;
                            case "K2": s.WriteLocked(Locked.Json("claude", Locked.Lock(K2), "deepl", deepl)); break;
                            case "unreadable": s.WriteLocked(Locked.Json("claude", Locked.LockedElsewhere(K1), "deepl", deepl)); break;
                            case "damaged":
                                var whole = new UTF8Encoding(false).GetBytes(Locked.Json("claude", Locked.Lock(K1), "deepl", deepl));
                                s.WriteLockedBytes(whole.Take(whole.Length / 2).ToArray());
                                break;
                        }

                        var plainKey = p == "K1" ? K1 : p == "K2" || p == "cutShort" ? K2 : null;
                        var lockedKey = l == "K1" ? K1 : l == "K2" ? K2 : null;
                        var lockedTrouble = l == "unreadable" || l == "damaged";

                        // Before the import: the locked file when it has a key this
                        // account can unlock, else the plain file.
                        var expected = lockedKey ?? plainKey;
                        var status = expected != null ? ApiKeyStatus.Present : lockedTrouble ? ApiKeyStatus.Unreadable : ApiKeyStatus.Absent;
                        Assert.Equal(expected, ApiKeyStore.Get("claude"), where + ": read");
                        Assert.Equal(status, ApiKeyStore.Status("claude"), where + ": status");
                        if (status == ApiKeyStatus.Unreadable)
                            Assert.True(ApiKeyStore.MissingKeyMessage("claude", Place).StartsWith("Can't use your Anthropic key \u2013", StringComparison.Ordinal),
                                where + ": says the key can't be used");

                        var plainBefore = s.PlainBytes();
                        var lockedBefore = s.LockedBytes();
                        var import = ApiKeyStore.ImportPlainFile();
                        var notValid = p == "damaged" || p == "cutShort";

                        Assert.Equal(plainKey == null ? 0 : 1, import.Imported, where + ": keys imported");
                        Assert.Equal(notValid, import.Failed, where + ": failed only when the plain file is not a valid key file");

                        if (notValid)
                        {
                            Assert.True(KeyScene.Same(plainBefore, s.PlainBytes()), where + ": a plain file that is not valid is left byte for byte");
                            Assert.True(import.Notice.StartsWith("Your API key file could not be read completely. The file " + s.PlainPath
                                    + " is not a valid API key file, so it has been left where it is. ", StringComparison.Ordinal),
                                where + ": and reported: " + import.Notice);
                            Assert.True(import.Notice.Contains(p == "cutShort"
                                    ? "The key found in it is now kept on this computer, encrypted and locked to your Windows sign-in. Check the file, then delete it."
                                    : "Correct it, or delete it if you no longer need it."), where + ": with what to do: " + import.Notice);
                            Assert.Equal(p == "cutShort", import.LinkUrl != null, where + ": the Help link only when a key was moved");
                        }
                        else
                        {
                            Assert.True(!File.Exists(s.PlainPath), where + ": no plain file afterwards");
                        }

                        if (plainKey == null)
                        {
                            Assert.True(KeyScene.Same(lockedBefore, s.LockedBytes()), where + ": the locked file exactly as it was");
                            Assert.Equal(0, s.SetAside().Length, where + ": nothing set aside");
                            if (!notValid) Assert.Equal(null, import.Notice, where + ": nothing to report");
                        }
                        else
                        {
                            Assert.Equal(plainKey, s.Unlocked("claude"), where + ": the plain key locked, replacing what was there");
                            if (lockedKey == plainKey)
                                Assert.True(KeyScene.Same(lockedBefore, s.LockedBytes()), where + ": already locked, so the locked file is not rewritten");

                            // Said exactly when a key that was saved here and readable
                            // gave way to a different one: not for the same key, not
                            // for an entry this account could not unlock.
                            const string replacedSaid = " It replaced the Anthropic key saved on this computer with the one from the file.";
                            var replaces = lockedKey != null && lockedKey != plainKey;
                            Assert.Equal(replaces, import.Notice.Contains(replacedSaid), where + ": a replaced saved key is named: " + import.Notice);
                            var said = notValid ? null : M4(1, s.PlainPath, replaces ? replacedSaid : "");
                            if (l == "damaged")
                            {
                                var aside = s.SetAside();
                                Assert.Equal(1, aside.Length, where + ": the damaged locked file set aside");
                                Assert.True(KeyScene.Same(lockedBefore, File.ReadAllBytes(aside[0])), where + ": byte for byte");
                                Assert.True(import.Notice.EndsWith(" " + M6(aside[0]), StringComparison.Ordinal), where + ": M6 to show: " + import.Notice);
                                if (said != null) said += " " + M6(aside[0]);
                            }
                            else
                            {
                                Assert.Equal(0, s.SetAside().Length, where + ": nothing set aside");
                                if (l != "absent")
                                    Assert.Equal(deepl, s.LockedEntries()["deepl"], where + ": another product's key kept");
                            }
                            if (said != null) Assert.Equal(said, import.Notice, where + ": M4 to show");
                        }

                        // After the import: what the plain file held, else what the
                        // locked file had.
                        var after = plainKey ?? lockedKey;
                        var statusAfter = after != null ? ApiKeyStatus.Present : lockedTrouble ? ApiKeyStatus.Unreadable : ApiKeyStatus.Absent;
                        Assert.Equal(after, ApiKeyStore.Get("claude"), where + ": read after the import");
                        Assert.Equal(statusAfter, ApiKeyStore.Status("claude"), where + ": status after the import");

                        // And a second start changes nothing more.
                        var lockedAfter = s.LockedBytes();
                        var again = ApiKeyStore.ImportPlainFile();
                        Assert.True(KeyScene.Same(lockedAfter, s.LockedBytes()), where + ": a second import leaves the locked file alone");
                        Assert.Equal(notValid, again.Failed, where + ": and reports the same");
                    }
        }

        /// <summary>
        /// Design note §8, test 4, for the import: it replaces the keys the plain
        /// file has and touches nothing else. A damaged, garbled, empty or keyless
        /// plain file leaves the locked file byte for byte.
        /// </summary>
        public static void TheImportNeverRemovesWhatThePlainFileLacks()
        {
            using (var s = new KeyScene())
            {
                var w = Locked.Lock("sk-test-W1");
                s.WriteLocked(Locked.Json("claude", Locked.Lock(K1), "openai", Locked.Lock("sk-test-O1"),
                    "deepl", Locked.Lock("deepl-test-D1"), "workbench:custom_openai:Acme server", w));
                var before = s.LockedBytes();

                foreach (var plain in new[] { "{\"claude\": \"sk-ant-te", "garbage <<<", "", "   \r\n", "{}", "{\n  \"_comment\": \"no keys\"\n}", "{\"claude\": \"\", \"openai\": null}" })
                {
                    s.WritePlain(plain);
                    var import = ApiKeyStore.ImportPlainFile();
                    Assert.Equal(0, import.Imported, "nothing imported from '" + plain + "'");
                    Assert.True(KeyScene.Same(before, s.LockedBytes()), "locked file untouched by '" + plain + "'");
                    var left = plain.StartsWith("{\"claude\": \"sk-ant-te") || plain.StartsWith("garbage");
                    Assert.Equal(left, File.Exists(s.PlainPath), "'" + plain + "': a file with nothing in it is removed, one that is not a key file is left");
                    Assert.Equal(left, import.Failed, "'" + plain + "': reported only when left");
                    if (File.Exists(s.PlainPath)) File.Delete(s.PlainPath);
                }

                // Something that is JSON but not a key file - a settings file put
                // there by mistake - is not the import's to delete.
                foreach (var plain in new[] { "[\"claude\"]", "{\"claude\": {\"key\": \"" + K2 + "\"}}", "{\"claude\": \"" + K2 + "\", \"retries\": 3}" })
                {
                    s.WritePlain(plain);
                    var bytes = s.PlainBytes();
                    var import = ApiKeyStore.ImportPlainFile();
                    Assert.True(import.Failed && KeyScene.Same(bytes, s.PlainBytes()), "'" + plain + "' is left as it is");
                    Assert.True(import.Notice.Contains("is not a valid API key file"), "and reported: " + import.Notice);
                    File.Delete(s.PlainPath);
                }
                Assert.Equal(K2, s.Unlocked("claude"), "the one key that could be made out in the last of them is locked: that only adds");
                s.WriteLockedBytes(before);

                s.WritePlain(Locked.Json("openai", "sk-test-O2"));
                var one = ApiKeyStore.ImportPlainFile();
                Assert.Equal(1, one.Imported, "one key imported");
                Assert.Equal(M4(1, s.PlainPath, " It replaced the OpenAI key saved on this computer with the one from the file."),
                    one.Notice, "M4, for one key, and the saved key it replaced");
                Assert.Equal(K1, s.Unlocked("claude"), "the key the plain file lacks is kept");
                Assert.Equal("sk-test-O2", s.Unlocked("openai"), "the key it has is replaced");
                Assert.Equal("deepl-test-D1", s.Unlocked("deepl"), "Sidekick's key kept");
                Assert.Equal(w, s.LockedEntries()["workbench:custom_openai:Acme server"], "Workbench's key kept, as it was");
            }
        }

        /// <summary>
        /// The company-key route and the hand-typed one (§5): a plain file put in
        /// the settings folder at any time is locked and removed at the next start,
        /// replacing the keys this computer had. Aliases, a byte-order mark and the
        /// spellings a person types are all taken; the notice is M4.
        /// </summary>
        public static void ACompanyKeyFile_OrAHandTypedOne_IsLockedAndRemoved()
        {
            using (var s = new KeyScene())
            {
                ApiKeyStore.Set("claude", K1);
                ApiKeyStore.Set("deepl", "deepl-test-D1");

                // As Notepad saves it: a byte-order mark, the provider's other name,
                // spaces round the key.
                Directory.CreateDirectory(Path.GetDirectoryName(s.PlainPath));
                File.WriteAllText(s.PlainPath, "{\r\n  \"Anthropic\": \"  " + K2 + " \",\r\n  \"openai\": \"sk-test-O1\"\r\n}\r\n", new UTF8Encoding(true));

                var import = ApiKeyStore.ImportPlainFile();
                Assert.True(!import.Failed, "imported: " + import.Notice);
                Assert.Equal(2, import.Imported, "both keys");
                Assert.Equal(M4(2, s.PlainPath, " It replaced the Anthropic key saved on this computer with the one from the file."),
                    import.Notice, "M4, and the saved key the company's file replaced");
                Assert.True(s.LoggedAny(import.Notice + " [file: " + s.PlainPath + "; keys moved: 2]"), "logged too, with the path and the count: " + s.Log());
                Assert.True(!s.LoggedAny(K2), "no key in the log");
                Assert.True(!File.Exists(s.PlainPath), "the plain file is deleted");
                Assert.Equal(0, Directory.GetFiles(Path.GetDirectoryName(s.PlainPath)).Length, "and nothing left beside it - no copy, no renamed file");

                Assert.Equal(K2, ApiKeyStore.Get("claude"), "the company's key replaced this computer's, trimmed");
                Assert.Equal(K2, s.Unlocked("claude"), "under the canonical id");
                Assert.Equal("sk-test-O1", ApiKeyStore.Get("openai"), "the new provider's key is there");
                Assert.Equal("deepl-test-D1", ApiKeyStore.Get("deepl"), "a key the file did not mention is kept");

                // Typed by hand with a slip - a comma after the last line. The key is
                // taken, but a file the import did not fully understand is not deleted.
                var slip = "{\n  \"claude\": \"" + K1 + "\",\n}";
                s.WritePlain(slip);
                var typed = ApiKeyStore.ImportPlainFile();
                Assert.Equal(1, typed.Imported, "the key is taken");
                Assert.Equal(K1, ApiKeyStore.Get("claude"), "and used");
                Assert.True(typed.Failed && File.ReadAllText(s.PlainPath) == slip, "the file is left as typed");
                Assert.Equal("Your API key file could not be read completely. The file " + s.PlainPath
                    + " is not a valid API key file, so it has been left where it is. "
                    + "The key found in it is now kept on this computer, encrypted and locked to your Windows sign-in. Check the file, then delete it."
                    + " It replaced the Anthropic key saved on this computer with the one from the file. " + Advice1, typed.Notice,
                    "and the user is told, also that it replaced the key saved just before");
            }
        }

        /// <summary>
        /// Design note §8, test 5: the locked file is held by someone else, so the
        /// import cannot write it. The plain file stays byte for byte, its keys are
        /// still read from it, the report is M5 - and the next start finishes.
        /// </summary>
        public static void AnImportThatCannotWriteTheLockedFile_LeavesThePlainFileAndItsKeys()
        {
            using (var s = new KeyScene())
            {
                s.WriteLocked(Locked.Json("deepl", Locked.Lock("deepl-test-D1")));
                s.WritePlain(Locked.Json("claude", K1, "openai", "sk-test-O1"));
                var plainBefore = s.PlainBytes();
                var lockedBefore = s.LockedBytes();

                using (new FileStream(s.LockedPath, FileMode.Open, FileAccess.Read, FileShare.None))
                {
                    var import = ApiKeyStore.ImportPlainFile();
                    Assert.True(import.Failed, "reported as failed");
                    Assert.Equal(0, import.Imported, "nothing counted as imported");
                    Assert.Equal(M5(s.PlainPath, "the locked key file could not be written"), import.Notice, "M5");
                    Assert.True(s.LoggedAny(import.Notice + " [file: " + s.PlainPath + "; keys moved: 0]"), "logged");
                    Assert.True(import.LinkUrl == null && import.LinkText == null, "no Help link: nothing was moved");
                    Assert.True(KeyScene.Same(plainBefore, s.PlainBytes()), "the plain file is left byte for byte");
                    Assert.Equal(K1, ApiKeyStore.Get("claude"), "its key is still read from it, even now");
                    Assert.Equal("sk-test-O1", LlmClient.ResolveApiKey("openai", null, Place, out var problem), "and reaches an action");
                    Assert.Equal(null, problem, "with nothing to complain of");

                    // A settings dialog's OK meanwhile: the save fails, visibly, and
                    // must not take the key out of the one file that still has it.
                    Assert.True(!ApiKeyStore.Set("claude", K1), "a save meanwhile is reported as not saved");
                    Assert.True(!ApiKeyStore.Set("claude", K2), "so is a changed key");
                    Assert.True(KeyScene.Same(plainBefore, s.PlainBytes()), "and the plain file still has every key");
                }
                Assert.True(KeyScene.Same(lockedBefore, s.LockedBytes()), "the locked file is as it was");
                Assert.True(!s.LoggedAny(K1), "no key in the log");

                var next = ApiKeyStore.ImportPlainFile();
                Assert.True(!next.Failed, "the next start goes through");
                Assert.Equal(M4(2, s.PlainPath), next.Notice, "M4");
                Assert.True(!File.Exists(s.PlainPath), "the plain file is gone");
                Assert.Equal(K1, s.Unlocked("claude"), "claude locked");
                Assert.Equal("sk-test-O1", s.Unlocked("openai"), "openai locked");
                Assert.Equal("deepl-test-D1", s.Unlocked("deepl"), "the other key kept");
            }
        }

        /// <summary>
        /// The check that stands between locking a key and deleting the plain file:
        /// every key must come back from the locked file on disk as it went in. Any
        /// other answer - an entry missing, another key, one this account cannot
        /// unlock, a damaged file, no file - is a reason, and a reason keeps the
        /// plain file. The reason never contains a key.
        /// </summary>
        public static void TheReadBackCheck_AcceptsOnlyTheSameKeyBack()
        {
            using (var s = new KeyScene())
            {
                var keys = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { { "claude", K1 }, { "openai", "sk-test-O1" } };

                Assert.Equal("the Anthropic key did not read back from the locked key file", ApiKeyStore.ReadBackProblem(keys), "no locked file at all");

                s.WriteLocked(Locked.Json("claude", Locked.Lock(K1), "openai", Locked.Lock("sk-test-O1"), "deepl", Locked.Lock("deepl-test-D1")));
                Assert.Equal(null, ApiKeyStore.ReadBackProblem(keys), "every key back as it went in");

                s.WriteLocked(Locked.Json("Claude", Locked.Lock(K1), "OPENAI", Locked.Lock("sk-test-O1")));
                Assert.Equal(null, ApiKeyStore.ReadBackProblem(keys), "ids spelt in another case are the same ids");

                s.WriteLocked(Locked.Json("claude", Locked.Lock(K1)));
                Assert.Equal("the OpenAI key did not read back from the locked key file", ApiKeyStore.ReadBackProblem(keys), "an entry missing");

                s.WriteLocked(Locked.Json("claude", Locked.Lock(K2), "openai", Locked.Lock("sk-test-O1")));
                Assert.Equal("the Anthropic key did not read back from the locked key file", ApiKeyStore.ReadBackProblem(keys), "another key");

                s.WriteLocked(Locked.Json("claude", Locked.Lock(K1 + " "), "openai", Locked.Lock("sk-test-O1")));
                Assert.True(ApiKeyStore.ReadBackProblem(keys) != null, "one character more is another key");

                s.WriteLocked(Locked.Json("claude", Locked.LockedElsewhere(K1), "openai", Locked.Lock("sk-test-O1")));
                Assert.True(ApiKeyStore.ReadBackProblem(keys) != null, "one this account cannot unlock");

                s.WriteLocked(Locked.Json("claude", Locked.Tampered(K1), "openai", Locked.Lock("sk-test-O1")));
                Assert.True(ApiKeyStore.ReadBackProblem(keys) != null, "one with a flipped byte");

                var whole = new UTF8Encoding(false).GetBytes(Locked.Json("claude", Locked.Lock(K1), "openai", Locked.Lock("sk-test-O1")));
                s.WriteLockedBytes(whole.Take(whole.Length - 10).ToArray());
                Assert.Equal("the locked key file could not be read back", ApiKeyStore.ReadBackProblem(keys), "a half-written file");

                Assert.True(!s.LoggedAny(K1) && !s.LoggedAny("sk-test-O1"), "no key in the log");
            }
        }

        /// <summary>
        /// The locked write succeeds, but what is then read back from the locked
        /// file is not what went in - here because the locked file's place changes
        /// between the two, as a redirected profile folder could. The import must
        /// not take the write's word for it: the plain file stays byte for byte,
        /// its key is still read, the report is M5 naming the key, and the next
        /// start finishes.
        /// </summary>
        public static void AnImportWhoseKeysDoNotReadBack_KeepsThePlainFile()
        {
            using (var s = new KeyScene())
            {
                var here = s.LockedPath;
                var elsewhere = Path.Combine(s.Dir, "moved", "api-keys.locked.json");
                var whole = new UTF8Encoding(false).GetBytes(Locked.Json("deepl", Locked.Lock("deepl-test-D1")));
                s.WriteLockedBytes(whole.Take(whole.Length - 10).ToArray());   // damaged, so core logs before it writes
                s.WritePlain(Locked.Json("claude", K1));
                var plainBefore = s.PlainBytes();

                // Core logs the set-aside just before it writes the locked file. From
                // that moment the locked file is somewhere else.
                var sceneLog = ApiKeyStore.Log;
                ApiKeyStore.Log = m =>
                {
                    sceneLog(m);
                    if (m.Contains("was damaged and has been set aside")) ApiKeyStore.RedirectLockedFile(elsewhere);
                };

                var import = ApiKeyStore.ImportPlainFile();
                ApiKeyStore.Log = sceneLog;
                Assert.Equal(elsewhere, ApiKeyStore.LockedFilePath, "the locked file did move during the import");
                Assert.Equal(K1, Locked.Unlock(here, "claude"), "and the write itself had gone through");

                Assert.True(import.Failed, "reported as failed");
                Assert.Equal(0, import.Imported, "nothing counted as imported");
                Assert.True(import.Notice.StartsWith(M5(s.PlainPath, "the Anthropic key did not read back from the locked key file"), StringComparison.Ordinal),
                    "M5, naming the key: " + import.Notice);
                Assert.True(KeyScene.Same(plainBefore, s.PlainBytes()), "the plain file is left byte for byte");
                Assert.Equal(K1, ApiKeyStore.Get("claude"), "and its key is still read from it");

                var next = ApiKeyStore.ImportPlainFile();
                Assert.True(!next.Failed && !File.Exists(s.PlainPath), "the next start locks it where the locked file now is, and removes the plain file");
                Assert.Equal(K1, Locked.Unlock(elsewhere, "claude"), "locked there");
                Assert.True(!s.LoggedAny(K1), "no key in the log");
            }
        }

        /// <summary>
        /// The delete fails - here a read-only file, as a company might hand one
        /// out. The keys are locked already, so nothing is lost: they read from the
        /// locked file, the file is reported, and the delete is tried again at the
        /// next start. Saves go on working past a file that cannot be changed,
        /// except one that the file would undo at the next start.
        /// </summary>
        public static void APlainFileThatCannotBeDeleted_IsReported_AndRetriedAtTheNextStart()
        {
            using (var s = new KeyScene())
            {
                s.WritePlain(Locked.Json("claude", K1, "openai", "sk-test-O1"));
                var plainBefore = s.PlainBytes();
                File.SetAttributes(s.PlainPath, FileAttributes.ReadOnly);
                try
                {
                    var import = ApiKeyStore.ImportPlainFile();
                    Assert.True(import.Failed, "reported: the file is still there");
                    Assert.Equal(2, import.Imported, "but both keys are locked");
                    Assert.Equal("The old API key file could not be removed.", import.Heading, "the heading");
                    Assert.Equal(2, import.Paragraphs.Count, "what happened, then the advice");
                    Assert.True(import.Paragraphs[0].StartsWith("Your 2 keys are now kept on this computer, encrypted and locked to your Windows sign-in, and are used from there. "
                            + "The old file, which holds them as readable text, could not be removed (", StringComparison.Ordinal)
                        && import.Paragraphs[0].EndsWith("): " + s.PlainPath + ". Supervertaler tries again at its next start; you can also delete the file yourself.", StringComparison.Ordinal),
                        "the user is told which file, and what happens next: " + import.Paragraphs[0]);
                    Assert.True(!import.Paragraphs[0].Contains(".)") && !import.Paragraphs[0].Contains(". )"), "Windows' reason sits in the sentence without its own full stop: " + import.Paragraphs[0]);
                    Assert.Equal(AdviceN, import.Paragraphs[1], "the keys were readable in that file, so the advice applies");
                    Assert.Equal(ApiKeyStore.KeysMovedHelpUrl, import.LinkUrl, "with the Help link");
                    Assert.True(KeyScene.Same(plainBefore, s.PlainBytes()), "the file is as it was");
                    Assert.Equal(K1, s.Unlocked("claude"), "claude locked");
                    Assert.Equal("sk-test-O1", s.Unlocked("openai"), "openai locked");
                    Assert.Equal(K1, ApiKeyStore.Get("claude"), "and read");

                    Assert.True(ApiKeyStore.Set("gemini", "AIza-test-G1"), "a key the file does not mention saves as usual");
                    Assert.True(ApiKeyStore.Set("claude", K1), "so does a dialog's OK with the same key");
                    Assert.True(!ApiKeyStore.Set("claude", K2), "a different key is refused: the next start would lock the file's key over it");
                    Assert.True(s.LoggedAny("claude key was not saved") && s.LoggedAny(s.PlainPath), "and the log says which file is in the way: " + s.Log());
                    Assert.Equal(K1, ApiKeyStore.Get("claude"), "the key that worked still does");
                    Assert.True(!ApiKeyStore.Set("claude", ""), "nor can it be removed while the file would bring it back");

                    var again = ApiKeyStore.ImportPlainFile();
                    Assert.True(again.Failed, "the next start tries again, and says so again");
                    Assert.True(KeyScene.Same(plainBefore, s.PlainBytes()), "still nothing lost");
                }
                finally
                {
                    File.SetAttributes(s.PlainPath, FileAttributes.Normal);
                }

                var last = ApiKeyStore.ImportPlainFile();
                Assert.True(!last.Failed && !File.Exists(s.PlainPath), "once it can be deleted, it is");
                Assert.Equal(K1, ApiKeyStore.Get("claude"), "claude still there");
                Assert.Equal("AIza-test-G1", ApiKeyStore.Get("gemini"), "and the key saved meanwhile");
                Assert.True(!s.LoggedAny(K1) && !s.LoggedAny(K2), "no key in the log");
            }
        }

        /// <summary>
        /// The plain file held by another program for longer than the import waits
        /// - a sync tool, a scanner. Nothing is imported, nothing is deleted, the
        /// report is M5, and the next start does it.
        /// </summary>
        public static void APlainFileHeldByAnotherProgram_IsLeftForTheNextStart()
        {
            using (var s = new KeyScene())
            {
                s.WriteLocked(Locked.Json("claude", Locked.Lock(K1)));
                s.WritePlain(Locked.Json("claude", K2));
                var lockedBefore = s.LockedBytes();

                using (new FileStream(s.PlainPath, FileMode.Open, FileAccess.Read, FileShare.None))
                {
                    var import = ApiKeyStore.ImportPlainFile();
                    Assert.True(import.Failed && import.Imported == 0, "nothing imported");
                    Assert.True(import.Notice.StartsWith(M5(s.PlainPath, "the file could not be opened: ").Replace(": .", ": "), StringComparison.Ordinal)
                        && import.Notice.EndsWith(".", StringComparison.Ordinal) && !import.Notice.EndsWith("..", StringComparison.Ordinal),
                        "M5, with why: " + import.Notice);
                    Assert.True(KeyScene.Same(lockedBefore, s.LockedBytes()), "the locked file untouched");
                    Assert.Equal(K1, ApiKeyStore.Get("claude"), "the locked key still reads");
                    Assert.True(!ApiKeyStore.Set("claude", "sk-ant-test-K3"), "a save of that key is refused: the held file may hold another");
                }
                Assert.True(File.Exists(s.PlainPath), "the plain file is still there");

                Assert.True(!ApiKeyStore.ImportPlainFile().Failed, "the next start imports it");
                Assert.Equal(K2, ApiKeyStore.Get("claude"), "and its key is the one used");
            }
        }

        /// <summary>
        /// A save while a plain file is still there - its import failed, or a
        /// product not yet updated wrote it. The key is locked and taken out of the
        /// plain file, so the next import cannot lock the older one over it; the
        /// plain file's other keys stay for the import. Nothing is ever added to it.
        /// </summary>
        public static void ASave_TakesItsKeyOutOfAPlainFileThatIsStillThere()
        {
            using (var s = new KeyScene())
            {
                s.WritePlain(Locked.Json("claude", K1, "openai", "sk-test-O1"));
                Assert.Equal(K1, ApiKeyStore.Get("claude"), "read from the plain file meanwhile");

                Assert.True(ApiKeyStore.Set("claude", K2), "saved");
                Assert.Equal(K2, s.Unlocked("claude"), "locked");
                Assert.Equal(K2, ApiKeyStore.Get("claude"), "read");
                var plain = ApiKeyStore.Load();
                Assert.True(!plain.ContainsKey("claude"), "the older key is out of the plain file");
                Assert.Equal("sk-test-O1", plain["openai"], "its other key is still there");
                Assert.True(!File.ReadAllText(s.PlainPath).Contains(K2), "the new key was not written to it");

                Assert.True(ApiKeyStore.Set("gemini", "AIza-test-G1"), "a key the plain file never had");
                Assert.True(!ApiKeyStore.Load().ContainsKey("gemini"), "is not added to it");

                Assert.True(ApiKeyStore.Set("openai", ""), "a key removed");
                Assert.Equal(ApiKeyStatus.Absent, ApiKeyStore.Status("openai"), "is gone from both, not read back from the plain file");

                var import = ApiKeyStore.ImportPlainFile();
                Assert.True(!import.Failed && import.Imported == 0 && import.Notice == null, "the keyless file that is left is removed without a word");
                Assert.True(!File.Exists(s.PlainPath), "gone");
                Assert.Equal(K2, ApiKeyStore.Get("claude"), "the saved key stands");
                Assert.Equal(0, Directory.GetFiles(Path.GetDirectoryName(s.PlainPath)).Length, "nothing left in the settings folder");
            }
        }

        // ─── Found by review, 29 Dec 2026 ────────────────────────────────────────

        /// <summary>A locked file cut short: core logs "damaged" when it reads it and "set aside" just before it rewrites it, which lets a test act in the middle of a read or a write.</summary>
        private static byte[] DamagedLockedFile()
        {
            var whole = new UTF8Encoding(false).GetBytes(Locked.Json("deepl", Locked.Lock("deepl-test-D1")));
            return whole.Take(whole.Length - 10).ToArray();
        }

        /// <summary>Runs <paramref name="act"/> once, at the first log line containing <paramref name="marker"/>, while <paramref name="work"/> runs.</summary>
        private static bool InTheMiddle(string marker, Action act, Action work)
        {
            var sceneLog = ApiKeyStore.Log;
            var done = false;
            ApiKeyStore.Log = m =>
            {
                sceneLog(m);
                if (done || !m.Contains(marker)) return;
                done = true;
                act();
            };
            try { work(); }
            finally { ApiKeyStore.Log = sceneLog; }
            return done;
        }

        /// <summary>A new file put under the plain file's name the way a sync tool or an editor does it: written beside it, renamed over it.</summary>
        private static void Deliver(string plainPath, string text) =>
            Assert.True(AtomicFile.Write(plainPath, new UTF8Encoding(false).GetBytes(text), true, null) == AtomicFile.Outcome.Written,
                "the test could rename a new file over the held one");

        /// <summary>
        /// The data folder is synced. A new api-keys.json renamed over the old one
        /// between the import's read and its delete was never read, so it must not
        /// be the file that is deleted: it is still there, whole, and the next
        /// start locks its keys.
        /// </summary>
        public static void AFileDeliveredDuringTheImport_IsNotDeletedUnread()
        {
            using (var s = new KeyScene())
            {
                s.WriteLockedBytes(DamagedLockedFile());
                s.WritePlain(Locked.Json("claude", K1));
                var delivered = Locked.Json("claude", K2, "openai", "sk-test-O1");

                PlainKeyImport import = null;
                Assert.True(InTheMiddle("was damaged and has been set aside",
                    () => Deliver(s.PlainPath, delivered),
                    () => import = ApiKeyStore.ImportPlainFile()), "a new file arrived between the read and the delete");

                Assert.True(File.Exists(s.PlainPath), "the file that arrived is still there: " + import.Notice);
                Assert.Equal(delivered, File.ReadAllText(s.PlainPath), "whole");
                Assert.True(!import.Failed, "the import of the file that was read went through: " + import.Notice);
                Assert.Equal(K1, s.Unlocked("claude"), "and that file's key is locked");
                Assert.True(s.LoggedAny("arrived while the previous one was being locked"), "the log says another one is waiting: " + s.Log());

                var next = ApiKeyStore.ImportPlainFile();
                Assert.True(!next.Failed && next.Imported == 2 && !File.Exists(s.PlainPath), "the next start locks the delivered file's keys and removes it");
                Assert.Equal(K2, ApiKeyStore.Get("claude"), "claude from the delivered file");
                Assert.Equal("sk-test-O1", ApiKeyStore.Get("openai"), "openai too");
                Assert.True(!s.LoggedAny(K1) && !s.LoggedAny(K2), "no key in the log");
            }
        }

        /// <summary>
        /// The same moment in a save: a new file renamed over the plain file while
        /// the save holds the old one. The save's rewrite of the old file's
        /// remaining keys must not land on the new file.
        /// </summary>
        public static void AFileDeliveredDuringASave_IsNotOverwritten()
        {
            using (var s = new KeyScene())
            {
                s.WriteLockedBytes(DamagedLockedFile());
                s.WritePlain(Locked.Json("claude", K1, "openai", "sk-test-O1"));
                var delivered = Locked.Json("gemini", "AIza-test-G1");

                var saved = false;
                Assert.True(InTheMiddle("was damaged and has been set aside",
                    () => Deliver(s.PlainPath, delivered),
                    () => saved = ApiKeyStore.Set("claude", K2)), "a new file arrived while the save held the old one");

                Assert.True(saved, "the save went through");
                Assert.Equal(K2, s.Unlocked("claude"), "the saved key is locked");
                Assert.Equal(delivered, File.ReadAllText(s.PlainPath), "the delivered file is exactly as it arrived");
                Assert.Equal(0, Directory.GetFiles(Path.GetDirectoryName(s.PlainPath), "*.tmp").Length, "and no temporary file is left beside it");
            }
        }

        /// <summary>
        /// A save that takes its key out of a plain file must not put another file
        /// of unlocked keys in the data folder, not even for a moment: the folder
        /// may be synced, and a process killed just then would leave it there.
        /// </summary>
        public static void ASave_NeverPutsAnotherFileInTheDataFolder()
        {
            using (var s = new KeyScene())
            {
                s.WritePlain(Locked.Json("claude", K1, "openai", "sk-test-O1"));
                var folder = Path.GetDirectoryName(s.PlainPath);
                var created = new List<string>();
                using (var watcher = new FileSystemWatcher(folder))
                {
                    watcher.Created += (o, e) => { lock (created) created.Add(e.Name); };
                    watcher.Renamed += (o, e) => { lock (created) created.Add(e.OldName + " -> " + e.Name); };
                    watcher.EnableRaisingEvents = true;

                    Assert.True(ApiKeyStore.Set("claude", K2), "saved");

                    // The watcher reports late; a file made now marks the end of what the save did.
                    File.WriteAllText(Path.Combine(folder, "marker.txt"), "");
                    var waited = Stopwatch.StartNew();
                    while (waited.ElapsedMilliseconds < 10000)
                    {
                        lock (created) if (created.Contains("marker.txt")) break;
                        System.Threading.Thread.Sleep(20);
                    }
                }
                lock (created)
                {
                    Assert.True(created.Contains("marker.txt"), "the watcher was watching");
                    Assert.Equal("marker.txt", string.Join(", ", created), "nothing else was created or renamed in the data folder");
                }

                var plain = ApiKeyStore.Load();
                Assert.True(!plain.ContainsKey("claude") && plain["openai"] == "sk-test-O1", "and the plain file was still changed: the saved key out, the other left");
                new JavaScriptSerializer().DeserializeObject(File.ReadAllText(s.PlainPath));   // throws unless it is still valid JSON
                Assert.True(!File.ReadAllText(s.PlainPath).EndsWith(" ", StringComparison.Ordinal), "cut to size, no padding left");
            }
        }

        /// <summary>
        /// Two names for one provider, two different keys. One of them would be
        /// lost if the file were deleted, and nobody can say which is meant: the
        /// file stays, the report names the provider and both spellings, and the
        /// rest of the file is locked as usual.
        /// </summary>
        public static void TwoSpellingsOfOneProvider_WithDifferentKeys_KeepTheFile()
        {
            using (var s = new KeyScene())
            {
                s.WritePlain(Locked.Json("anthropic", K1, "openai", "sk-test-O1", "claude", K2));
                var before = s.PlainBytes();

                var import = ApiKeyStore.ImportPlainFile();
                Assert.True(import.Failed, "reported");
                Assert.Equal("Your API key file holds two different keys for the same provider. "
                    + "The file " + s.PlainPath + " holds two different keys for Anthropic (written as \"anthropic\" and \"claude\"), "
                    + "so it has been left where it is and neither has been moved. Take out the one you do not use. "
                    + "The other key in it is now kept on this computer, encrypted and locked to your Windows sign-in. " + Advice1,
                    import.Notice, "naming the file, the provider and both spellings");
                Assert.Equal(ApiKeyStore.KeysMovedHelpUrl, import.LinkUrl, "one key was moved, so the Help link is there");
                Assert.True(KeyScene.Same(before, s.PlainBytes()), "the file is left byte for byte");
                Assert.Equal(1, import.Imported, "one key imported");
                Assert.Equal("sk-test-O1", s.Unlocked("openai"), "the key that is not in doubt is locked");
                Assert.True(s.Unlocked("claude") == null, "neither of the two is");
                Assert.Equal(K2, ApiKeyStore.Get("claude"), "the provider still has the key it had: read from the file, as before the import");
                Assert.True(!s.LoggedAny(K1) && !s.LoggedAny(K2), "no key in the log");

                s.WritePlain(Locked.Json("anthropic", K1, "openai", "sk-test-O1"));
                var fixedUp = ApiKeyStore.ImportPlainFile();
                Assert.True(!fixedUp.Failed && !File.Exists(s.PlainPath), "once the user has taken one out, the file is imported and removed");
                Assert.Equal(K1, ApiKeyStore.Get("claude"), "with the key that was kept");
            }

            using (var s = new KeyScene())
            {
                s.WritePlain(Locked.Json("OpenAI", "sk-test-O1", "openai", "sk-test-O2"));
                var import = ApiKeyStore.ImportPlainFile();
                Assert.True(import.Failed && import.Imported == 0 && File.Exists(s.PlainPath), "the same name in another case, two keys: kept");
                Assert.True(import.Notice.Contains("(written as \"OpenAI\" and \"openai\")") && !import.Notice.Contains("The other"),
                    "both spellings named, and no other keys claimed: " + import.Notice);
                Assert.True(import.Paragraphs.Count == 1 && import.LinkUrl == null, "nothing was moved: no advice, no link");
            }

            using (var s = new KeyScene())
            {
                s.WritePlain(Locked.Json("claude", "", "anthropic", " " + K1 + " ", "Claude", K1, "xai", "xai-test-X1", "grok", ""));
                var import = ApiKeyStore.ImportPlainFile();
                Assert.True(!import.Failed && import.Imported == 2 && !File.Exists(s.PlainPath),
                    "the same key twice, or a key and an empty box, is no clash: " + import.Notice);
                Assert.Equal(K1, ApiKeyStore.Get("claude"), "claude");
                Assert.Equal("xai-test-X1", ApiKeyStore.Get("grok"), "an empty box after a key does not blank it");
            }
        }

        /// <summary>
        /// A lookup reads the locked file, then the plain file. Another product's
        /// import can run entirely between the two: the locked file did not have
        /// the key yet, the plain file no longer has it. The lookup must look at
        /// the locked file again, not answer "no key" or "cannot be read".
        /// </summary>
        public static void ALookupOvertakenByAnImport_StillFindsTheKey()
        {
            using (var s = new KeyScene())
            {
                s.WriteLockedBytes(DamagedLockedFile());   // so core logs between its two reads
                s.WritePlain(Locked.Json("claude", K1));

                string got = null;
                Assert.True(InTheMiddle("is damaged (not valid JSON)",
                    () => Assert.True(!ApiKeyStore.ImportPlainFile().Failed, "the import in between went through"),
                    () => got = ApiKeyStore.Get("claude")), "an import ran between the lookup's two reads");

                Assert.True(!File.Exists(s.PlainPath), "the plain file was gone by the time the lookup came to it");
                Assert.Equal(K1, got, "and the lookup found the key where the import had put it");
            }
        }

        /// <summary>
        /// A plain file that is there but cannot be opened - a sync tool or a
        /// scanner holds it for longer than a lookup waits. Its keys cannot be
        /// read, which is not the same as there being none: the answer is
        /// "unreadable", naming the file, never "No API key set".
        /// </summary>
        public static void APlainFileThatCannotBeOpened_IsUnreadable_NotAbsent()
        {
            using (var s = new KeyScene())
            {
                s.WriteLocked(Locked.Json("openai", Locked.Lock("sk-test-O1")));
                s.WritePlain(Locked.Json("claude", K1));

                using (new FileStream(s.PlainPath, FileMode.Open, FileAccess.Read, FileShare.None))
                {
                    var status = ApiKeyStore.Lookup("claude", Place, out var key, out var problem);
                    Assert.Equal(ApiKeyStatus.Unreadable, status, "unreadable, not absent");
                    Assert.True(key == null, "no key handed out");
                    Assert.Equal("Can't use your Anthropic key \u2013 the API key file " + s.PlainPath
                        + " could not be read (another program has it open, or you have no permission to read it). Try again in a moment.",
                        problem, "the message names the file");
                    Assert.Equal("Your Anthropic key can't be read just now \u2013 the API key file " + s.PlainPath
                        + " could not be read (another program has it open, or you have no permission to read it).",
                        ApiKeyStore.UnreadableKeyNote("claude"), "and so does the note beside the key box");
                    Assert.Equal("sk-test-O1", ApiKeyStore.Get("openai"), "a key in the locked file is read all the same");
                }

                Assert.Equal(K1, ApiKeyStore.Get("claude"), "once the file is let go, its key reads");
                Assert.True(!s.LoggedAny(K1), "no key in the log");
            }

            using (var s = new KeyScene())
            {
                Assert.Equal(ApiKeyStatus.Absent, ApiKeyStore.Status("claude"), "with no plain file at all, no key is still simply no key");
            }
        }

        /// <summary>
        /// A plain file's key wins over one already locked (§5), also when the
        /// file is the older of the two - brought back by a sync tool or a restore.
        /// So the import says when it replaced a key that was saved and readable
        /// here with a different one, naming each provider and never a key. The
        /// same key again, a provider that had none, and a locked key this account
        /// could not unlock are not "replaced a saved key".
        /// </summary>
        public static void AnImportThatReplacesASavedKey_SaysWhichProviders()
        {
            const string one = " It replaced the Anthropic key saved on this computer with the one from the file.";

            using (var s = new KeyScene())   // a different value: said
            {
                s.WriteLocked(Locked.Json("claude", Locked.Lock(K1), "openai", Locked.Lock("sk-test-O1")));
                s.WritePlain(Locked.Json("claude", K2, "openai", "sk-test-O1", "gemini", "AIza-test-G1"));
                var import = ApiKeyStore.ImportPlainFile();
                Assert.Equal(M4(3, s.PlainPath, one), import.Notice, "M4, with which saved key was replaced - not the unchanged one, not the new one");
                Assert.Equal(M4Body(3, one), import.Paragraphs[0], "the sentence follows the body, before the advice");
                Assert.True(!import.Failed && import.Imported == 3, "the import itself is as before");
                Assert.Equal(K2, ApiKeyStore.Get("claude"), "the file's key won");
                Assert.True(!s.LoggedAny(K1) && !s.LoggedAny(K2), "no key in the log");
            }

            using (var s = new KeyScene())   // the same value: not said
            {
                s.WriteLocked(Locked.Json("claude", Locked.Lock(K1)));
                s.WritePlain(Locked.Json("claude", " " + K1 + " "));
                Assert.Equal(M4(1, s.PlainPath), ApiKeyStore.ImportPlainFile().Notice, "the same key again is not a replacement");
            }

            using (var s = new KeyScene())   // two providers: both named
            {
                s.WriteLocked(Locked.Json("openai", Locked.Lock("sk-test-O1"), "claude", Locked.Lock(K1), "deepl", Locked.Lock("deepl-test-D1")));
                s.WritePlain(Locked.Json("openai", "sk-test-O2", "anthropic", K2, "deepl", "deepl-test-D1"));
                Assert.Equal(M4(3, s.PlainPath, " It replaced the Anthropic and OpenAI keys saved on this computer with the ones from the file."),
                    ApiKeyStore.ImportPlainFile().Notice, "each replaced provider is named");
            }

            using (var s = new KeyScene())   // a locked key this account could not unlock: not said
            {
                s.WriteLocked(Locked.Json("claude", Locked.LockedElsewhere(K1)));
                s.WritePlain(Locked.Json("claude", K2));
                Assert.Equal(M4(1, s.PlainPath), ApiKeyStore.ImportPlainFile().Notice, "an unreadable entry was no key the user had here");
                Assert.Equal(K2, ApiKeyStore.Get("claude"), "it is replaced all the same");
            }

            using (var s = new KeyScene())   // the file cannot be removed: still said, once
            {
                s.WriteLocked(Locked.Json("claude", Locked.Lock(K1)));
                s.WritePlain(Locked.Json("claude", K2));
                File.SetAttributes(s.PlainPath, FileAttributes.ReadOnly);
                try
                {
                    var first = ApiKeyStore.ImportPlainFile();
                    Assert.True(first.Failed && first.Heading == "The old API key file could not be removed." && first.Paragraphs[0].EndsWith(one, StringComparison.Ordinal),
                        "said after the could-not-remove notice too: " + first.Notice);
                    Assert.True(!ApiKeyStore.ImportPlainFile().Notice.Contains("It replaced"), "and not again at the next start, when the key is already the file's");
                }
                finally { File.SetAttributes(s.PlainPath, FileAttributes.Normal); }
            }
        }

        /// <summary>
        /// "Is there a key to use" and "is it locked here" are two questions.
        /// <c>Status</c> answers the first, and says Present for a key that is so
        /// far only in a plain file - also after an import that failed and locked
        /// nothing. A product that cleared its own copy on that answer would leave
        /// the user with the plain file as the only place the key exists.
        /// <c>IsLocked</c> answers the second, and only that one may be used to
        /// decide to clear a copy.
        /// </summary>
        public static void IsLocked_IsTrueOnlyForAKeyLockedAndReadableHere()
        {
            using (var s = new KeyScene())
            {
                // An import that fails and locks nothing: the locked file's folder cannot be made.
                var realLocked = s.LockedPath;
                File.WriteAllText(Path.Combine(s.Dir, "in-the-way"), "");
                ApiKeyStore.RedirectLockedFile(Path.Combine(s.Dir, "in-the-way", "api-keys.locked.json"));
                s.WritePlain(Locked.Json("claude", K1));

                var import = ApiKeyStore.ImportPlainFile();
                Assert.True(import.Failed && import.Imported == 0 && File.Exists(s.PlainPath), "the import failed and the plain file is still there: " + import.Notice);
                Assert.Equal(ApiKeyStatus.Present, ApiKeyStore.Status("claude"), "the key is there to use, from the plain file");
                Assert.Equal(K1, ApiKeyStore.Get("claude"), "and is used");
                Assert.True(!ApiKeyStore.IsLocked("claude"), "but it is not locked: a product must keep its own copy");

                ApiKeyStore.RedirectLockedFile(realLocked);
                Assert.True(!ApiKeyStore.IsLocked("claude"), "nor before the import has run at all");
                Assert.True(!ApiKeyStore.ImportPlainFile().Failed, "the next start's import goes through");
                Assert.True(ApiKeyStore.IsLocked("claude"), "now it is locked and readable");
                Assert.True(ApiKeyStore.IsLocked("anthropic") && ApiKeyStore.IsLocked(" Claude "), "under any of the provider's names");
                Assert.True(!ApiKeyStore.IsLocked("openai") && !ApiKeyStore.IsLocked("") && !ApiKeyStore.IsLocked(null), "a provider with no key, or no provider, is not");
            }

            using (var s = new KeyScene())
            {
                var mine = ApiKeyStore.PrivateId("trados", "custom_openai", "Acme server");
                s.WriteLocked(Locked.Json("claude", Locked.LockedElsewhere(K1), "openai", Locked.Tampered("sk-test-O1"),
                    "gemini", Locked.Lock("AIza-test-G1"), "mistral", "", mine, Locked.Lock("acme-test-A1")));
                Assert.Equal(ApiKeyStatus.Unreadable, ApiKeyStore.Status("claude"), "a key locked under another sign-in is unreadable");
                Assert.True(!ApiKeyStore.IsLocked("claude"), "and not locked-and-readable: the product's own copy is the only one that works");
                Assert.True(!ApiKeyStore.IsLocked("openai"), "nor is a tampered entry");
                Assert.True(!ApiKeyStore.IsLocked("mistral"), "nor an empty one");
                Assert.True(ApiKeyStore.IsLocked("gemini"), "a readable one beside them is");
                Assert.True(ApiKeyStore.IsLocked(mine), "and so is a product's private id");

                // A readable plain key beside an unreadable locked one: usable, still not locked.
                s.WritePlain("{\n  \"claude\": \"" + K2 + "\",\n}");   // not valid JSON, so the import keeps the file
                Assert.Equal(ApiKeyStatus.Present, ApiKeyStore.Status("claude"), "present, from the plain file");
                Assert.True(!ApiKeyStore.IsLocked("claude"), "not locked until an import has locked it");
                ApiKeyStore.ImportPlainFile();
                Assert.True(File.Exists(s.PlainPath) && ApiKeyStore.IsLocked("claude"), "locked once the import has, whether or not the file could go");
            }

            using (var s = new KeyScene())
            {
                var whole = new UTF8Encoding(false).GetBytes(Locked.Json("claude", Locked.Lock(K1)));
                s.WriteLockedBytes(whole.Take(whole.Length - 10).ToArray());
                Assert.True(!ApiKeyStore.IsLocked("claude"), "a damaged locked file holds nothing a product can rely on");
                Assert.True(!s.LoggedAny(K1), "no key in the log");
            }
        }

        /// <summary>
        /// One authority for what a provider is called in a sentence about its key.
        /// Every product builds "Your Anthropic key could not be saved…" from this,
        /// so the names are spelt out here one by one, and checked against the name
        /// core's own notices use.
        /// </summary>
        public static void ProviderName_IsTheNameCoresOwnNoticesUse()
        {
            var names = new[]
            {
                "claude", "Anthropic", "openai", "OpenAI", "gemini", "Gemini", "grok", "xAI",
                "mistral", "Mistral", "deepseek", "DeepSeek", "openrouter", "OpenRouter",
                "custom_openai", "Custom OpenAI", "ollama", "Ollama",
                "deepl", "DeepL", "google", "Google Translate", "microsoft", "Microsoft Translator",
            };
            for (int i = 0; i < names.Length; i += 2)
            {
                Assert.Equal(names[i + 1], ApiKeyStore.ProviderName(names[i]), "the name for " + names[i]);
                Assert.Equal(names[i + 1], ApiKeyStore.ProviderName("  " + names[i].ToUpperInvariant() + " "), "in any case, with spaces round it");
                Assert.Equal("No API key set for " + names[i + 1] + ". Add one in " + Place + ".", ApiKeyStore.NoKeyMessage(names[i], Place),
                    "and it is the name core's own sentence uses for " + names[i]);
            }

            Assert.Equal("Anthropic", ApiKeyStore.ProviderName("anthropic"), "another name for Claude");
            Assert.Equal("xAI", ApiKeyStore.ProviderName("xai"), "another name for Grok");
            Assert.Equal("xAI", ApiKeyStore.ProviderName("X.AI"), "and another");
            Assert.Equal("Custom OpenAI", ApiKeyStore.ProviderName("custom"), "another name for the custom server");

            Assert.Equal("Acme server", ApiKeyStore.ProviderName(ApiKeyStore.PrivateId("trados", "custom_openai", "Acme server")), "a private id: the profile's own name, as typed");
            Assert.Equal("Acme: EU", ApiKeyStore.ProviderName("memoq:custom_openai:Acme: EU"), "also when that name has a colon in it");
            Assert.Equal("trados:odd", ApiKeyStore.ProviderName("trados:odd"), "a private id without a name: as it is");
            Assert.Equal("someservice", ApiKeyStore.ProviderName(" SomeService "), "an id core does not know: as it is stored, trimmed and in lower case");
            Assert.Equal("", ApiKeyStore.ProviderName(null), "nothing");
            Assert.Equal("", ApiKeyStore.ProviderName("  "), "blank");

            Assert.Equal("", ApiKeyStore.ProviderNames(null), "no providers");
            Assert.Equal("", ApiKeyStore.ProviderNames(new[] { "", null, " " }), "only blanks");
            Assert.Equal("Anthropic", ApiKeyStore.ProviderNames(new[] { "claude" }), "one");
            Assert.Equal("Anthropic and OpenAI", ApiKeyStore.ProviderNames(new[] { "openai", "claude" }), "two, alphabetical");
            Assert.Equal("Anthropic, Gemini and OpenAI", ApiKeyStore.ProviderNames(new[] { "openai", "gemini", "anthropic" }), "three");
            Assert.Equal("Anthropic, DeepL, Gemini and xAI", ApiKeyStore.ProviderNames(new List<string> { "xai", "DEEPL", "claude", "gemini" }), "four; upper and lower case sort together");
            Assert.Equal("Anthropic and OpenAI", ApiKeyStore.ProviderNames(new[] { "claude", "openai", "anthropic", "", "Claude" }), "a provider given under two names is named once, blanks left out");

            // The sentence that was already joining names still reads the same.
            using (var s = new KeyScene())
            {
                s.WriteLocked(Locked.Json("openai", Locked.Lock("sk-test-O1"), "claude", Locked.Lock(K1), "gemini", Locked.Lock("AIza-test-G1")));
                s.WritePlain(Locked.Json("openai", "sk-test-O2", "gemini", "AIza-test-G2", "anthropic", K2));
                Assert.True(ApiKeyStore.ImportPlainFile().Paragraphs[0].EndsWith(
                    " It replaced the " + ApiKeyStore.ProviderNames(new[] { "gemini", "openai", "claude" }) + " keys saved on this computer with the ones from the file.",
                    StringComparison.Ordinal), "the replaced-key sentence uses the same list");
            }
        }

        /// <summary>
        /// The import's notice, as approved on 29 Dec 2026: it says first that
        /// something new happened and what, then why a key might be worth replacing,
        /// with a link to the Help passage. A product gets the parts separately -
        /// heading, paragraphs, link words, link address - and the same words as one
        /// plain string, which has no link, no address, no file path and no "see
        /// Help". The path and the count are in the log.
        /// </summary>
        public static void TheImportNotice_ComesInParts_AndAsOnePlainString()
        {
            Assert.Equal("https://docs.supervertaler.com/api-keys#your-keys-were-moved", ApiKeyStore.KeysMovedHelpUrl, "the one address");
            Assert.Equal("Why, and how to do it", ApiKeyStore.KeysMovedHelpLinkText, "the link's words");
            Assert.Equal("locked to your Windows sign-in", ApiKeyStore.LockedToSignIn, "the only words about Windows");

            using (var s = new KeyScene())   // eight keys
            {
                s.WritePlain(Locked.Json("claude", K1, "openai", "sk-test-O1", "gemini", "AIza-test-G1", "grok", "xai-test-X1",
                    "mistral", "mistral-test-M1", "deepseek", "sk-test-DS1", "openrouter", "sk-or-test-R1", "deepl", "deepl-test-D1"));
                var import = ApiKeyStore.ImportPlainFile();
                Assert.True(!import.Failed && import.Imported == 8, "eight keys moved");
                Assert.Equal("New: your API keys are now stored more safely.", import.Heading, "the heading");
                Assert.Equal(2, import.Paragraphs.Count, "two paragraphs");
                Assert.Equal("Until now they were also kept as readable text in your Supervertaler data folder. "
                    + "They are now kept only on this computer, encrypted and locked to your Windows sign-in. "
                    + "Your 8 keys were moved and the old file was removed. Nothing changes in how you work.", import.Paragraphs[0], "what changed");
                Assert.Equal("If your data folder has ever been synced, shared or copied to another computer or a cloud service, "
                    + "the old file may still exist there, so it is worth replacing those keys at the provider.", import.Paragraphs[1], "why a key might be worth replacing");
                Assert.Equal("Why, and how to do it", import.LinkText, "the link's words");
                Assert.Equal(ApiKeyStore.KeysMovedHelpUrl, import.LinkUrl, "and where it goes");
                Assert.Equal(import.Heading + " " + import.Paragraphs[0] + " " + import.Paragraphs[1], import.Notice, "the plain string is the same words, a space between");
                Assert.True(!import.Notice.Contains("Help") && !import.Notice.Contains("http") && !import.Notice.Contains(s.PlainPath) && !import.Notice.Contains(s.Dir),
                    "with no \"see Help\", no address and no file path: " + import.Notice);
                Assert.True(s.LoggedAny(import.Notice + " [file: " + s.PlainPath + "; keys moved: 8]"), "the log keeps the path and the count: " + s.Log());
                foreach (var key in new[] { K1, "sk-test-O1", "AIza-test-G1", "xai-test-X1", "mistral-test-M1", "sk-test-DS1", "sk-or-test-R1", "deepl-test-D1" })
                    Assert.True(!s.LoggedAny(key) && !import.Notice.Contains(key), "no key in the notice or the log");
            }

            using (var s = new KeyScene())   // one key: singular throughout
            {
                s.WritePlain(Locked.Json("claude", K1));
                var import = ApiKeyStore.ImportPlainFile();
                Assert.Equal("New: your API key is now stored more safely.", import.Heading, "one key: the heading");
                Assert.Equal("Until now it was also kept as readable text in your Supervertaler data folder. "
                    + "It is now kept only on this computer, encrypted and locked to your Windows sign-in. "
                    + "Your key was moved and the old file was removed. Nothing changes in how you work.", import.Paragraphs[0], "one key: what changed");
                Assert.Equal("If your data folder has ever been synced, shared or copied to another computer or a cloud service, "
                    + "the old file may still exist there, so it is worth replacing that key at the provider.", import.Paragraphs[1], "one key: the advice");
                Assert.Equal(M4(1, s.PlainPath), import.Notice, "and as one string");
            }

            using (var s = new KeyScene())   // nothing to import: no notice, no parts
            {
                var import = ApiKeyStore.ImportPlainFile();
                Assert.True(import.Notice == null && import.Heading == null && import.LinkText == null && import.LinkUrl == null, "nothing to say");
                Assert.True(import.Paragraphs != null && import.Paragraphs.Count == 0, "and the paragraphs are empty, not null");
            }

            using (var s = new KeyScene())   // a damaged locked file set aside on the way: M6 is the last paragraph
            {
                s.WriteLockedBytes(DamagedLockedFile());
                s.WritePlain(Locked.Json("claude", K1));
                var import = ApiKeyStore.ImportPlainFile();
                Assert.Equal(3, import.Paragraphs.Count, "what changed, the advice, the damaged file");
                Assert.Equal(M6(s.SetAside()[0]), import.Paragraphs[2], "M6 last");
                Assert.Equal(M4(1, s.PlainPath) + " " + M6(s.SetAside()[0]), import.Notice, "and at the end of the plain string");
            }

            using (var s = new KeyScene())   // the import failed: a problem, no "New:", no link
            {
                s.WritePlain(Locked.Json("claude", K1));
                using (new FileStream(s.PlainPath, FileMode.Open, FileAccess.Read, FileShare.None))
                {
                    var import = ApiKeyStore.ImportPlainFile();
                    Assert.Equal("Your API keys could not be moved to safer storage.", import.Heading, "the heading says what went wrong");
                    Assert.Equal(1, import.Paragraphs.Count, "one paragraph");
                    Assert.True(import.Paragraphs[0].StartsWith("They are still kept as readable text in " + s.PlainPath + " and are still used from there, so nothing changes for now. "
                        + "Supervertaler tries again at its next start. Reason: the file could not be opened: ", StringComparison.Ordinal), "what it means, where the file is, and why: " + import.Paragraphs[0]);
                    Assert.True(import.LinkText == null && import.LinkUrl == null, "no link: no key was moved");
                }
            }
        }

        /// <summary>
        /// Where the Help link goes is said by the result, not guessed by each
        /// product: <c>LinkAfterParagraph</c> is the paragraph that advises
        /// replacing the keys. It is not always the last one, and there is not
        /// always a link.
        /// </summary>
        public static void TheHelpLink_SaysWhichParagraphItFollows()
        {
            void Check(PlainKeyImport import, int paragraphs, int linkAfter, string what)
            {
                Assert.Equal(paragraphs, import.Paragraphs.Count, what + ": paragraphs (" + import.Notice + ")");
                Assert.Equal(linkAfter, import.LinkAfterParagraph, what + ": the paragraph the link follows");
                Assert.Equal(linkAfter >= 0, import.LinkUrl != null && import.LinkText != null, what + ": a link exactly when it has a place");
                if (linkAfter >= 0)
                    Assert.True(import.Paragraphs[linkAfter] == Advice1 || import.Paragraphs[linkAfter] == AdviceN, what + ": and that paragraph is the advice");
            }

            using (var s = new KeyScene())
            {
                Check(ApiKeyStore.ImportPlainFile(), 0, -1, "nothing to import");

                s.WritePlain(Locked.Json("claude", K1, "openai", "sk-test-O1"));
                Check(ApiKeyStore.ImportPlainFile(), 2, 1, "keys moved");

                s.WritePlain(Locked.Json("claude", K2));
                Check(ApiKeyStore.ImportPlainFile(), 2, 1, "one key moved, one saved key replaced");

                s.WritePlain("");
                Check(ApiKeyStore.ImportPlainFile(), 0, -1, "a keyless file removed");
            }

            using (var s = new KeyScene())   // a damaged locked file set aside: its paragraph comes after the link's
            {
                s.WriteLockedBytes(DamagedLockedFile());
                s.WritePlain(Locked.Json("claude", K1));
                var import = ApiKeyStore.ImportPlainFile();
                Check(import, 3, 1, "keys moved, damaged locked file set aside");
                Assert.Equal(M6(s.SetAside()[0]), import.Paragraphs[2], "the last paragraph is the damaged file's, and the link is not under it");
            }

            using (var s = new KeyScene())   // a damaged locked file but no key to move: it is not touched, nothing to say
            {
                s.WriteLockedBytes(DamagedLockedFile());
                s.WritePlain("{}");
                Check(ApiKeyStore.ImportPlainFile(), 0, -1, "no key moved beside a damaged locked file");
                Assert.Equal(0, s.SetAside().Length, "and the damaged file is left for the next save to set aside");
            }

            using (var s = new KeyScene())   // the old file could not be removed
            {
                s.WritePlain(Locked.Json("claude", K1));
                File.SetAttributes(s.PlainPath, FileAttributes.ReadOnly);
                try { Check(ApiKeyStore.ImportPlainFile(), 2, 1, "moved, old file not removed"); }
                finally { File.SetAttributes(s.PlainPath, FileAttributes.Normal); }
            }

            using (var s = new KeyScene())   // not a valid key file, with and without a key in it
            {
                s.WritePlain("{\n  \"claude\": \"" + K1 + "\",\n}");
                Check(ApiKeyStore.ImportPlainFile(), 2, 1, "not valid, one key found");
                s.WritePlain("[1, 2]");
                Check(ApiKeyStore.ImportPlainFile(), 1, -1, "not valid, no key found");
            }

            using (var s = new KeyScene())   // two keys for one provider, with and without another key
            {
                s.WritePlain(Locked.Json("anthropic", K1, "claude", K2, "openai", "sk-test-O1"));
                Check(ApiKeyStore.ImportPlainFile(), 2, 1, "a clash, one other key moved");
                s.WritePlain(Locked.Json("anthropic", K1, "claude", K2));
                Check(ApiKeyStore.ImportPlainFile(), 1, -1, "a clash, nothing moved");
            }

            using (var s = new KeyScene())   // nothing could be moved
            {
                s.WritePlain(Locked.Json("claude", K1));
                using (new FileStream(s.PlainPath, FileMode.Open, FileAccess.Read, FileShare.None))
                    Check(ApiKeyStore.ImportPlainFile(), 1, -1, "the import failed");
            }
        }

        /// <summary>
        /// The start that moves the keys is rarely the moment the user is looking
        /// at a settings window, so the notice that they were moved - the one that
        /// says a key may be worth replacing - is kept beside the locked file until
        /// a product has shown it and said so. Kept without any key; one notice
        /// however many starts moved keys meanwhile; shown by whichever product
        /// gets to it first and by no other. A move that did not go through is not
        /// kept: every start finds and reports that again.
        /// </summary>
        public static void TheMovedNotice_IsKeptUntilAProductHasShownIt()
        {
            using (var s = new KeyScene())
            {
                var note = ApiKeyStore.MovedNoteFilePath;
                Assert.Equal(Path.Combine(s.LockedDir, "api-keys.moved.json"), note, "the note is beside the locked file, not in the data folder");
                Assert.True(ApiKeyStore.PendingMovedNotice() == null, "nothing moved, nothing to show");
                ApiKeyStore.MovedNoticeSeen();   // harmless when there is none

                s.WritePlain(Locked.Json("claude", K1, "openai", "sk-test-O1"));
                var import = ApiKeyStore.ImportPlainFile();
                Assert.True(!import.Failed && import.Imported == 2, "two keys moved");

                // A later start: nothing to import any more, and the import says nothing.
                Assert.True(ApiKeyStore.ImportPlainFile().Notice == null, "the next start's import has nothing to say");

                var pending = ApiKeyStore.PendingMovedNotice();
                Assert.True(pending != null, "but the notice is still there to be shown");
                Assert.Equal(import.Notice, pending.Notice, "the same words");
                Assert.Equal(M4(2, s.PlainPath), pending.Notice, "M4 for two keys");
                Assert.Equal(import.Heading, pending.Heading, "the same heading");
                Assert.True(pending.Paragraphs.SequenceEqual(import.Paragraphs), "the same paragraphs");
                Assert.True(pending.LinkText == ApiKeyStore.KeysMovedHelpLinkText && pending.LinkUrl == ApiKeyStore.KeysMovedHelpUrl && pending.LinkAfterParagraph == 1, "the same link, in the same place");
                Assert.True(!pending.Failed && pending.Imported == 2, "and the same count");

                Assert.Equal(pending.Notice, ApiKeyStore.PendingMovedNotice().Notice, "fetching it does not use it up");
                Assert.Equal(1, s.Log().Split('|').Count(l => l.Contains("New: your API keys")), "nor log it again: " + s.Log());

                var text = File.ReadAllText(note);
                Assert.True(text.Contains("\"claude\"") && text.Contains("\"openai\""), "the note names the providers: " + text);
                Assert.True(!text.Contains(K1) && !text.Contains("sk-test") && !text.Contains("sk-ant"), "and holds no key: " + text);
                Assert.Equal(0, Directory.GetFiles(Path.GetDirectoryName(s.PlainPath)).Length, "nothing about it is in the data folder");

                ApiKeyStore.MovedNoticeSeen();
                Assert.True(!File.Exists(note), "once a product says it was shown, the note is gone");
                Assert.True(ApiKeyStore.PendingMovedNotice() == null, "and no product is offered it again");
                ApiKeyStore.MovedNoticeSeen();
                Assert.True(!s.LoggedAny(K1), "no key in the log");
            }

            using (var s = new KeyScene())   // keys moved by two starts before anyone looked: one notice, one count
            {
                s.WritePlain(Locked.Json("claude", K1, "openai", "sk-test-O1"));
                ApiKeyStore.ImportPlainFile();
                s.WritePlain(Locked.Json("anthropic", K2, "gemini", "AIza-test-G1"));
                var second = ApiKeyStore.ImportPlainFile();
                Assert.Equal(M4(2, s.PlainPath, " It replaced the Anthropic key saved on this computer with the one from the file."), second.Notice, "the second start's own result is about its own file");

                var pending = ApiKeyStore.PendingMovedNotice();
                Assert.Equal(3, pending.Imported, "three providers in all, the one in both files counted once");
                Assert.Equal(M4(3, s.PlainPath, " It replaced the Anthropic key saved on this computer with the one from the file."), pending.Notice, "one notice for both, with the key that was replaced");
                ApiKeyStore.MovedNoticeSeen();
                Assert.True(ApiKeyStore.PendingMovedNotice() == null, "seen once, gone");
            }

            using (var s = new KeyScene())   // a damaged locked file set aside on the way is part of what is kept
            {
                s.WriteLockedBytes(DamagedLockedFile());
                s.WritePlain(Locked.Json("claude", K1));
                var import = ApiKeyStore.ImportPlainFile();
                var pending = ApiKeyStore.PendingMovedNotice();
                Assert.Equal(import.Notice, pending.Notice, "M4 and M6, as the import gave them");
                Assert.True(pending.Paragraphs.Count == 3 && pending.Paragraphs[2] == M6(s.SetAside()[0]) && pending.LinkAfterParagraph == 1, "M6 last, the link still under the advice");
            }

            using (var s = new KeyScene())   // what did not go through is not kept: the next start reports it again
            {
                s.WritePlain(Locked.Json("claude", K1));
                using (new FileStream(s.PlainPath, FileMode.Open, FileAccess.Read, FileShare.None))
                    Assert.True(ApiKeyStore.ImportPlainFile().Failed, "an import that failed");
                Assert.True(ApiKeyStore.PendingMovedNotice() == null && !File.Exists(ApiKeyStore.MovedNoteFilePath), "is not kept");

                s.WritePlain(Locked.Json("anthropic", K1, "claude", K2, "openai", "sk-test-O1"));
                var clash = ApiKeyStore.ImportPlainFile();
                Assert.True(clash.Failed && clash.Imported == 1, "a file left in place, one key moved");
                Assert.True(ApiKeyStore.PendingMovedNotice() == null, "is not kept either: it is reported at every start until the file is put right");

                s.WritePlain(Locked.Json("claude", K1, "openai", "sk-test-O1"));
                File.SetAttributes(s.PlainPath, FileAttributes.ReadOnly);
                try { Assert.True(ApiKeyStore.ImportPlainFile().Failed && ApiKeyStore.PendingMovedNotice() == null, "nor is a file that could not be removed"); }
                finally { File.SetAttributes(s.PlainPath, FileAttributes.Normal); }
                Assert.True(!ApiKeyStore.ImportPlainFile().Failed, "once it can be removed, the move is complete");
                Assert.Equal(M4(2, s.PlainPath), ApiKeyStore.PendingMovedNotice().Notice, "and then the notice is kept");
            }
        }

        /// <summary>
        /// The ways keeping the notice can go wrong. It cannot be written: this
        /// product can still show it in this session, and the log says so. It
        /// cannot be removed: it is shown once more. It is damaged: it is not
        /// shown, the log says so, and the next move writes a good one. None of
        /// these throws, and none stops the import.
        /// </summary>
        public static void TheMovedNotice_WhenItCannotBeKeptOrRemoved()
        {
            using (var s = new KeyScene())   // cannot be written: a folder is where the note should go
            {
                Directory.CreateDirectory(ApiKeyStore.MovedNoteFilePath);
                s.WritePlain(Locked.Json("claude", K1));
                var import = ApiKeyStore.ImportPlainFile();
                Assert.True(!import.Failed && import.Imported == 1 && !File.Exists(s.PlainPath), "the move itself went through");
                Assert.Equal(K1, ApiKeyStore.Get("claude"), "and the key works");
                Assert.True(s.LoggedAny("could not be kept for later") && s.LoggedAny("in this session only"), "the log says the notice is for this session only: " + s.Log());
                Assert.Equal(M4(1, s.PlainPath), ApiKeyStore.PendingMovedNotice()?.Notice, "this product can still show it");
                ApiKeyStore.MovedNoticeSeen();
                Assert.True(ApiKeyStore.PendingMovedNotice() == null, "and once shown it is gone");
                Assert.True(!s.LoggedAny(K1), "no key in the log");
            }

            using (var s = new KeyScene())   // cannot be removed: shown once more
            {
                s.WritePlain(Locked.Json("claude", K1));
                ApiKeyStore.ImportPlainFile();
                var note = ApiKeyStore.MovedNoteFilePath;
                File.SetAttributes(note, FileAttributes.ReadOnly);
                try
                {
                    ApiKeyStore.MovedNoticeSeen();
                    Assert.True(s.LoggedAny("api-keys.moved.json could not be removed") && s.LoggedAny("will be shown once more"), "the log says so: " + s.Log());
                    Assert.Equal(M4(1, s.PlainPath), ApiKeyStore.PendingMovedNotice()?.Notice, "the notice is offered once more");
                }
                finally { File.SetAttributes(note, FileAttributes.Normal); }
                ApiKeyStore.MovedNoticeSeen();
                Assert.True(ApiKeyStore.PendingMovedNotice() == null && !File.Exists(note), "and then it is gone");
            }

            using (var s = new KeyScene())   // damaged: not shown, logged, replaced by the next move
            {
                Directory.CreateDirectory(s.LockedDir);
                File.WriteAllText(ApiKeyStore.MovedNoteFilePath, "{ \"providers\": [\"clau");
                Assert.True(ApiKeyStore.PendingMovedNotice() == null, "a note that cannot be read is not shown");
                Assert.True(s.LoggedAny("api-keys.moved.json could not be read"), "and the log says so: " + s.Log());

                File.WriteAllText(ApiKeyStore.MovedNoteFilePath, "{ \"providers\": \"claude\", \"replaced\": 7 }");
                Assert.True(ApiKeyStore.PendingMovedNotice() == null, "nor one that names no providers");

                s.WritePlain(Locked.Json("openai", "sk-test-O1"));
                Assert.True(!ApiKeyStore.ImportPlainFile().Failed, "the next move goes through");
                Assert.Equal(M4(1, s.PlainPath), ApiKeyStore.PendingMovedNotice()?.Notice, "and writes a good note over it");
            }
        }

        /// <summary>
        /// Three products starting together: one moves the keys, and the notice is
        /// there once, with the one count - not lost because the product that
        /// moved them has closed, and not three times.
        /// </summary>
        public static void TheMovedNotice_ThreeProductsStartingAtOnce_OneNotice()
        {
            using (var s = new KeyScene())
            {
                var pairs = Enumerable.Range(0, 15).SelectMany(n => new[] { "p" + n, "sk-plain-" + n }).ToArray();
                s.WritePlain(Locked.Json(pairs));

                var go = Path.Combine(s.Dir, "go");
                var results = Program.RunChildren(3, i => $"--import-once \"{s.Dir}\" \"{go}\"", go);
                Assert.Equal(1, results.Count(x => x == "imported=15 failed=False"), "one product moved the keys: " + string.Join(" / ", results));

                // This process is a fourth product, opened later: it is the one that shows it.
                Assert.Equal(1, Directory.GetFiles(s.LockedDir, "api-keys.moved*").Length, "one note, no temporary file left");
                var pending = ApiKeyStore.PendingMovedNotice();
                Assert.True(pending != null && pending.Imported == 15, "the notice is waiting, with the one count");
                Assert.Equal(M4(15, s.PlainPath), pending.Notice, "M4 for fifteen keys");
                ApiKeyStore.MovedNoticeSeen();
                Assert.True(ApiKeyStore.PendingMovedNotice() == null && !File.Exists(ApiKeyStore.MovedNoteFilePath), "shown here, so shown nowhere else");
            }
        }

        /// <summary>
        /// The kept notice has to be true whoever shows it, so it says where the
        /// keys were kept as readable text: a product that clears its own copies
        /// names the place, from a closed list, and the note keeps the places.
        /// Every combination's words are spelt out here; the other products
        /// mirror them. The shared file alone is the wording approved on 29 Dec
        /// 2026, unchanged. A place that is on this computer only brings no advice
        /// to replace keys, and then there is no link.
        /// </summary>
        public static void TheMovedNotice_SaysWhereTheKeysWereKept()
        {
            const string locked = "They are now kept only on this computer, encrypted and locked to your Windows sign-in. ";
            const string nothing = "Nothing changes in how you work.";
            const string synced = " has ever been synced, shared or copied to another computer or a cloud service, ";
            const string dataFolder = "in your Supervertaler data folder";
            const string sidekick = "in Sidekick's own folder";
            const string memoQ = "in the settings of Supervertaler for memoQ on this computer";
            var three = new[] { "claude", "openai", "gemini" };

            // What one or more products report, then what any product is given to show.
            PlainKeyImport After(params object[] placeThenIds)
            {
                using (var s = new KeyScene())
                {
                    for (int i = 0; i < placeThenIds.Length; i += 2)
                        ApiKeyStore.RememberMovedFrom((KeyPlace)placeThenIds[i], (string[])placeThenIds[i + 1]);
                    var pending = ApiKeyStore.PendingMovedNotice();
                    if (pending != null)
                    {
                        Assert.Equal(pending.Imported == 1 ? "New: your API key is now stored more safely." : "New: your API keys are now stored more safely.",
                            pending.Heading, "the heading is the same wherever they were");
                        Assert.Equal(pending.Heading + " " + string.Join(" ", pending.Paragraphs), pending.Notice, "the plain string is the parts");
                        Assert.True(!pending.Failed, "not a failure");
                        var text = File.ReadAllText(ApiKeyStore.MovedNoteFilePath);
                        Assert.True(!text.Contains("sk-") && !text.Contains("Sidekick") && !text.Contains("memoQ"), "the note holds ids and place names, no key and no sentence: " + text);
                    }
                    return pending;
                }
            }

            void Check(PlainKeyImport pending, string where, string body, string advice)
            {
                Assert.Equal(body, pending.Paragraphs[0], where + ": what changed");
                Assert.Equal(advice == null ? 1 : 2, pending.Paragraphs.Count, where + ": paragraphs");
                if (advice != null) Assert.Equal(advice, pending.Paragraphs[1], where + ": the advice");
                Assert.Equal(advice == null ? -1 : 1, pending.LinkAfterParagraph, where + ": the link's place");
                Assert.Equal(advice != null, pending.LinkUrl == ApiKeyStore.KeysMovedHelpUrl && pending.LinkText == ApiKeyStore.KeysMovedHelpLinkText, where + ": a link exactly with the advice");
            }

            string Body(string places, int n) =>
                "Until now they were also kept as readable text " + places + ". " + locked + "Your " + n + " keys were moved and the old copies were removed. " + nothing;
            string Advice(string folder) =>
                "If " + folder + synced + "the old copies may still exist there, so it is worth replacing those keys at the provider.";

            // One place.
            Check(After(KeyPlace.SidekickFolder, three), "Sidekick only", Body(sidekick, 3), Advice("that folder"));
            Check(After(KeyPlace.DataFolderSettings, three), "a product's settings in the data folder", Body(dataFolder, 3), Advice("your data folder"));
            Check(After(KeyPlace.MemoQSettings, three), "memoQ only: on this computer, so no advice and no link", Body(memoQ, 3), null);
            Assert.Equal(M4(3, null), After(KeyPlace.SharedFile, three).Notice, "the shared file alone: the approved wording, to the letter");

            // Two places.
            Check(After(KeyPlace.SharedFile, three, KeyPlace.SidekickFolder, three), "shared file and Sidekick",
                Body(dataFolder + " and " + sidekick, 3), Advice("either folder"));
            Check(After(KeyPlace.DataFolderSettings, three, KeyPlace.SidekickFolder, three), "data folder settings and Sidekick",
                Body(dataFolder + " and " + sidekick, 3), Advice("either folder"));
            Check(After(KeyPlace.SharedFile, three, KeyPlace.DataFolderSettings, three), "shared file and a product's settings: one folder, named once",
                Body(dataFolder, 3), Advice("your data folder"));
            Check(After(KeyPlace.SharedFile, three, KeyPlace.MemoQSettings, three), "shared file and memoQ",
                Body(dataFolder + " and " + memoQ, 3), Advice("your data folder"));
            Check(After(KeyPlace.SidekickFolder, three, KeyPlace.MemoQSettings, three), "Sidekick and memoQ: the folder is named, \"that folder\" would not say which",
                Body(sidekick + " and " + memoQ, 3), Advice("Sidekick's own folder"));

            // Three and four, in whatever order they were reported.
            var all = Body(dataFolder + ", " + sidekick + " and " + memoQ, 3);
            Check(After(KeyPlace.MemoQSettings, three, KeyPlace.SidekickFolder, three, KeyPlace.DataFolderSettings, three), "three places", all, Advice("either folder"));
            Check(After(KeyPlace.MemoQSettings, three, KeyPlace.SidekickFolder, three, KeyPlace.SharedFile, three, KeyPlace.DataFolderSettings, three), "all four", all, Advice("either folder"));

            // One key: singular throughout.
            var one = After(KeyPlace.SidekickFolder, new[] { "claude" });
            Assert.Equal("New: your API key is now stored more safely.", one.Heading, "one key: the heading");
            Assert.Equal("Until now it was also kept as readable text in Sidekick's own folder. It is now kept only on this computer, encrypted and locked to your Windows sign-in. "
                + "Your key was moved and the old copy was removed. Nothing changes in how you work.", one.Paragraphs[0], "one key: what changed");
            Assert.Equal("If that folder" + synced + "the old copy may still exist there, so it is worth replacing that key at the provider.", one.Paragraphs[1], "one key: the advice");

            // Joining: each provider once, under any of its names; blanks and nothing ignored.
            var joined = After(KeyPlace.SidekickFolder, new[] { "anthropic", "openai", "", null }, KeyPlace.MemoQSettings, new[] { " Claude ", "gemini" }, KeyPlace.DataFolderSettings, new string[0]);
            Assert.Equal(3, joined.Imported, "three providers, the one named twice counted once");
            Check(joined, "joined, the empty report left out", Body(sidekick + " and " + memoQ, 3), Advice("Sidekick's own folder"));
            Assert.True(After(KeyPlace.SidekickFolder, new string[0]) == null && After(KeyPlace.SidekickFolder, null) == null, "no providers: nothing to tell");
        }

        /// <summary>
        /// A move by core's own import and a product's report of its own copies
        /// join into one notice; a note written before places were recorded still
        /// reads, as the shared file; a place this build has no words for is left
        /// out rather than guessed at.
        /// </summary>
        public static void TheMovedNotice_JoinsPlaces_AndReadsOlderNotes()
        {
            using (var s = new KeyScene())   // the import, then a product's own copies
            {
                s.WriteLocked(Locked.Json("claude", Locked.Lock(K1)));
                s.WritePlain(Locked.Json("claude", K2, "openai", "sk-test-O1"));
                Assert.True(!ApiKeyStore.ImportPlainFile().Failed, "the shared file is imported");
                ApiKeyStore.RememberMovedFrom(KeyPlace.SidekickFolder, new[] { "openai", "gemini" });

                var pending = ApiKeyStore.PendingMovedNotice();
                Assert.Equal(3, pending.Imported, "claude, openai, gemini");
                Assert.Equal("Until now they were also kept as readable text in your Supervertaler data folder and in Sidekick's own folder. "
                    + "They are now kept only on this computer, encrypted and locked to your Windows sign-in. Your 3 keys were moved and the old copies were removed. "
                    + "Nothing changes in how you work. It replaced the Anthropic key saved on this computer with the one from the file.",
                    pending.Paragraphs[0], "both places, and the replaced key still named");
                Assert.Equal("If either folder has ever been synced, shared or copied to another computer or a cloud service, "
                    + "the old copies may still exist there, so it is worth replacing those keys at the provider.", pending.Paragraphs[1], "the advice for both");

                var text = File.ReadAllText(ApiKeyStore.MovedNoteFilePath);
                Assert.True(text.Contains("\"places\":[\"sidekick\",\"shared\"]") || text.Contains("\"places\":[\"shared\",\"sidekick\"]"), "the note names the places: " + text);
                Assert.True(!text.Contains(K1) && !text.Contains(K2) && !text.Contains("sk-test"), "and no key");

                ApiKeyStore.MovedNoticeSeen();
                Assert.True(ApiKeyStore.PendingMovedNotice() == null, "seen once, gone - places and all");
                ApiKeyStore.RememberMovedFrom(KeyPlace.MemoQSettings, new[] { "deepl" });
                Assert.True(ApiKeyStore.PendingMovedNotice().Paragraphs[0].Contains("in the settings of Supervertaler for memoQ on this computer. ")
                    && !ApiKeyStore.PendingMovedNotice().Notice.Contains("Sidekick"), "a later move starts a new note, without the places already told");
            }

            using (var s = new KeyScene())   // a note from before places were recorded
            {
                Directory.CreateDirectory(s.LockedDir);
                File.WriteAllText(ApiKeyStore.MovedNoteFilePath, "{\"_comment\":\"old\",\"providers\":[\"claude\",\"openai\"],\"replaced\":[],\"damaged\":null}");
                Assert.Equal(M4(2, null), ApiKeyStore.PendingMovedNotice().Notice, "reads as the shared file");

                ApiKeyStore.RememberMovedFrom(KeyPlace.SidekickFolder, new[] { "gemini" });
                Assert.True(ApiKeyStore.PendingMovedNotice().Paragraphs[0].Contains("in your Supervertaler data folder and in Sidekick's own folder. "),
                    "and joined to, it keeps being about the shared file as well: " + ApiKeyStore.PendingMovedNotice().Paragraphs[0]);
            }

            using (var s = new KeyScene())   // places another build knows and this one does not
            {
                Directory.CreateDirectory(s.LockedDir);
                File.WriteAllText(ApiKeyStore.MovedNoteFilePath, "{\"providers\":[\"claude\",\"openai\"],\"places\":[\"somewhere-new\",\"SIDEKICK\"]}");
                Assert.True(ApiKeyStore.PendingMovedNotice().Paragraphs[0].StartsWith("Until now they were also kept as readable text in Sidekick's own folder. ", StringComparison.Ordinal),
                    "the place it knows is used, in any case, the other left out");

                File.WriteAllText(ApiKeyStore.MovedNoteFilePath, "{\"providers\":[\"claude\",\"openai\"],\"places\":[\"somewhere-new\"]}");
                Assert.Equal(M4(2, null), ApiKeyStore.PendingMovedNotice().Notice, "with none it knows, the shared file's words");
            }
        }

        /// <summary>
        /// Three products clearing their own copies at the same moment, thirty
        /// reports each: every provider and every place is in the one note, none
        /// lost to another product's write.
        /// </summary>
        public static void TheMovedNotice_ThreeProductsReportingAtOnce_LoseNothing()
        {
            using (var s = new KeyScene())
            {
                var go = Path.Combine(s.Dir, "go");
                var places = new[] { "SidekickFolder", "MemoQSettings", "DataFolderSettings" };
                var results = Program.RunChildren(3, i => $"--moved-from \"{s.Dir}\" \"{go}\" {places[i]} p{i}_", go);
                Assert.True(results.All(x => x == "done"), "every product finished: " + string.Join(" / ", results));

                var pending = ApiKeyStore.PendingMovedNotice();
                Assert.Equal(90, pending.Imported, "all ninety providers are in the one note");
                Assert.True(pending.Paragraphs[0].Contains("in your Supervertaler data folder, in Sidekick's own folder and in the settings of Supervertaler for memoQ on this computer. "),
                    "and all three places: " + pending.Paragraphs[0]);
                Assert.Equal(1, Directory.GetFiles(s.LockedDir, "api-keys.moved*").Length, "one note, no temporary file left");
                Assert.True(!File.Exists(s.LockedPath), "the locked key file, held only as the lock, was not left behind empty");
            }
        }

        /// <summary>
        /// Design note §8, test 6: a truncated locked file is damaged - every key in it
        /// unreadable, with a message naming the file - and at the next write it is
        /// set aside, byte for byte, never overwritten, and reported with M6.
        /// </summary>
        public static void AHalfWrittenLockedFile_IsSetAsideAtTheNextWrite()
        {
            using (var s = new KeyScene())
            {
                var whole = new UTF8Encoding(false).GetBytes(Locked.Json("claude", Locked.Lock(K1), "deepl", Locked.Lock("deepl-test-D1")));
                var truncated = whole.Take(whole.Length - 40).ToArray();
                s.WriteLockedBytes(truncated);

                Assert.Equal(ApiKeyStatus.Unreadable, ApiKeyStore.Status("claude"), "unreadable, not absent");
                Assert.Equal(ApiKeyStatus.Unreadable, ApiKeyStore.Status("openai"), "every key, even one never saved");
                Assert.Equal("Can't use your Anthropic key \u2013 the file holding your locked API keys is damaged: " + s.LockedPath
                    + ". Paste the key in again in AI Settings.", ApiKeyStore.MissingKeyMessage("claude", Place), "names the file");
                Assert.True(ApiKeyStore.UnreadableKeyNote("claude").Contains("damaged: " + s.LockedPath), "beside the box too");
                Assert.True(s.LoggedAny("is damaged"), "logged");
                Assert.Equal(0, s.SetAside().Length, "a read sets nothing aside");

                // An empty save has nothing to write, so nothing is set aside either.
                Assert.True(ApiKeyStore.Set("claude", ""), "an empty save");
                Assert.True(KeyScene.Same(truncated, s.LockedBytes()), "the damaged file left as it was");

                Assert.True(ApiKeyStore.Set("openai", "sk-test-O1"), "a key saved");
                var aside = s.SetAside();
                Assert.Equal(1, aside.Length, "set aside");
                Assert.True(Path.GetFileName(aside[0]).StartsWith("api-keys.locked.damaged-", StringComparison.Ordinal), "named as the design note says");
                Assert.True(KeyScene.Same(truncated, File.ReadAllBytes(aside[0])), "byte for byte");
                Assert.True(s.LoggedAny(M6(aside[0])), "M6 logged: " + s.Log());
                Assert.Equal("sk-test-O1", s.Unlocked("openai"), "the new file holds the new key");
                Assert.Equal(ApiKeyStatus.Absent, ApiKeyStore.Status("deepl"), "what only the damaged file held is no longer read");
            }
        }

        /// <summary>
        /// Design note §8, test 6, second half: a temporary file abandoned by a killed
        /// writer is swept at the next write once it is old enough to be nobody's; a
        /// young one is left; the real file is intact. Beside the plain file such a
        /// file holds plain keys, so the import sweeps there too.
        /// </summary>
        public static void AnAbandonedTemporaryFile_IsSwept_AndTheFileIsIntact()
        {
            using (var s = new KeyScene())
            {
                ApiKeyStore.Set("claude", K1);
                var old = s.LockedPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
                var young = s.LockedPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
                File.WriteAllText(old, "{\"claude\": \"half");
                File.WriteAllText(young, "{\"claude\": \"half");
                File.SetLastWriteTimeUtc(old, DateTime.UtcNow.AddMinutes(-10));

                Assert.Equal(K1, s.Unlocked("claude"), "the real file is intact beside them");
                Assert.True(ApiKeyStore.Set("openai", "sk-test-O1"), "next save");
                Assert.True(!File.Exists(old), "the abandoned one swept");
                Assert.True(File.Exists(young), "a young one left: it could be a write in progress");
                Assert.Equal(K1, s.Unlocked("claude"), "the key still there");
                Assert.Equal("sk-test-O1", s.Unlocked("openai"), "and the new one");

                // Left by a product that was killed while it still wrote the plain file.
                s.WritePlain(Locked.Json("gemini", "AIza-test-G1"));
                var oldPlain = s.PlainPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
                var youngPlain = s.PlainPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
                File.WriteAllText(oldPlain, Locked.Json("claude", K2));
                File.WriteAllText(youngPlain, Locked.Json("claude", K2));
                File.SetLastWriteTimeUtc(oldPlain, DateTime.UtcNow.AddMinutes(-10));

                Assert.True(!ApiKeyStore.ImportPlainFile().Failed, "the import");
                Assert.True(!File.Exists(oldPlain), "an abandoned plain temporary file is swept: it held a plain key");
                Assert.True(File.Exists(youngPlain), "a young one is left: an older product could be writing it");
                Assert.Equal(K1, ApiKeyStore.Get("claude"), "and a temporary file's key is never imported");
            }
        }

        /// <summary>
        /// Design note §8, test 7: entries core does not know - Sidekick's DeepL key,
        /// Workbench's profiles, written by another product's JSON writer with escapes
        /// - are still there after core rewrites the file, by a save or by an import,
        /// ids spelt as they were.
        /// </summary>
        public static void UnknownEntriesSurviveACoreRewrite()
        {
            using (var s = new KeyScene())
            {
                var d = Locked.Lock("deepl-test-D1");
                var w1 = Locked.Lock("sk-test-W1");
                var w2 = Locked.Lock("sk-test-W2");
                // As Python's json.dump writes it: non-ASCII escaped.
                s.WriteLocked("{\"_comment\": \"x\", \"_future\": \"y\", \"deepl\": \"" + d + "\", "
                    + "\"workbench:custom_openai:Acme server\": \"" + w1 + "\", "
                    + "\"Workbench:Custom_OpenAI:Acm\\u00e9 \\u00dcber\": \"" + w2 + "\"}");

                Assert.True(ApiKeyStore.Set("claude", K1), "core saves a key");
                s.WritePlain(Locked.Json("openai", "sk-test-O1"));
                Assert.True(!ApiKeyStore.ImportPlainFile().Failed, "and imports one");

                var entries = s.LockedEntries();
                Assert.Equal(d, entries["deepl"], "Sidekick's key kept");
                Assert.Equal(w1, entries["workbench:custom_openai:Acme server"], "a Workbench profile's key kept");
                Assert.Equal(w2, entries["Workbench:Custom_OpenAI:Acm\u00e9 \u00dcber"], "one with escapes, kept and spelt as it was");
                Assert.True(!entries.ContainsKey("_future"), "ids starting with _ are not keys");
                Assert.Equal(K1, s.Unlocked("claude"), "and core's own");
                Assert.Equal("sk-test-O1", s.Unlocked("openai"), "and the imported one");

                Assert.Equal("sk-test-W1", ApiKeyStore.Get("WORKBENCH:custom_openai:acme server"), "ids are case-insensitive");
            }
        }

        /// <summary>
        /// A product's own key - a named profile - goes in the locked file only, under
        /// an id with quotes and backslashes dropped from the name, and its messages
        /// name the profile.
        /// </summary>
        public static void PrivateIds_LiveInTheLockedFileOnly()
        {
            using (var s = new KeyScene())
            {
                var id = ApiKeyStore.PrivateId("trados", "custom_openai", "Acme \"EU\" server\\2");
                Assert.Equal("trados:custom_openai:Acme EU server2", id, "the id");

                Assert.True(ApiKeyStore.Set(id, "sk-test-acme"), "saved");
                Assert.True(!File.Exists(s.PlainPath), "no plain file");
                Assert.Equal("sk-test-acme", s.Unlocked(id), "in the locked file, spelt as given");
                Assert.Equal("sk-test-acme", ApiKeyStore.Get(id), "read back");

                s.WritePlain(Locked.Json("claude", K1));
                ApiKeyStore.ImportPlainFile();
                Assert.Equal("sk-test-acme", s.Unlocked(id), "the import leaves it alone");

                Assert.True(ApiKeyStore.Set(id, ""), "removed");
                Assert.True(!s.LockedEntries().ContainsKey(id), "gone");

                s.WriteLocked(Locked.Json(id, Locked.LockedElsewhere("sk-test-acme")));
                Assert.True(ApiKeyStore.MissingKeyMessage(id, Place).StartsWith("Can't use your Acme EU server2 key \u2013", StringComparison.Ordinal),
                    "the message names the profile: " + ApiKeyStore.MissingKeyMessage(id, Place));
            }
        }

        /// <summary>
        /// Design note §8, test 9: with the shared key unreadable, ResolveApiKey hands
        /// out no key at all - not a blank one, and not the plugin's own older copy -
        /// and says why with M2. And since step 2 it ends at the plugin's own keys:
        /// Workbench's plain settings file is no longer a place core looks.
        /// </summary>
        public static void NoBlankOrOlderKeyReachesAProvider()
        {
            using (var s = new KeyScene())
            {
                s.WriteLocked(Locked.Json("claude", Locked.LockedElsewhere(K2)));
                var local = new AiApiKeys { Claude = K1 };

                Assert.Equal(null, LlmClient.ResolveApiKey("claude", local, Place, out var problem), "no key");
                Assert.Equal(M2, problem, "M2 instead");
                Assert.Equal(null, LlmClient.ResolveApiKey("claude", local), "the old overload: null too, never blank, never the plugin's copy");

                // A plain file somebody has put there since is the newer key.
                s.WritePlain(Locked.Json("claude", K2));
                Assert.Equal(K2, LlmClient.ResolveApiKey("claude", local, Place, out problem), "a plain file not yet imported supplies it");
                Assert.Equal(null, problem, "nothing to say");
            }

            using (var s = new KeyScene())
            {
                // No shared key at all: the plugin's own copy, where there is one...
                Assert.Equal(K1, LlmClient.ResolveApiKey("claude", new AiApiKeys { Claude = K1 }, Place, out var problem), "the plugin's own key");
                Assert.Equal(null, problem, "nothing to say");

                // ...and otherwise nothing. Before step 2 this fell through to
                // Workbench's settings.json, found through the user's real config.json.
                Directory.CreateDirectory(Path.Combine(s.Dir, "workbench", "settings"));
                File.WriteAllText(Path.Combine(s.Dir, "workbench", "settings", "settings.json"), "{\"api_keys\": {\"openai\": \"sk-test-workbench\", \"claude\": \"" + K2 + "\"}}");
                File.WriteAllText(Path.Combine(s.Dir, "settings.json"), "{\"api_keys\": {\"claude\": \"" + K2 + "\"}}");
                Assert.Equal(null, LlmClient.ResolveApiKey("claude", new AiApiKeys(), Place, out problem), "no key anywhere core looks");
                Assert.Equal("No API key set for Anthropic. Add one in AI Settings.", problem, "and it says so");
                Assert.Equal(null, LlmClient.ResolveApiKey("openai", null, Place, out problem), "nor for another provider");
                Assert.Equal("No API key set for OpenAI. Add one in AI Settings.", problem, "said the same way");
            }
        }

        /// <summary>
        /// MigrateFrom moves a product's own copies into the locked file - never the
        /// plain one - and never past a key either file holds: that one is the
        /// newer, readable here or not.
        /// </summary>
        public static void MigrateFrom_LocksAProductsOwnKeys_AndNeverBringsBackAnOlderOne()
        {
            using (var s = new KeyScene())
            {
                s.WriteLocked(Locked.Json("claude", Locked.Lock(K2)));
                var local = new AiApiKeys { Claude = K1, OpenAi = " sk-test-O1 ", Gemini = "" };

                Assert.Equal(1, ApiKeyStore.MigrateFrom(local), "only the key the locked file lacks");
                Assert.True(!File.Exists(s.PlainPath), "nothing is written to a plain file");
                Assert.Equal(K2, ApiKeyStore.Get("claude"), "the newer key still reads");
                Assert.Equal("sk-test-O1", s.Unlocked("openai"), "the migrated one is locked, trimmed");
                Assert.Equal(ApiKeyStatus.Present, ApiKeyStore.Status("openai"), "and present, so the product may clear its copy");
                Assert.Equal(0, ApiKeyStore.MigrateFrom(local), "a second start adds nothing");
            }

            using (var s = new KeyScene())
            {
                // A plain file not yet imported holds the newer key too.
                s.WritePlain(Locked.Json("claude", K2));
                Assert.Equal(1, ApiKeyStore.MigrateFrom(new AiApiKeys { Claude = K1, Grok = "xai-test-X1" }), "not past a key the plain file holds");
                Assert.True(!s.LockedEntries().ContainsKey("claude"), "the older key is not locked");
                Assert.Equal("xai-test-X1", s.Unlocked("grok"), "the other one is");
                Assert.Equal(K2, ApiKeyStore.Get("claude"), "the plain file's key is the one read");
            }

            using (var s = new KeyScene())
            {
                s.WriteLocked(Locked.Json("claude", Locked.LockedElsewhere(K2)));
                Assert.Equal(0, ApiKeyStore.MigrateFrom(new AiApiKeys { Claude = K1 }), "not past a key this account cannot read");
                Assert.Equal(ApiKeyStatus.Unreadable, ApiKeyStore.Status("claude"), "which is reported instead");
            }

            using (var s = new KeyScene())
            {
                s.WriteLocked("{\"claude\": \"AQAA");
                var before = s.LockedBytes();
                Assert.Equal(0, ApiKeyStore.MigrateFrom(new AiApiKeys { Claude = K1, OpenAi = "sk-test-O1" }), "nothing past a damaged locked file");
                Assert.True(KeyScene.Same(before, s.LockedBytes()), "which is left as it is");
                Assert.True(!File.Exists(s.PlainPath), "and no plain file is created");
            }
        }

        /// <summary>
        /// The rows of the design note's §5 table that involve a product still at
        /// step 1, acted out on the same files: what it writes, and what a step-2
        /// product then reads and does.
        /// </summary>
        public static void MixedVersions_Step2BesideAProductStillAtStep1()
        {
            // "Step 1 saves after the import": it writes the plain file, then the
            // locked one. Step 2 reads the locked file and sees the new key; its
            // next start imports the plain file and deletes it again.
            using (var s = new KeyScene())
            {
                s.WriteLocked(Locked.Json("claude", Locked.Lock(K1), "openai", Locked.Lock("sk-test-O1")));
                s.WritePlain(Locked.Json("claude", K2));                                                         // step 1: plain...
                s.WriteLocked(Locked.Json("claude", Locked.Lock(K2), "openai", Locked.Lock("sk-test-O1")));      // ...then locked
                Assert.Equal(K2, ApiKeyStore.Get("claude"), "step 2 sees the key step 1 saved");
                Assert.Equal("sk-test-O1", ApiKeyStore.Get("openai"), "and the rest");
                Assert.True(!ApiKeyStore.ImportPlainFile().Failed && !File.Exists(s.PlainPath), "the next start removes the plain file again");
                Assert.Equal(K2, ApiKeyStore.Get("claude"), "with the key unchanged");
            }

            // A step-1 save that died between its two writes, or whose locked write
            // failed: plain K2, locked K1. Until the next start step 2 reads the
            // locked K1; the import then takes the plain file's K2.
            using (var s = new KeyScene())
            {
                s.WriteLocked(Locked.Json("claude", Locked.Lock(K1)));
                s.WritePlain(Locked.Json("claude", K2));
                Assert.Equal(K1, ApiKeyStore.Get("claude"), "the locked key, until the next start");
                ApiKeyStore.ImportPlainFile();
                Assert.Equal(K2, ApiKeyStore.Get("claude"), "then the one step 1 saved");
            }

            // "Step 2 saves while a step-1 product's plain file exists": the key is
            // locked and taken out of the plain file, so a step-1 product - which
            // reads the plain file first, else the locked one - follows.
            using (var s = new KeyScene())
            {
                s.WritePlain(Locked.Json("claude", K1, "openai", "sk-test-O1"));
                s.WriteLocked(Locked.Json("claude", Locked.Lock(K1), "openai", Locked.Lock("sk-test-O1")));
                Assert.True(ApiKeyStore.Set("claude", K2), "step 2 saves");
                var plain = ApiKeyStore.Load();
                Assert.Equal(K2, plain.TryGetValue("claude", out var theirs) ? theirs : s.Unlocked("claude"), "what a step-1 product reads for that key");
                Assert.Equal("sk-test-O1", plain["openai"], "and for the other");
            }

            // "Step 2 has imported, step 1 reads": nothing in the plain file, so it
            // reads the locked file, in the form step 1 already reads.
            using (var s = new KeyScene())
            {
                s.WritePlain(Locked.Json("claude", K1));
                ApiKeyStore.ImportPlainFile();
                Assert.Equal(0, ApiKeyStore.Load().Count, "the plain file has nothing");
                Assert.Equal(K1, s.Unlocked("claude"), "the locked file has the key, locked as step 1 expects");
            }
        }

        /// <summary>
        /// The locked file held by another process for longer than a writer waits: a
        /// read says it could not be opened (not "no key"), and neither a save nor a
        /// removal counts - the locked file decides, and no plain file is written
        /// in its place.
        /// </summary>
        public static void ALockedFileHeldByAnotherProcess()
        {
            using (var s = new KeyScene())
            {
                ApiKeyStore.Set("claude", K1);

                using (new FileStream(s.LockedPath, FileMode.Open, FileAccess.Read, FileShare.None))
                {
                    Assert.Equal(ApiKeyStatus.Unreadable, ApiKeyStore.Status("claude"), "unreadable while held, not absent");
                    Assert.Equal("Can't use your Anthropic key \u2013 the file holding your locked API keys could not be opened: "
                        + s.LockedPath + ". Try again in a moment.", ApiKeyStore.MissingKeyMessage("claude", Place), "says so");

                    Assert.True(!ApiKeyStore.Set("openai", "sk-test-O1"), "a save does not count");
                    Assert.True(!ApiKeyStore.Set("claude", ""), "nor a removal");
                    Assert.True(!File.Exists(s.PlainPath), "and nothing is written to a plain file instead");
                }

                Assert.Equal(K1, ApiKeyStore.Get("claude"), "the key is still there");
                Assert.Equal(ApiKeyStatus.Absent, ApiKeyStore.Status("openai"), "the save that failed left nothing behind");
                Assert.True(ApiKeyStore.Set("openai", "sk-test-O1"), "and goes through when tried again");
            }
        }

        /// <summary>
        /// Every product must lock and unlock exactly as the design note's contract
        /// says, or a key locked by one will not open in another. Here the contract's
        /// raw Windows call - no description, no entropy, as Sidekick and Workbench
        /// make it - against core, both ways, with a key that is not plain ASCII.
        /// </summary>
        public static void ContractMatchesTheRawWindowsCall()
        {
            using (var s = new KeyScene())
            {
                const string theirs = "sk-ant-test-Contract-Acm\u00e9-PROJ-001";
                var utf8 = new UTF8Encoding(false);
                s.WriteLocked(Locked.Json("claude", Convert.ToBase64String(RawDpapi(true, utf8.GetBytes(theirs)))));
                Assert.Equal(theirs, ApiKeyStore.Get("claude"), "core opens a key the raw call locked");

                const string ours = "sk-test-Contract-\u00dcber";
                Assert.True(ApiKeyStore.Set("openai", ours), "core locks one");
                var opened = RawDpapi(false, Convert.FromBase64String(s.LockedEntries()["openai"]));
                Assert.True(opened.SequenceEqual(utf8.GetBytes(ours)),
                    "the raw call opens it to exactly the key's UTF-8 bytes - no byte-order mark, no terminating zero (" + opened.Length + " bytes)");
            }
        }

        /// <summary>
        /// The design note guessed about a millisecond to unlock one key. Measured
        /// here and printed, with what step 2 costs: a start with no plain file (the
        /// everyday case), one whole lookup from a locked file of fifteen keys, an
        /// import of fifteen keys, and - a hundred times any real file - an import
        /// of 1,500, which must still be correct and quick.
        /// </summary>
        public static void Step2Costs_MeasuredAt15Keys_AndAt1500()
        {
            var blob = DpapiSecret.Protect("sk-ant-test-Timing-PROJ-001");
            DpapiSecret.TryUnprotect(blob, out _, out _);
            const int unlocks = 200;
            var clock = Stopwatch.StartNew();
            for (int i = 0; i < unlocks; i++)
                Assert.True(DpapiSecret.TryUnprotect(blob, out _, out _), "unlocked");
            var unlockMs = clock.Elapsed.TotalMilliseconds / unlocks;

            string[] Pairs(int n)
            {
                var pairs = new List<string>();
                for (int i = 0; i < n; i++) { pairs.Add(i == 0 ? "claude" : "provider" + i); pairs.Add("sk-test-" + i + "-" + new string('k', 100)); }
                return pairs.ToArray();
            }

            double lookupMs, importMs, nothingMs, bigMs;
            using (var s = new KeyScene())
            {
                s.WritePlain(Locked.Json(Pairs(15)));
                clock.Restart();
                var import = ApiKeyStore.ImportPlainFile();
                importMs = clock.Elapsed.TotalMilliseconds;
                Assert.True(!import.Failed && import.Imported == 15, "fifteen keys imported");

                const int starts = 50;
                clock.Restart();
                for (int i = 0; i < starts; i++)
                    Assert.True(ApiKeyStore.ImportPlainFile().Notice == null, "nothing to import");
                nothingMs = clock.Elapsed.TotalMilliseconds / starts;

                const int lookups = 100;
                clock.Restart();
                for (int i = 0; i < lookups; i++)
                    Assert.True(ApiKeyStore.Get("claude") != null, "read from the locked file");
                lookupMs = clock.Elapsed.TotalMilliseconds / lookups;
            }

            using (var s = new KeyScene())
            {
                const int many = 1500;
                var pairs = Pairs(many);
                s.WriteLocked(Locked.Json("deepl", Locked.Lock("deepl-test-D1")));
                s.WritePlain(Locked.Json(pairs));
                clock.Restart();
                var import = ApiKeyStore.ImportPlainFile();
                bigMs = clock.Elapsed.TotalMilliseconds;
                Assert.True(!import.Failed, "1,500 keys imported: " + import.Notice);
                Assert.Equal(many, import.Imported, "every one counted");
                Assert.True(!File.Exists(s.PlainPath), "and the plain file removed");

                var entries = s.LockedEntries();
                for (int i = 0; i < pairs.Length; i += 2)
                    Assert.True(entries.TryGetValue(pairs[i], out var locked) && DpapiSecret.TryUnprotect(locked, out var key, out _) && key == pairs[i + 1],
                        "key " + pairs[i] + " reads back");
                Assert.Equal("deepl-test-D1", s.Unlocked("deepl"), "the key that was there is kept");
                Assert.True(bigMs < 30000, "an import of 1,500 keys took " + bigMs + " ms");
            }

            Console.WriteLine($"      one unlock {unlockMs:F3} ms; one lookup from the locked file {lookupMs:F2} ms; a start with no plain file {nothingMs:F3} ms; "
                + $"an import of 15 keys {importMs:F1} ms; of 1,500 keys {bigMs:F0} ms");
            Assert.True(unlockMs < 20, "an unlock takes " + unlockMs + " ms");
        }

        /// <summary>
        /// The locked file is where the design note says, and no test reaches it: the
        /// run redirects it before anything else.
        /// </summary>
        public static void TheRealLockedFile_IsInAppData_AndNotTheOneTestsUse()
        {
            var expected = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Supervertaler", "api-keys.locked.json");
            Assert.Equal(expected, ApiKeyStore.DefaultLockedFilePath, "%APPDATA%\\Supervertaler\\api-keys.locked.json");
            Assert.True(!string.Equals(ApiKeyStore.LockedFilePath, expected, StringComparison.OrdinalIgnoreCase), "redirected for the run");
            Assert.Equal("Saved on this computer only, locked to your Windows sign-in.", ApiKeyStore.LockedKeyLine, "M3");
        }

        // ─── helpers ─────────────────────────────────────────────────────────────

        private static int IndexOf(byte[] haystack, byte[] needle)
        {
            for (int i = 0; i + needle.Length <= haystack.Length; i++)
            {
                int j = 0;
                while (j < needle.Length && haystack[i + j] == needle[j]) j++;
                if (j == needle.Length) return i;
            }
            return -1;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct DataBlob
        {
            public int Size;
            public IntPtr Data;
        }

        [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool CryptProtectData(ref DataBlob dataIn, string description, IntPtr entropy,
            IntPtr reserved, IntPtr prompt, int flags, ref DataBlob dataOut);

        [DllImport("crypt32.dll", SetLastError = true)]
        private static extern bool CryptUnprotectData(ref DataBlob dataIn, IntPtr description, IntPtr entropy,
            IntPtr reserved, IntPtr prompt, int flags, ref DataBlob dataOut);

        [DllImport("kernel32.dll")]
        private static extern IntPtr LocalFree(IntPtr memory);

        private const int CRYPTPROTECT_UI_FORBIDDEN = 0x1;

        /// <summary>The contract's call, made raw: no description, no entropy, never a prompt.</summary>
        private static byte[] RawDpapi(bool protect, byte[] input)
        {
            var pinned = GCHandle.Alloc(input, GCHandleType.Pinned);
            try
            {
                var dataIn = new DataBlob { Size = input.Length, Data = pinned.AddrOfPinnedObject() };
                var dataOut = new DataBlob();
                var ok = protect
                    ? CryptProtectData(ref dataIn, null, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, CRYPTPROTECT_UI_FORBIDDEN, ref dataOut)
                    : CryptUnprotectData(ref dataIn, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, CRYPTPROTECT_UI_FORBIDDEN, ref dataOut);
                if (!ok) throw new AssertFailed("the raw call failed: Windows error " + Marshal.GetLastWin32Error());
                try
                {
                    var output = new byte[dataOut.Size];
                    Marshal.Copy(dataOut.Data, output, 0, dataOut.Size);
                    return output;
                }
                finally { LocalFree(dataOut.Data); }
            }
            finally { pinned.Free(); }
        }
    }

    /// <summary>Reads and writes a locked key file the way another product would: strict JSON, then Windows.</summary>
    internal static class Locked
    {
        /// <summary>Every entry, id exactly as written. Throws if the file is not valid JSON.</summary>
        public static Dictionary<string, string> Entries(string path)
        {
            var map = new Dictionary<string, string>(StringComparer.Ordinal);
            var text = File.ReadAllText(path, Encoding.UTF8);
            foreach (var entry in (IDictionary<string, object>)new JavaScriptSerializer().DeserializeObject(text))
                map[entry.Key] = entry.Value as string;
            return map;
        }

        /// <summary>The key under <paramref name="id"/>, spelt exactly so, unlocked; null when absent or refused.</summary>
        public static string Unlock(string path, string id) =>
            File.Exists(path) && Entries(path).TryGetValue(id, out var blob) && DpapiSecret.TryUnprotect(blob, out var key, out _) ? key : null;

        public static string Lock(string key) => DpapiSecret.Protect(key);

        /// <summary>
        /// Locked with an entropy value, so the contract's call - which passes none -
        /// is refused: a key saved under another Windows account, made for real.
        /// </summary>
        public static string LockedElsewhere(string key) => Convert.ToBase64String(ProtectedData.Protect(
            new UTF8Encoding(false).GetBytes(key), new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 }, DataProtectionScope.CurrentUser));

        /// <summary>Locked properly, then one byte near the end - the signature - flipped.</summary>
        public static string Tampered(string key)
        {
            var blob = Convert.FromBase64String(Lock(key));
            blob[blob.Length - 30] ^= 0x5A;
            return Convert.ToBase64String(blob);
        }

        /// <summary>A key file as another product writes one: id, value, id, value...</summary>
        public static string Json(params string[] idValue)
        {
            var json = new JavaScriptSerializer();
            var sb = new StringBuilder("{\n  \"_comment\": \"written by a test\"");
            for (int i = 0; i < idValue.Length; i += 2)
                sb.Append(",\n  ").Append(json.Serialize(idValue[i])).Append(": ").Append(json.Serialize(idValue[i + 1]));
            return sb.Append("\n}\n").ToString();
        }
    }

    /// <summary>
    /// A temporary data root and locked key file standing in for the user's, and
    /// what core logged meanwhile. Puts all of it back when disposed.
    /// </summary>
    internal sealed class KeyScene : IDisposable
    {
        public readonly string Dir = Path.Combine(Path.GetTempPath(), "sv-locked-" + Guid.NewGuid().ToString("N"));
        private readonly List<string> _logged = new List<string>();
        private readonly string _previousLocked = ApiKeyStore.LockedFilePath;
        private readonly Action<string> _previousLog = ApiKeyStore.Log;

        public KeyScene()
        {
            Directory.CreateDirectory(Dir);
            SupervertalerPaths.Set(Dir);
            ApiKeyStore.RedirectLockedFile(Program.LockedPathFor(Dir));
            ApiKeyStore.Log = m => { lock (_logged) _logged.Add(m); };
        }

        public string PlainPath => ApiKeyStore.FilePath;
        public string LockedPath => ApiKeyStore.LockedFilePath;
        public string LockedDir => Path.GetDirectoryName(LockedPath);

        public void WritePlain(string text)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(PlainPath));
            File.WriteAllText(PlainPath, text, new UTF8Encoding(false));
        }

        public void WriteLocked(string text) => WriteLockedBytes(new UTF8Encoding(false).GetBytes(text));

        public void WriteLockedBytes(byte[] bytes)
        {
            Directory.CreateDirectory(LockedDir);
            File.WriteAllBytes(LockedPath, bytes);
        }

        public byte[] PlainBytes() => File.Exists(PlainPath) ? File.ReadAllBytes(PlainPath) : null;
        public byte[] LockedBytes() => File.Exists(LockedPath) ? File.ReadAllBytes(LockedPath) : null;
        public Dictionary<string, string> LockedEntries() => Locked.Entries(LockedPath);
        public string Unlocked(string id) => Locked.Unlock(LockedPath, id);

        public string[] SetAside() => Directory.Exists(LockedDir)
            ? Directory.GetFiles(LockedDir, "api-keys.locked.damaged-*.json")
            : new string[0];

        public bool LoggedAny(string text) { lock (_logged) return _logged.Any(l => l.Contains(text)); }
        public string Log() { lock (_logged) return string.Join(" | ", _logged); }

        public static bool Same(byte[] a, byte[] b) => a == null ? b == null : b != null && a.SequenceEqual(b);

        public void Dispose()
        {
            ApiKeyStore.Log = _previousLog;
            ApiKeyStore.RedirectLockedFile(_previousLocked);
            SupervertalerPaths.Reset();
            try { Directory.Delete(Dir, true); } catch { }
        }
    }
}
