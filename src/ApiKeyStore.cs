using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;

namespace Supervertaler.Core
{
    /// <summary>What a key lookup found (<see cref="ApiKeyStore.Status"/>).</summary>
    public enum ApiKeyStatus
    {
        /// <summary>No key is stored for this provider.</summary>
        Absent,

        /// <summary>A key this computer can use.</summary>
        Present,

        /// <summary>
        /// A key is stored, but this Windows account cannot unlock it: saved under
        /// another sign-in, a password reset, a damaged file. Say so with
        /// <see cref="ApiKeyStore.MissingKeyMessage"/> or
        /// <see cref="ApiKeyStore.UnreadableKeyNote"/>; never show it as an empty
        /// box, and never send a provider a blank key in its place.
        /// </summary>
        Unreadable,
    }

    /// <summary>
    /// A place where API keys were kept as readable text before they were locked.
    /// A closed list, because the notice that tells the user about it
    /// (<see cref="ApiKeyStore.PendingMovedNotice"/>) has fixed words for each:
    /// a product names the place, never describes it.
    /// </summary>
    public enum KeyPlace
    {
        /// <summary>The shared <c>api-keys.json</c> in the data folder. Core's own import; a product never passes this.</summary>
        SharedFile,

        /// <summary>
        /// A product's own settings file inside the data folder, which stays after
        /// its keys are taken out: Supervertaler for Trados, Workbench.
        /// </summary>
        DataFolderSettings,

        /// <summary>Sidekick's own folder, outside the data folder; it may be synced or copied like any folder.</summary>
        SidekickFolder,

        /// <summary>
        /// Supervertaler for memoQ's settings under <c>%LOCALAPPDATA%</c>: on this
        /// computer only, never synced, so no advice to replace keys follows from it.
        /// </summary>
        MemoQSettings,
    }

    /// <summary>What <see cref="ApiKeyStore.ImportPlainFile"/> did.</summary>
    public sealed class PlainKeyImport
    {
        /// <summary>
        /// Keys taken from the plain file: each one locked to this Windows account
        /// and read back from the locked file. Counted whether or not the plain
        /// file could then be removed.
        /// </summary>
        public int Imported { get; internal set; }

        /// <summary>
        /// The plain file is still there: a key could not be locked or did not read
        /// back, the file is not a valid key file, or it could not be deleted. No
        /// key was lost - a key the locked file lacks is still read from the plain
        /// file - and the next start tries again.
        /// </summary>
        public bool Failed { get; internal set; }

        /// <summary>
        /// What to tell the user, as one plain string for anything that can only
        /// show text: <see cref="Heading"/>, then <see cref="Paragraphs"/>, a space
        /// between each. No link, no web address, never part of a key. Null when
        /// there was nothing to import. Already logged, with the file's path and
        /// the number of keys.
        /// </summary>
        public string Notice { get; internal set; }

        /// <summary>
        /// The notice's first sentence, for a product that can show it in bold;
        /// null when there is no notice, or when it is only about a damaged locked
        /// file that was set aside.
        /// </summary>
        public string Heading { get; internal set; }

        /// <summary>
        /// The notice's paragraphs after the heading, in order. Empty, never null,
        /// when there is no notice.
        /// </summary>
        public IReadOnlyList<string> Paragraphs { get; internal set; } = new string[0];

        /// <summary>
        /// The words of the Help link to show after the paragraphs
        /// ("Why, and how to do it"); null when this notice has no link.
        /// </summary>
        public string LinkText { get; internal set; }

        /// <summary>Where that link goes (<see cref="ApiKeyStore.KeysMovedHelpUrl"/>); null when this notice has no link.</summary>
        public string LinkUrl { get; internal set; }

        /// <summary>
        /// Which of <see cref="Paragraphs"/> the link belongs to, counted from 0:
        /// show the link at the end of that paragraph, or directly under it. It is
        /// the paragraph that advises replacing the keys, which is not always the
        /// last one - a paragraph about a damaged locked file can follow it. -1
        /// when this notice has no link.
        /// </summary>
        public int LinkAfterParagraph { get; internal set; } = -1;
    }

    /// <summary>
    /// The API keys every Supervertaler product shares (Trados #108), as step 2 of
    /// docs/design/api-key-protection.md keeps them: locked to the Windows account,
    /// outside the data folder.
    ///
    /// <para><b>The locked file</b>, <see cref="LockedFilePath"/>: one entry per
    /// provider, each value locked by Windows to this Windows account (the contract
    /// every product keeps is on <see cref="DpapiSecret.Protect"/>), kept in the
    /// user's profile. A copy of it opens for no other account. Every save goes
    /// here and nowhere else.</para>
    ///
    /// <para><b>The plain file</b>, <c>&lt;data root&gt;\settings\api-keys.json</c>:
    /// keys in clear text, in a data folder that is synced, backed up and copied
    /// whole. Core no longer creates it or writes a key into it. It is only
    /// something to import: left by an earlier version, written by a product not
    /// yet updated, handed out by a company, or typed by hand.
    /// <see cref="ImportPlainFile"/>, at start-up, locks every key in it, reads each
    /// one back from the locked file, and only then deletes it.</para>
    ///
    /// <para><b>Step 2</b> (§5): a read takes the locked file's key when this
    /// account can unlock one, else the plain file's - so a key whose import has
    /// not happened yet, or failed, still works. A save holds the plain file (when
    /// there is one), locks the key, and then takes that key out of the plain file,
    /// so the next import cannot put an older one back. Always the plain file
    /// first, then the locked file: one order everywhere means no two products wait
    /// on each other.</para>
    ///
    /// <para><b>Three answers, not two</b> (<see cref="ApiKeyStatus"/>). A key this
    /// account cannot unlock is reported by name, with what to do. It is never shown
    /// as an empty box, never sent to a provider blank, never replaced by an older
    /// key from a fallback, and it stays in the file until a new key replaces it -
    /// some causes pass (a profile loaded oddly, a domain controller not yet
    /// reachable).</para>
    ///
    /// <para>Nothing is cached. A lookup reads the files and unlocks one key, about a
    /// millisecond, once per action or batch run - never per segment - and a cache
    /// would go stale when another product changes a key.</para>
    ///
    /// <para>Keys are stored under the plugin's provider ids (claude, openai, gemini,
    /// grok, mistral, deepseek, openrouter). Common aliases are accepted (anthropic,
    /// xai, custom), so a file written by hand in either vocabulary works. An id with
    /// a colon (<see cref="PrivateId"/>) is one product's own key and lives in the
    /// locked file only.</para>
    /// </summary>
    public static class ApiKeyStore
    {
        public static string FilePath
        {
            get
            {
                try { return Path.Combine(SupervertalerPaths.Root, "settings", "api-keys.json"); }
                catch { return null; }
            }
        }

        /// <summary>
        /// The locked file: <c>%APPDATA%\Supervertaler\api-keys.locked.json</c>, beside
        /// config.json, in the roaming part of the profile - where Windows keeps the
        /// key that unlocks it, so a roaming profile carries both. Null when Windows
        /// names no such folder; the locked file is then not used.
        /// </summary>
        public static string LockedFilePath => _lockedFileRedirect ?? DefaultLockedFilePath;

        internal static string DefaultLockedFilePath
        {
            get
            {
                try
                {
                    var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
                    return string.IsNullOrEmpty(appData) ? null : Path.Combine(appData, "Supervertaler", "api-keys.locked.json");
                }
                catch { return null; }
            }
        }

        private static volatile string _lockedFileRedirect;

        /// <summary>
        /// Points the locked file somewhere else, for tests; null puts it back.
        ///
        /// <para>Redirecting the data root (<see cref="SupervertalerPaths.Set"/>) does
        /// not move this file: it is in the profile, not the data folder. A test or
        /// harness that saves a key or runs <see cref="ImportPlainFile"/> must
        /// redirect both, or it writes the user's own locked file - and the import
        /// replaces entries there with the test's keys.</para>
        /// </summary>
        internal static void RedirectLockedFile(string path)
        {
            _lockedFileRedirect = path;
            lock (Gate) _movedUnsaved = null;   // belongs to the folder just left
        }

        /// <summary>
        /// Where core reports what the user is not shown: a key Windows would not
        /// unlock and its error code, a damaged locked file set aside, a locked write
        /// that failed. Never a key. Wire it to the product's log.
        /// </summary>
        public static Action<string> Log { get; set; }

        /// <summary>
        /// The Help passage on why the keys were moved and how to replace a key at
        /// a provider. The one place this address is written.
        /// </summary>
        public const string KeysMovedHelpUrl = "https://docs.supervertaler.com/api-keys#your-keys-were-moved";

        /// <summary>The words of the link to <see cref="KeysMovedHelpUrl"/>.</summary>
        public const string KeysMovedHelpLinkText = "Why, and how to do it";

        /// <summary>
        /// How the import's notices say where the keys now are. The only words in
        /// them that are about Windows: a product on another system says its own
        /// equivalent in their place and keeps the rest word for word.
        /// </summary>
        public const string LockedToSignIn = "locked to your Windows sign-in";

        /// <summary>The fixed line under a key box (design note §7, M3).</summary>
        public const string LockedKeyLine = "Saved on this computer only, locked to your Windows sign-in.";

        private const string LockedComment =
            "Supervertaler API keys, locked by Windows to this Windows account. They cannot be read on another computer or by another account. Change them in any product's settings.";

        private static readonly Dictionary<string, string> Aliases = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "anthropic", LlmModels.ProviderClaude },
            { "xai", LlmModels.ProviderGrok },
            { "x.ai", LlmModels.ProviderGrok },
            { "custom", LlmModels.ProviderCustomOpenAi },
        };

        private static readonly object Gate = new object();

        // A writer holds a key file exclusively for a few milliseconds; a second
        // reader or writer waits up to a second for it.
        private const int Retries = 20;
        private const int RetryMs = 50;

        public static string Canonical(string providerKey)
        {
            if (string.IsNullOrWhiteSpace(providerKey)) return providerKey;
            var k = providerKey.Trim().ToLowerInvariant();
            return Aliases.TryGetValue(k, out var c) ? c : k;
        }

        /// <summary>
        /// The id for one product's own key, such as a named OpenAI-compatible
        /// profile: <c>trados:custom_openai:Acme server</c>. Quotes and backslashes
        /// are dropped from the name, as every product does (§3). Such an id is kept
        /// in the locked file only, never in the shared plain file.
        /// </summary>
        public static string PrivateId(string product, string kind, string name)
            => product + ":" + kind + ":" + (name ?? "").Replace("\"", "").Replace("\\", "");

        private static bool IsPrivate(string id) => id != null && id.IndexOf(':') >= 0;

        /// <summary>The id as stored and looked up: a provider's canonical id, a private id as given.</summary>
        private static string Id(string providerKey) => IsPrivate(providerKey) ? providerKey : Canonical(providerKey);

        // ─── Reading ─────────────────────────────────────────────────────────────

        /// <summary>
        /// The key for a provider, or null when there is none this computer can use -
        /// absent or unreadable; <see cref="Status"/> tells which. Never throws.
        /// </summary>
        public static string Get(string providerKey)
        {
            var found = Find(providerKey);
            return found.Status == ApiKeyStatus.Present ? found.Key : null;
        }

        /// <summary>
        /// Present, absent or unreadable, by the step-2 read rule: whether there is
        /// a key to USE. Present does not mean locked - a key that so far exists
        /// only in a plain file that has not been imported, or whose import failed,
        /// is present too. To decide whether a product may clear its own copy of a
        /// key, ask <see cref="IsLocked"/>. Never throws.
        /// </summary>
        public static ApiKeyStatus Status(string providerKey) => Find(providerKey).Status;

        /// <summary>
        /// True only when the locked file on this computer holds a key for this
        /// provider (or private id) that this Windows account can unlock. False for
        /// a key that is only in a plain file, for an entry that cannot be unlocked,
        /// for a damaged or unavailable locked file, and for no key at all.
        ///
        /// <para>This is the one question a product asks before it clears its own
        /// copy of a key: clear it only when this is true. <see cref="Status"/> is
        /// not enough for that, because it also answers Present for a key read from
        /// a plain file - and after an import that failed, nothing is locked yet.
        /// Reads the locked file once; never throws.</para>
        /// </summary>
        public static bool IsLocked(string providerKey)
        {
            try
            {
                var id = Id(providerKey);
                if (string.IsNullOrWhiteSpace(id)) return false;
                var read = ReadLocked(LockedFilePath);
                return read.Why == Problem.None
                    && read.Map.TryGetValue(id, out var blob) && !string.IsNullOrWhiteSpace(blob)
                    && DpapiSecret.TryUnprotect(blob, out var key, out _) && !string.IsNullOrEmpty(key);
            }
            catch (Exception ex)
            {
                Say("API key check failed: " + ex.GetType().Name + ": " + ex.Message);
                return false;
            }
        }

        /// <summary>
        /// The sentence to show when an action needs a provider's key and has none to
        /// use (§7): M2 when one is stored but cannot be unlocked here, "No API key
        /// set ..." when there is none; null when the key is there.
        /// <paramref name="settingsPlace"/> is where the product's keys are entered:
        /// "AI Settings", "Supervertaler options".
        /// </summary>
        public static string MissingKeyMessage(string providerKey, string settingsPlace)
        {
            var found = Find(providerKey);
            return found.Status == ApiKeyStatus.Present ? null : WhenUsed(found, providerKey, settingsPlace);
        }

        /// <summary>
        /// The note beside a provider's key box when its key cannot be unlocked here
        /// (§7, M1); null when it can, or none is stored. The box itself stays empty,
        /// and the stored key is kept until a new one is pasted.
        /// </summary>
        public static string UnreadableKeyNote(string providerKey)
        {
            var found = Find(providerKey);
            if (found.Status != ApiKeyStatus.Unreadable) return null;
            var name = NameOf(Id(providerKey));
            switch (found.Why)
            {
                case Problem.FileDamaged:
                    return "Your " + name + " key can't be read – the file holding your locked API keys is damaged: "
                         + found.File + ". Paste the key in again; the damaged file will be set aside, not deleted.";
                case Problem.FileUnavailable:
                    return "Your " + name + " key can't be read just now – the file holding your locked API keys could not be opened: "
                         + found.File + ".";
                case Problem.PlainUnavailable:
                    return "Your " + name + " key can't be read just now – the API key file " + found.File
                         + " could not be read (another program has it open, or you have no permission to read it).";
                default:
                    return "Your " + name + " key can't be read on this computer – it was saved under another Windows sign-in, "
                         + "or your Windows password was reset. Paste the key in again; nothing else is affected.";
            }
        }

        /// <summary>For <c>LlmClient.ResolveApiKey</c>: the status, the key when present, and otherwise the sentence why not.</summary>
        internal static ApiKeyStatus Lookup(string providerKey, string settingsPlace, out string key, out string problem)
        {
            var found = Find(providerKey);
            key = found.Status == ApiKeyStatus.Present ? found.Key : null;
            problem = found.Status == ApiKeyStatus.Present ? null : WhenUsed(found, providerKey, settingsPlace);
            return found.Status;
        }

        /// <summary>"No API key set for ..." - for a key that no store has at all.</summary>
        internal static string NoKeyMessage(string providerKey, string settingsPlace)
            => WhenUsed(default(Found), providerKey, settingsPlace);

        private static string WhenUsed(Found found, string providerKey, string settingsPlace)
        {
            var name = NameOf(Id(providerKey));
            var place = string.IsNullOrWhiteSpace(settingsPlace) ? "the settings" : settingsPlace.Trim();
            switch (found.Why)
            {
                case Problem.EntryRefused:
                    return "Can't use your " + name + " key – it can't be read on this computer (saved under another Windows sign-in, "
                         + "or your Windows password was reset). Paste it in again in " + place + ".";
                case Problem.FileDamaged:
                    return "Can't use your " + name + " key – the file holding your locked API keys is damaged: "
                         + found.File + ". Paste the key in again in " + place + ".";
                case Problem.FileUnavailable:
                    return "Can't use your " + name + " key – the file holding your locked API keys could not be opened: "
                         + found.File + ". Try again in a moment.";
                case Problem.PlainUnavailable:
                    return "Can't use your " + name + " key – the API key file " + found.File
                         + " could not be read (another program has it open, or you have no permission to read it). Try again in a moment.";
                default:
                    return "No API key set for " + name + ". Add one in " + place + ".";
            }
        }

        private static string DamagedNotice(string setAside) =>
            "The file holding your locked API keys was damaged and has been set aside as " + setAside
            + ". Please paste your keys in again.";

        // The first three are about the locked file; the last is a plain file
        // that is there but could not be opened.
        private enum Problem { None, EntryRefused, FileDamaged, FileUnavailable, PlainUnavailable }

        private struct Found
        {
            public ApiKeyStatus Status;   // default: Absent
            public string Key;
            public Problem Why;
            public string File;
        }

        private static Found Find(string providerKey)
        {
            try
            {
                var id = Id(providerKey);
                if (string.IsNullOrWhiteSpace(id)) return default(Found);

                var path = LockedFilePath;
                var plainPath = IsPrivate(id) ? null : FilePath;

                // Asked before the locked file is read. With no plain file now, a
                // key that is not in the locked file either is not there, and one
                // read of each settles it. With one, see the second pass below.
                var plainThere = !string.IsNullOrEmpty(plainPath) && File.Exists(plainPath);
                var plainUnread = false;

                for (var pass = 0; ; pass++)
                {
                    // Step 2: the locked file decides whenever this account can unlock its key.
                    var read = ReadLocked(path);
                    string blob = null;
                    var error = 0;
                    var entry = read.Why == Problem.None && read.Map.TryGetValue(id, out blob) && !string.IsNullOrWhiteSpace(blob);
                    if (entry && DpapiSecret.TryUnprotect(blob, out var key, out error))
                    {
                        if (!string.IsNullOrEmpty(key)) return new Found { Status = ApiKeyStatus.Present, Key = key };
                        entry = false;   // unlocks to nothing: no key
                    }

                    if (pass == 0 && plainThere)
                    {
                        // Otherwise a plain file that is still there: one the import has
                        // not taken yet, or could not. Whoever put it there meant it to
                        // be used.
                        plainUnread = !TryLoad(out var plainKeys);
                        if (plainKeys.TryGetValue(id, out var plain) && !string.IsNullOrWhiteSpace(plain))
                            return new Found { Status = ApiKeyStatus.Present, Key = plain.Trim() };

                        // Not there - but the two files were read at different moments.
                        // Another product's import may have locked the key and deleted
                        // the plain file in between: the locked file read above did not
                        // have it yet, and the plain file no longer does. The import
                        // writes the locked file first, so one more look at it settles
                        // it either way.
                        continue;
                    }

                    if (read.Why != Problem.None)
                        return new Found { Status = ApiKeyStatus.Unreadable, Why = read.Why, File = path };
                    if (entry)
                    {
                        Say(Path.GetFileName(path) + ": the " + id + " key cannot be unlocked by this Windows account ("
                            + (error == 0 ? "not base64" : "Windows error 0x" + error.ToString("X8", CultureInfo.InvariantCulture)) + ").");
                        return new Found { Status = ApiKeyStatus.Unreadable, Why = Problem.EntryRefused, File = path };
                    }

                    // A plain file that is there but could not be opened may well hold
                    // this key. "None set" would send the user to paste one that is
                    // already there, so it is "cannot be read", naming the file.
                    if (plainUnread)
                    {
                        Say(Path.GetFileName(plainPath) + " could not be opened, so whether it holds a " + id + " key is not known.");
                        return new Found { Status = ApiKeyStatus.Unreadable, Why = Problem.PlainUnavailable, File = plainPath };
                    }
                    return default(Found);
                }
            }
            catch (Exception ex)
            {
                // Nothing above should throw. If something does, "unreadable" is the
                // honest answer: there may well be a key, and "none set" would send
                // the user to paste one that is already there.
                Say("API key lookup failed: " + ex.GetType().Name + ": " + ex.Message);
                return new Found { Status = ApiKeyStatus.Unreadable, Why = Problem.FileUnavailable, File = LockedFilePath };
            }
        }

        private struct LockedRead
        {
            public Dictionary<string, string> Map;
            public Problem Why;
        }

        /// <summary>
        /// The locked file's entries, still locked. A file that is not valid JSON is
        /// damaged; one that cannot be opened after waiting out a writer is
        /// unavailable. Either way every key in it counts as unreadable, not absent.
        /// </summary>
        private static LockedRead ReadLocked(string path)
        {
            var none = new LockedRead { Map = NewMap() };
            if (string.IsNullOrEmpty(path) || !File.Exists(path)) return none;
            for (int attempt = 0; ; attempt++)
            {
                try
                {
                    byte[] raw;
                    using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                        raw = ReadAll(fs);
                    if (TryParseLocked(Decode(raw), out var map))
                        return new LockedRead { Map = map };
                    Say(Path.GetFileName(path) + " is damaged (not valid JSON): every key in it counts as unreadable until the next save sets it aside.");
                    return new LockedRead { Map = NewMap(), Why = Problem.FileDamaged };
                }
                catch (FileNotFoundException) { return none; }
                catch (DirectoryNotFoundException) { return none; }
                catch (IOException) when (attempt < Retries)
                {
                    Thread.Sleep(RetryMs);
                }
                catch (Exception ex)
                {
                    Say(Path.GetFileName(path) + " could not be opened: " + ex.GetType().Name + ": " + ex.Message);
                    return new LockedRead { Map = NewMap(), Why = Problem.FileUnavailable };
                }
            }
        }

        // ─── Writing ─────────────────────────────────────────────────────────────

        /// <summary>
        /// Saves one key (empty removes it) in the locked file - and nowhere else.
        /// Returns false only when the save did not take.
        ///
        /// <para>A key already stored with this exact value needs no write, and that
        /// is a success: it is by far the commonest case, since a settings dialog
        /// saves every field whether or not it was touched. Reporting it as a
        /// failure made memoQ believe every ordinary OK had failed to save.</para>
        ///
        /// <para>A plain file that is still there - its import has not happened yet
        /// or failed, or a product not yet updated wrote it - is held while the key
        /// is locked, and the saved key is then taken out of it. Left in, the next
        /// start's <see cref="ImportPlainFile"/> would lock the older key over the
        /// one just saved. The locked file is written first: if that fails, the
        /// plain file is untouched and its key is still read, so a save that fails
        /// never costs the user a key that worked. A private id
        /// (<see cref="PrivateId"/>) was never in the plain file.</para>
        ///
        /// <para>An empty save never removes a key this account cannot unlock. The
        /// user was never shown that key - its box was empty - and a dialog saves
        /// every box on OK. It stays until a new key replaces it (§3).</para>
        /// </summary>
        public static bool Set(string providerKey, string key)
        {
            var id = Id(providerKey);
            if (string.IsNullOrWhiteSpace(id)) return false;
            var wanted = string.IsNullOrWhiteSpace(key) ? null : key.Trim();

            var plainPath = FilePath;
            if (IsPrivate(id) || string.IsNullOrEmpty(plainPath))
                return SetLocked(id, wanted);

            var held = false;       // there is a plain file, and this save held it
            var lockedDone = false;
            var plain = UpdateFile(plainPath, false, false, map =>
            {
                held = true;
                lockedDone = SetLocked(id, wanted);
                return lockedDone && map.Remove(id);
            }, out _);

            if (held)
            {
                if (lockedDone && plain == null)
                    Say("The " + id + " key is saved, but the older one could not be taken out of "
                        + Path.GetFileName(plainPath) + ". Save it again, or the next start puts the older one back.");
                return lockedDone && plain != null;
            }

            if (plain == null)
            {
                // The plain file is there but cannot be changed: read-only (a key
                // file a company handed out), or in use. If it has nothing else to
                // say about this key, the save can go past it. If it holds another
                // key for this provider, the next start's import would put that one
                // back over this save, so the save is refused; nothing has changed.
                if (TryLoad(out var there)
                    && (!there.TryGetValue(id, out var theirs) || (wanted != null && (theirs ?? "").Trim() == wanted)))
                    return SetLocked(id, wanted);

                Say("The " + id + " key was not saved: " + plainPath + " holds another key for it and could not be changed"
                    + " (read-only, or in use). Delete that file, or take the key out of it, and save again.");
                return false;
            }

            return SetLocked(id, wanted);   // no plain file: the ordinary case
        }

        /// <summary>The locked half of <see cref="Set"/>: true when the locked file now says what was asked.</summary>
        private static bool SetLocked(string id, string wanted)
        {
            var refused = false;
            var written = UpdateLocked(map =>
            {
                refused = false;
                string current = null;
                var readable = map.TryGetValue(id, out var blob) && DpapiSecret.TryUnprotect(blob, out current, out _);

                if (wanted == null) return readable && map.Remove(id);   // an unreadable entry is kept
                if (readable && current == wanted) return false;

                var locked = DpapiSecret.Protect(wanted);
                if (locked.Length == 0) { refused = true; return false; }
                map[id] = locked;
                return true;
            }, out _);

            if (refused) Say("Windows would not lock the " + id + " key.");
            return written != null && !refused;
        }

        /// <summary>
        /// Adds every non-empty key from a product's own settings that neither file
        /// has yet, to the locked file. Never overwrites: once either file holds a
        /// key for a provider - readable here or not - that one is the newer. Returns
        /// how many were added.
        ///
        /// <para>A product may clear its own copy of a key only when
        /// <see cref="IsLocked"/> says that key is locked and readable here - not
        /// when <see cref="Status"/> says Present, which is also true of a key that
        /// is still only in a plain file. This method clears nothing itself. Call
        /// it after <see cref="ImportPlainFile"/>.</para>
        /// </summary>
        public static int MigrateFrom(AiApiKeys local)
        {
            if (local == null) return 0;

            // A locked file this account cannot read may hold newer keys than the
            // product's own copies, so nothing is migrated past it: the user is told
            // the key cannot be read, rather than handed an older one.
            if (ReadLocked(LockedFilePath).Why != Problem.None) return 0;

            var plain = Load();
            int added = 0;
            var written = UpdateLocked(map =>
            {
                added = 0;
                void Take(string provider, string key)
                {
                    if (string.IsNullOrWhiteSpace(key)) return;
                    if (map.ContainsKey(provider)) return;
                    if (plain.TryGetValue(provider, out var have) && !string.IsNullOrWhiteSpace(have)) return;
                    var sealedKey = DpapiSecret.Protect(key.Trim());
                    if (sealedKey.Length == 0) { Say("Windows would not lock the " + provider + " key."); return; }
                    map[provider] = sealedKey; added++;
                }
                Take(LlmModels.ProviderOpenAi, local.OpenAi);
                Take(LlmModels.ProviderClaude, local.Claude);
                Take(LlmModels.ProviderGemini, local.Gemini);
                Take(LlmModels.ProviderGrok, local.Grok);
                Take(LlmModels.ProviderMistral, local.Mistral);
                Take(LlmModels.ProviderDeepSeek, local.DeepSeek);
                Take(LlmModels.ProviderOpenRouter, local.OpenRouter);
                return added > 0;
            }, out _);
            return written == true ? added : 0;
        }

        /// <summary>
        /// The step-2 start-up import (§5). Every key in the plain file is locked to
        /// this Windows account, replacing what the locked file holds for that
        /// provider - the plain file is something somebody put there, so it is the
        /// newer. Each one is then read back from the locked file on disk and
        /// compared, and only when every key has come back is the plain file
        /// deleted: deleted, not moved to the Recycle Bin and not overwritten first.
        /// Call it once per start. A plain file that appears later - a company's key
        /// file, a key typed by hand, a save by a product not yet updated - is taken
        /// the same way at the next start.
        ///
        /// <para><b>Nothing is deleted before it is safe elsewhere.</b> If a key
        /// cannot be locked, the locked file cannot be written, or a key does not
        /// read back, the plain file stays exactly as it is, its keys are still
        /// read, and the next start tries again (M5). If the delete itself fails,
        /// the keys are locked already and the delete is tried again at the next
        /// start. A file that is not a valid key file - cut short, garbled - is
        /// never deleted: the keys that can be made out in it are locked, since
        /// that only adds, and the file is left for the user to look at.</para>
        ///
        /// <para><b>Several products starting at once.</b> The plain file is held,
        /// closed to every other reader and writer, from the read to the delete; a
        /// second product waits up to a second, then finds no file and has nothing
        /// to do. Plain file first, then locked file: the order every writer
        /// takes.</para>
        ///
        /// <para>Cost: with no plain file, one failed open. Otherwise one lock or
        /// unlock per key, about a millisecond each - a file of keys, never
        /// thousands.</para>
        /// </summary>
        public static PlainKeyImport ImportPlainFile()
        {
            var result = new PlainKeyImport();
            var plainPath = FilePath;
            if (string.IsNullOrEmpty(plainPath)) return result;

            // Gate first, as every write in this process takes it: a thread saving a
            // key here waits for the import instead of timing out on the held file.
            lock (Gate)
            {
                // A temporary file a killed writer left beside the plain file holds
                // plain keys too.
                AtomicFile.SweepAbandoned(plainPath, TimeSpan.FromMinutes(5));

                FileStream held = null;
                string cannotOpen = null;
                for (int attempt = 0; held == null && cannotOpen == null; attempt++)
                {
                    try
                    {
                        // To read, and to delete afterwards through this same handle:
                        // what is deleted is then the file that was read, not whatever
                        // has the name by then. A read-only file opens this way too.
                        // Sharing only delete keeps every other reader and writer out
                        // until the handle closes.
                        held = AtomicFile.OpenToReadAndDelete(plainPath);
                    }
                    catch (FileNotFoundException) { return result; }
                    catch (DirectoryNotFoundException) { return result; }
                    catch (Exception ex) when ((ex is IOException || ex is UnauthorizedAccessException) && attempt < Retries)
                    {
                        Thread.Sleep(RetryMs);
                    }
                    catch (UnauthorizedAccessException)
                    {
                        // No right to delete it. Its keys can still be read and
                        // locked; the delete then fails and says so.
                        try { held = new FileStream(plainPath, FileMode.Open, FileAccess.Read, FileShare.Delete); }
                        catch (FileNotFoundException) { return result; }
                        catch (DirectoryNotFoundException) { return result; }
                        catch (Exception ex) { cannotOpen = ex.Message; }
                    }
                    catch (Exception ex)
                    {
                        cannotOpen = ex.Message;
                    }
                }

                if (held == null)
                {
                    // Another product was importing it and has finished: nothing to do.
                    if (!File.Exists(plainPath)) return result;
                    return ReportNotMoved(result, plainPath, "the file could not be opened: " + cannotOpen, null);
                }

                using (held)
                {
                    try { ImportHeld(plainPath, held, result); }
                    catch (Exception ex)
                    {
                        ReportNotMoved(result, plainPath, ex.GetType().Name + ": " + ex.Message, null);
                    }
                }

                // The file that was read is gone. One that a sync tool or an editor
                // put under the same name meanwhile was not read, so it was not
                // deleted either: it is there for the next start.
                if (!result.Failed && File.Exists(plainPath))
                    Say("Another " + Path.GetFileName(plainPath) + " arrived while the previous one was being locked; it is locked at the next start.");
                return result;
            }
        }

        /// <summary>The import proper, with the plain file held by the caller.</summary>
        private static void ImportHeld(string plainPath, FileStream held, PlainKeyImport result)
        {
            var valid = ReadPlainForImport(Decode(ReadAll(held)), out var found, out var clash);

            var keys = NewMap();
            foreach (var entry in found)
                if (!string.IsNullOrWhiteSpace(entry.Value)) keys[entry.Key] = entry.Value.Trim();

            string setAside = null;
            var said = "";   // which keys already saved here the file's keys replaced
            List<string> replacedIds = null;
            if (keys.Count > 0)
            {
                var why = LockAndReadBack(keys, out setAside, out var replaced);
                if (why != null)
                {
                    ReportNotMoved(result, plainPath, why, setAside);
                    return;
                }
                result.Imported = keys.Count;
                replacedIds = replaced;
                said = ReplacedNotice(replaced);
            }

            var n = keys.Count;
            var one = n == 1;
            var kept = (one ? "is" : "are") + " now kept on this computer, encrypted and " + LockedToSignIn;

            if (clash != null)
            {
                // Two spellings of one provider, two different keys. Which one the
                // user means cannot be known here, so neither is locked and the file
                // stays: deleting it would lose one of them without a word.
                Report(result, true, plainPath, setAside, n > 0,
                    "Your API key file holds two different keys for the same provider.",
                    "The file " + plainPath + " holds two different keys for " + clash
                    + ", so it has been left where it is and neither has been moved. Take out the one you do not use."
                    + (n > 0 ? " The other " + (one ? "key" : Number(n) + " keys") + " in it " + kept + "." : "")
                    + said);
                return;
            }

            if (!valid)
            {
                Report(result, true, plainPath, setAside, n > 0,
                    "Your API key file could not be read completely.",
                    "The file " + plainPath + " is not a valid API key file, so it has been left where it is. "
                    + (n > 0
                        ? "The " + (one ? "key" : Number(n) + " keys") + " found in it " + kept + ". Check the file, then delete it."
                        : "Correct it, or delete it if you no longer need it.")
                    + said);
                return;
            }

            // Through the handle that read it, and while that is still held. Nobody
            // can open the file between the read and the delete, and a file that
            // was renamed over its name in that moment - delivered by a sync tool,
            // saved by an editor - is not the one deleted: it was never read.
            var error = AtomicFile.DeleteOpened(held);
            if (error != 0)
            {
                Report(result, true, plainPath, setAside, n > 0,
                    "The old API key file could not be removed.",
                    (n > 0
                        ? (one ? "Your key " : "Your " + Number(n) + " keys ") + kept + ", and " + (one ? "is" : "are") + " used from there. "
                          + "The old file, which holds " + (one ? "it" : "them") + " as readable text, "
                        : "The old file ")
                    + "could not be removed (" + Sentence(new System.ComponentModel.Win32Exception(error).Message) + "): " + plainPath
                    + ". Supervertaler tries again at its next start; you can also delete the file yourself."
                    + said);
                return;
            }

            if (n > 0)
            {
                Report(result, false, plainPath, setAside, true, MovedHeading(n), MovedBody(n, SharedOnly, said));

                // Still inside the hold on the plain file, so two products starting
                // together write this one after the other.
                RememberMoved(new MovedNote
                {
                    Providers = new List<string>(keys.Keys),
                    Replaced = replacedIds ?? new List<string>(),
                    Places = new List<string> { PlaceShared },
                    SetAside = setAside,
                });
            }
            else if (setAside != null)
            {
                result.Notice = DamagedNotice(setAside);
                result.Paragraphs = new[] { result.Notice };
            }
        }

        /// <summary>
        /// Locks each key into the locked file, then reads the file back from disk
        /// and unlocks each one. Null when every key came back as it went in;
        /// otherwise why not, for M5. Never a key in the reason.
        /// </summary>
        private static string LockAndReadBack(Dictionary<string, string> keys, out string setAside, out List<string> replaced)
        {
            var refused = 0;
            // Providers whose key was already locked here, readable, and different:
            // the file's key wins (§5), and the user is told. An entry this account
            // could not unlock was no key the user had, so it does not count.
            var over = new List<string>();
            var written = UpdateLocked(map =>
            {
                refused = 0;
                over.Clear();   // the write may be tried more than once
                var changed = false;
                foreach (var entry in keys)
                {
                    var had = map.TryGetValue(entry.Key, out var blob)
                        && DpapiSecret.TryUnprotect(blob, out var have, out _) ? have : null;
                    if (had == entry.Value) continue;
                    var sealedKey = DpapiSecret.Protect(entry.Value);
                    if (sealedKey.Length == 0) { refused++; continue; }
                    map[entry.Key] = sealedKey;
                    changed = true;
                    if (!string.IsNullOrWhiteSpace(had)) over.Add(entry.Key);
                }
                return changed;
            }, out setAside);
            replaced = over;

            if (written == null) return "the locked key file could not be written";
            if (refused > 0) return "Windows would not lock " + Count(refused);
            return ReadBackProblem(keys);
        }

        /// <summary>
        /// The check between locking the keys and deleting the plain file: the
        /// locked file is read again from disk and every key unlocked and compared.
        /// Null when each came back exactly as it went in; otherwise why not.
        /// </summary>
        internal static string ReadBackProblem(Dictionary<string, string> keys)
        {
            var read = ReadLocked(LockedFilePath);
            if (read.Why != Problem.None) return "the locked key file could not be read back";
            foreach (var entry in keys)
            {
                if (read.Map.TryGetValue(entry.Key, out var blob)
                    && DpapiSecret.TryUnprotect(blob, out var back, out _) && back == entry.Value)
                    continue;
                return "the " + NameOf(entry.Key) + " key did not read back from the locked key file";
            }
            return null;
        }

        /// <summary>
        /// Design note §7, M5: nothing was moved, the keys are still read from the
        /// plain file. The reason is core's own where Windows gave none, and never
        /// holds a key.
        /// </summary>
        private static PlainKeyImport ReportNotMoved(PlainKeyImport result, string plainPath, string why, string setAside) =>
            Report(result, true, plainPath, setAside, false,
                "Your API keys could not be moved to safer storage.",
                "They are still kept as readable text in " + plainPath + " and are still used from there, so nothing changes for now. "
                + "Supervertaler tries again at its next start. Reason: " + Sentence(why) + ".");

        /// <summary>A reason as it sits inside a sentence: no full stop or spaces of its own at the end.</summary>
        private static string Sentence(string reason) => (reason ?? "").Trim().TrimEnd('.').TrimEnd();

        private static string Number(int n) => n.ToString(CultureInfo.InvariantCulture);

        /// <summary>
        /// The sentence added to an import's notice when a key from the file took
        /// the place of a different one already saved on this computer; empty when
        /// none did. Provider names only, never any part of a key.
        /// </summary>
        private static string ReplacedNotice(IEnumerable<string> ids)
        {
            var names = new List<string>();
            if (ids != null)
                foreach (var id in ids)
                {
                    var name = NameOf(id);
                    if (!names.Contains(name)) names.Add(name);
                }
            if (names.Count == 0) return "";
            var list = JoinNames(names);
            return names.Count == 1
                ? " It replaced the " + list + " key saved on this computer with the one from the file."
                : " It replaced the " + list + " keys saved on this computer with the ones from the file.";
        }

        private static string Count(int keys) =>
            keys.ToString(CultureInfo.InvariantCulture) + (keys == 1 ? " API key" : " API keys");

        /// <summary>
        /// Fills in the import's notice: the heading and the paragraphs separately,
        /// for a product that can show a bold line and a real link, and
        /// <see cref="PlainKeyImport.Notice"/> as the same words in one string.
        /// <paramref name="wereReadable"/>: keys from the plain file are now
        /// locked, so the advice about copies of the old file applies, with the
        /// Help link. A damaged locked file that was set aside on the way (M6)
        /// comes last. The file's path and the number of keys go to the log, where
        /// the notice on screen does not need them.
        /// </summary>
        private static PlainKeyImport Report(PlainKeyImport result, bool failed, string plainPath, string setAside,
            bool wereReadable, string heading, string body)
        {
            Compose(result, failed, setAside, wereReadable ? MovedAdvice(result.Imported, SharedOnly) : null, heading, body);
            Say(result.Notice + " [file: " + plainPath + "; keys moved: " + Number(result.Imported) + "]");
            return result;
        }

        // How a place is written in the note file. A closed list: the notice has
        // fixed words for each, and nothing a product passes ends up in a sentence.
        private const string PlaceShared = "shared";
        private const string PlaceData = "data";
        private const string PlaceSidekick = "sidekick";
        private const string PlaceMemoQ = "memoq";
        private static readonly string[] SharedOnly = { PlaceShared };

        private static string MovedHeading(int n) =>
            n == 1 ? "New: your API key is now stored more safely." : "New: your API keys are now stored more safely.";

        /// <summary>
        /// Paragraph 1 of notice A, true to where the keys were kept. For the
        /// shared file alone it is the wording approved on 29 Dec 2026, to the
        /// letter. Any other place means copies were taken out of a file that
        /// stays, so "the old copies were removed"; and each place is named.
        /// </summary>
        private static string MovedBody(int n, ICollection<string> places, string said)
        {
            var one = n == 1;
            var where = new List<string>();
            if (places.Contains(PlaceShared) || places.Contains(PlaceData)) where.Add("in your Supervertaler data folder");
            if (places.Contains(PlaceSidekick)) where.Add("in Sidekick's own folder");
            if (places.Contains(PlaceMemoQ)) where.Add("in the settings of Supervertaler for memoQ on this computer");

            var removed = places.Count == 1 && places.Contains(PlaceShared)
                ? "the old file was removed"
                : one ? "the old copy was removed" : "the old copies were removed";

            return (one ? "Until now it was also kept as readable text " : "Until now they were also kept as readable text ")
                + InOrder(where) + ". "
                + (one ? "It is now kept only on this computer, " : "They are now kept only on this computer, ") + "encrypted and " + LockedToSignIn + ". "
                + (one ? "Your key was moved" : "Your " + Number(n) + " keys were moved") + " and " + removed
                + ". Nothing changes in how you work." + said;
        }

        /// <summary>
        /// Paragraph 2, the advice to replace keys - or null when none of the
        /// places is a folder that could have been synced or copied: memoQ's
        /// settings are on this computer only.
        /// </summary>
        private static string MovedAdvice(int n, ICollection<string> places)
        {
            var dataFolder = places.Contains(PlaceShared) || places.Contains(PlaceData);
            var sidekick = places.Contains(PlaceSidekick);
            if (!dataFolder && !sidekick) return null;

            var folder = dataFolder && sidekick ? "either folder"
                : dataFolder ? "your data folder"
                : places.Count == 1 ? "that folder" : "Sidekick's own folder";
            var left = places.Count == 1 && places.Contains(PlaceShared) ? "the old file"
                : n == 1 ? "the old copy" : "the old copies";

            return "If " + folder + " has ever been synced, shared or copied to another computer or a cloud service, "
                + left + " may still exist there, so it is worth replacing " + (n == 1 ? "that key" : "those keys") + " at the provider.";
        }

        /// <summary>"A", "A and B", "A, B and C", in the order given.</summary>
        private static string InOrder(List<string> parts) =>
            parts.Count < 2
                ? (parts.Count == 0 ? "" : parts[0])
                : string.Join(", ", parts.GetRange(0, parts.Count - 1)) + " and " + parts[parts.Count - 1];

        private static void Compose(PlainKeyImport result, bool failed, string setAside,
            string advice, string heading, string body)
        {
            var paragraphs = new List<string> { body };
            if (advice != null)
            {
                paragraphs.Add(advice);
                result.LinkText = KeysMovedHelpLinkText;
                result.LinkUrl = KeysMovedHelpUrl;
                result.LinkAfterParagraph = paragraphs.Count - 1;   // the advice just added
            }
            if (setAside != null) paragraphs.Add(DamagedNotice(setAside));

            result.Failed = failed;
            result.Heading = heading;
            result.Paragraphs = paragraphs;
            result.Notice = heading + " " + string.Join(" ", paragraphs);
        }

        // ─── The "your keys were moved" notice, kept until it has been shown ─────

        /// <summary>
        /// What is remembered of keys that were moved, until a product has shown
        /// the user the notice: which providers, which of them had a saved key
        /// replaced, and a damaged locked file set aside on the way. Ids and a
        /// path; never any part of a key.
        /// </summary>
        private sealed class MovedNote
        {
            public List<string> Providers = new List<string>();
            public List<string> Replaced = new List<string>();
            public List<string> Places = new List<string>();   // PlaceShared and so on; none means the shared file
            public string SetAside;
        }

        // A note that could not be written to disk: kept for this session, so the
        // notice is at least shown by this product before it closes.
        private static MovedNote _movedUnsaved;

        /// <summary>
        /// The file that remembers a move nobody has been told about yet, beside
        /// the locked file - per Windows account, outside the data folder, so it is
        /// not synced. Null when there is no locked file path.
        /// </summary>
        internal static string MovedNoteFilePath
        {
            get
            {
                var locked = LockedFilePath;
                return string.IsNullOrEmpty(locked) ? null : Path.Combine(Path.GetDirectoryName(locked), "api-keys.moved.json");
            }
        }

        /// <summary>
        /// The notice that this account's API keys were moved out of the plain
        /// file (design note §7, M4), if no product has shown it yet; null when
        /// there is nothing to show. The start that moves the keys is rarely the
        /// moment the user is looking at a settings window, so the notice is kept
        /// - beside the locked file, without any key - until a product can show
        /// it and says so with <see cref="MovedNoticeSeen"/>.
        ///
        /// <para>Ask whenever the product is able to show a notice; show what
        /// comes back exactly as an <see cref="ImportPlainFile"/> result (heading,
        /// paragraphs, link); then call <see cref="MovedNoticeSeen"/>. Any
        /// Supervertaler product on this computer may be the one that shows it,
        /// and it is then shown by no other. Keys moved by a later start, before
        /// the notice was seen, are part of the same notice: one notice, one
        /// count. Reads one small file; never throws, never logs the notice
        /// again.</para>
        ///
        /// <para>An import that did not go through is not kept here: it is found
        /// again, and reported again, by <see cref="ImportPlainFile"/> at every
        /// start.</para>
        /// </summary>
        public static PlainKeyImport PendingMovedNotice()
        {
            try
            {
                MovedNote note;
                lock (Gate) note = _movedUnsaved ?? ReadMovedNote();
                if (note == null || note.Providers.Count == 0) return null;

                // A note from before places were recorded, or one that names only
                // places this build does not know, is about the shared file.
                var places = note.Places.Count > 0 ? note.Places : new List<string> { PlaceShared };

                var result = new PlainKeyImport { Imported = note.Providers.Count };
                Compose(result, false, note.SetAside, MovedAdvice(result.Imported, places), MovedHeading(result.Imported),
                    MovedBody(result.Imported, places, ReplacedNotice(note.Replaced)));
                return result;
            }
            catch (Exception ex)
            {
                Say("The notice about moved API keys could not be read: " + ex.GetType().Name + ": " + ex.Message);
                return null;
            }
        }

        /// <summary>
        /// For a product that has just taken its own readable copies of keys out
        /// of its own settings - which it does only once <see cref="IsLocked"/>
        /// says each is locked here. Adds them to what
        /// <see cref="PendingMovedNotice"/> will tell the user, with where they
        /// were kept, so the notice is true whichever product shows it and
        /// whenever: "…in Sidekick's own folder…", not "…in your data folder…".
        ///
        /// <para><paramref name="place"/> is one of a closed list; nothing else
        /// about the place is recorded. <paramref name="providerKeys"/> are the
        /// providers whose copy was removed - ids or any of their names, never a
        /// key. With none, nothing happens. Joins what is already remembered:
        /// one notice, each provider counted once, each place named once. If the
        /// note cannot be written it is kept for this session and that is logged.
        /// Never throws.</para>
        /// </summary>
        public static void RememberMovedFrom(KeyPlace place, IEnumerable<string> providerKeys)
        {
            try
            {
                string token;
                switch (place)
                {
                    case KeyPlace.SharedFile: token = PlaceShared; break;
                    case KeyPlace.DataFolderSettings: token = PlaceData; break;
                    case KeyPlace.SidekickFolder: token = PlaceSidekick; break;
                    case KeyPlace.MemoQSettings: token = PlaceMemoQ; break;
                    default: return;
                }

                var note = new MovedNote { Places = new List<string> { token } };
                if (providerKeys != null)
                    foreach (var providerKey in providerKeys)
                    {
                        var id = string.IsNullOrWhiteSpace(providerKey) ? null : Id(providerKey.Trim());
                        if (!string.IsNullOrWhiteSpace(id) && !Has(note.Providers, id)) note.Providers.Add(id);
                    }
                if (note.Providers.Count == 0) return;

                lock (Gate) RememberMoved(note);
            }
            catch (Exception ex)
            {
                Say("The notice about moved API keys could not be added to: " + ex.GetType().Name + ": " + ex.Message);
            }
        }

        /// <summary>
        /// Says the user has now been shown <see cref="PendingMovedNotice"/>, on
        /// screen: it is not offered again, by this product or any other. Call it
        /// when the notice has actually been in front of the user - the window
        /// that shows it has opened - not when it was merely fetched. Harmless
        /// when there was none. If the note cannot be removed (logged), the notice
        /// is shown once more. Never throws.
        /// </summary>
        public static void MovedNoticeSeen()
        {
            lock (Gate)
            {
                _movedUnsaved = null;
                var path = MovedNoteFilePath;
                try
                {
                    if (!string.IsNullOrEmpty(path) && File.Exists(path)) File.Delete(path);
                }
                catch (Exception ex)
                {
                    Say(Path.GetFileName(path) + " could not be removed (" + ex.GetType().Name + ": " + Sentence(ex.Message)
                        + "): the notice about moved API keys will be shown once more.");
                }
            }
        }

        /// <summary>
        /// Adds a move to what is remembered: read the note, add to it, write it
        /// back. Done while the locked key file is held, the one lock every
        /// writer of keys already takes (after the plain file, when it holds that
        /// too), so two products adding at the same moment do not lose each
        /// other's part. If the locked file cannot be held, the note is written
        /// all the same. If the note cannot be written it is kept in memory, so
        /// this product can still show the notice in this session; that is
        /// logged. Call with <see cref="Gate"/> held.
        /// </summary>
        private static void RememberMoved(MovedNote now)
        {
            var done = false;
            try
            {
                UpdateLocked(map => { done = true; JoinAndWriteMoved(now); return false; }, out _);
                if (!done) JoinAndWriteMoved(now);
            }
            catch (Exception ex)
            {
                Say("The notice about moved API keys could not be kept for later: " + ex.GetType().Name + ": " + ex.Message);
                _movedUnsaved = now;
            }
        }

        private static void JoinAndWriteMoved(MovedNote now)
        {
            var before = _movedUnsaved ?? ReadMovedNote();
            if (before != null)
            {
                foreach (var id in before.Providers)
                    if (!Has(now.Providers, id)) now.Providers.Add(id);
                foreach (var id in before.Replaced)
                    if (!Has(now.Replaced, id)) now.Replaced.Add(id);
                // A note written before places were recorded was about the shared file.
                foreach (var place in before.Places.Count > 0 ? before.Places : new List<string> { PlaceShared })
                    if (!Has(now.Places, place)) now.Places.Add(place);
                if (now.SetAside == null) now.SetAside = before.SetAside;
            }

            var path = MovedNoteFilePath;
            var json = NewJson().Serialize(new Dictionary<string, object>
            {
                { "_comment", "Supervertaler: API keys were moved to the locked key file and the user has not been told yet. Provider ids and place names only, never a key. Removed once a product has shown the notice." },
                { "providers", now.Providers },
                { "replaced", now.Replaced },
                { "places", now.Places },
                { "damaged", now.SetAside },
            });
            if (!string.IsNullOrEmpty(path)
                && AtomicFile.Write(path, new UTF8Encoding(false).GetBytes(json), replaceExisting: true, log: Say) == AtomicFile.Outcome.Written)
            {
                _movedUnsaved = null;
                return;
            }
            Say("The notice about moved API keys could not be kept for later (" + path + " was not written): it can be shown in this session only.");
            _movedUnsaved = now;
        }

        private static bool Has(List<string> ids, string id) =>
            ids.FindIndex(have => string.Equals(have, id, StringComparison.OrdinalIgnoreCase)) >= 0;

        /// <summary>The note on disk, or null when there is none or it cannot be read (logged; never thrown).</summary>
        private static MovedNote ReadMovedNote()
        {
            var path = MovedNoteFilePath;
            if (string.IsNullOrEmpty(path) || !File.Exists(path)) return null;
            try
            {
                if (!(NewJson().DeserializeObject(AtomicFile.ReadAllText(path)) is IDictionary<string, object> entries))
                    throw new FormatException("not a JSON object");

                var note = new MovedNote();
                void Take(string field, List<string> into)
                {
                    if (!entries.TryGetValue(field, out var value) || !(value is System.Collections.IEnumerable list) || value is string) return;
                    foreach (var item in list)
                        if (item is string id && !string.IsNullOrWhiteSpace(id) && !Has(into, id)) into.Add(id);
                }
                Take("providers", note.Providers);
                Take("replaced", note.Replaced);

                // Only places this build has words for; one it does not know is
                // left out rather than guessed at.
                var places = new List<string>();
                Take("places", places);
                foreach (var known in new[] { PlaceShared, PlaceData, PlaceSidekick, PlaceMemoQ })
                    if (Has(places, known)) note.Places.Add(known);
                if (entries.TryGetValue("damaged", out var aside)) note.SetAside = aside as string;
                return note;
            }
            catch (FileNotFoundException) { return null; }
            catch (DirectoryNotFoundException) { return null; }
            catch (Exception ex)
            {
                Say(Path.GetFileName(path) + " could not be read (" + ex.GetType().Name + ": " + Sentence(ex.Message) + "); the notice about moved API keys is not shown.");
                return null;
            }
        }

        /// <summary>
        /// The plain file as provider → key, canonical ids. Empty when absent, which
        /// after step 2 is the ordinary case: the file is only something to import.
        /// The locked file is not part of it. Read forgivingly, as it always was, so
        /// a file typed by hand still gives up its keys.
        /// </summary>
        public static Dictionary<string, string> Load()
        {
            // "Empty when absent" is what the summary promises, and a file that
            // cannot be read is as good as absent to a caller that only wants a
            // key: it simply is not available.
            TryLoad(out var map);
            return map;
        }

        /// <summary><see cref="Load"/>, saying whether the plain file could be read (true when there is none).</summary>
        private static bool TryLoad(out Dictionary<string, string> map)
        {
            map = NewMap();
            var path = FilePath;
            if (string.IsNullOrEmpty(path) || !File.Exists(path)) return true;
            // A writer holds the file exclusively for a few milliseconds; wait it out.
            for (int attempt = 0; ; attempt++)
            {
                try
                {
                    using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                    using (var reader = new StreamReader(fs, Encoding.UTF8, true))
                        map = Parse(reader.ReadToEnd());
                    return true;
                }
                catch (FileNotFoundException) { return true; }
                catch (DirectoryNotFoundException) { return true; }
                catch (IOException) when (attempt < Retries)
                {
                    Thread.Sleep(RetryMs);
                }
                catch (UnauthorizedAccessException) when (attempt < 2)
                {
                    // A file an import has just deleted and not yet let go of
                    // answers "access denied" for a moment; so does one the user
                    // has no rights to, for good - hence two tries, not twenty.
                    Thread.Sleep(RetryMs);
                }
                catch
                {
                    // Held past the wait, or one the user has no rights to. Must
                    // not throw: Load is documented never to.
                    return false;
                }
            }
        }

        private static bool? UpdateLocked(Func<Dictionary<string, string>, bool> mutate, out string setAside)
            => UpdateFile(LockedFilePath, true, true, mutate, out setAside);

        /// <summary>
        /// One read-modify-write under an exclusive open (#108 handoff): several
        /// products share these files and two of them saving at the same moment must
        /// not lose a write. A lock on the file, not the process; a second writer
        /// waits up to a second. <paramref name="mutate"/> returns false to leave the
        /// file untouched.
        ///
        /// <para>Three outcomes, not two: <c>true</c> written, <c>false</c> nothing
        /// needed writing, <c>null</c> could not be written. Collapsing the last two
        /// is what let a no-op save look like a failed one.</para>
        ///
        /// <para>The locked file's new contents are written beside the old file
        /// and renamed over it (<see cref="AtomicFile"/>), never truncated and
        /// rewritten in place: a crash or a power cut between the two used to
        /// leave an empty file, and every key with it. So the file is the old
        /// keys or the new ones, never neither.</para>
        ///
        /// <para>The plain file is the exception, and is changed in place through
        /// the handle that read it (<see cref="WriteInPlace"/>). It lives in the
        /// data folder, which may be synced: a temporary copy beside it would be
        /// one more file of unlocked keys for a sync tool to upload, and a rename
        /// over its name could land on a file that same tool has just delivered,
        /// which nobody has read.</para>
        ///
        /// <para>The locked file is parsed strictly. One that is not valid JSON is
        /// never overwritten: its exact bytes are first copied to
        /// <c>api-keys.locked.damaged-&lt;yyyyMMdd-HHmmss&gt;.json</c> beside it
        /// (<paramref name="setAside"/>), and nothing is written unless that copy is.
        /// It holds only locked values, so keeping it costs nothing.</para>
        ///
        /// <para>The plain file is never created (<paramref name="create"/> false):
        /// with no file there, <paramref name="mutate"/> is not called and the answer
        /// is <c>false</c>.</para>
        /// </summary>
        private static bool? UpdateFile(string path, bool locked, bool create, Func<Dictionary<string, string>, bool> mutate, out string setAside)
        {
            setAside = null;
            if (string.IsNullOrEmpty(path)) return null;
            lock (Gate)
            {
                if (create)
                {
                    try { Directory.CreateDirectory(Path.GetDirectoryName(path)); } catch { return null; }
                }
                // Temporary files left by a process killed in the middle of a write.
                AtomicFile.SweepAbandoned(path, TimeSpan.FromMinutes(5));
                for (int attempt = 0; ; attempt++)
                {
                    try
                    {
                        // FileShare.Delete alone: still exclusive against every reader and
                        // writer, and it lets the empty-file case below delete while the
                        // handle is held, so no other product can open the file in between.
                        using (var fs = new FileStream(path, create ? FileMode.OpenOrCreate : FileMode.Open, FileAccess.ReadWrite, FileShare.Delete))
                        {
                            var raw = ReadAll(fs);
                            var existing = Decode(raw);
                            Dictionary<string, string> map;
                            var damaged = false;
                            if (!locked) map = Parse(existing);
                            else if (!TryParseLocked(existing, out map)) { damaged = true; map = NewMap(); }

                            if (!mutate(map))
                            {
                                // Nothing to write. An empty key file - the one OpenOrCreate just
                                // made on a machine that had none, or any other - is removed so it
                                // cannot be mistaken for a failed write. Deleted BEFORE the handle
                                // closes: Windows marks it delete-pending and nobody can open it
                                // in the meantime, so a key another product writes in that window
                                // cannot be lost (memoQ session, 2026-09-06).
                                // Only the locked file: an empty plain file is the import's
                                // to remove, through its own handle.
                                if (locked && raw.Length == 0) { try { File.Delete(path); } catch { } }
                                return false;
                            }

                            if (damaged)
                            {
                                setAside = SetAside(path, raw);
                                if (setAside == null) return null;
                                Say(DamagedNotice(setAside));
                            }

                            var bytes = new UTF8Encoding(false).GetBytes(locked ? RenderLocked(map) : Render(map));

                            if (!locked)
                            {
                                WriteInPlace(fs, bytes, raw.Length);
                                return true;
                            }

                            // Renamed over the file while this handle still holds it:
                            // a POSIX rename (NTFS) may replace a file whose handles all
                            // share delete, and this one does. Until the new file is in
                            // place no other product can open the old one, so the lock
                            // still covers the whole read-modify-write.
                            if (AtomicFile.Write(path, bytes, replaceExisting: true, log: Say) == AtomicFile.Outcome.Written)
                                return true;

                            // A volume without POSIX renames (FAT, some network shares)
                            // cannot replace a file that is open, even by this process.
                            // Let go of it and try once more. The lock is gone for the
                            // few milliseconds that takes, which matters only if another
                            // product saves a key in that same moment; the file is never
                            // left half-written either way.
                            fs.Dispose();
                            return AtomicFile.Write(path, bytes, replaceExisting: true, log: Say) == AtomicFile.Outcome.Written
                                ? true : (bool?)null;
                        }
                    }
                    catch (FileNotFoundException) when (!create) { return false; }
                    catch (DirectoryNotFoundException) when (!create) { return false; }
                    catch (IOException) when (attempt < Retries)
                    {
                        Thread.Sleep(RetryMs);
                    }
                    catch (UnauthorizedAccessException) when (!create && attempt < 2)
                    {
                        // A plain file another product has just deleted and not yet let
                        // go of answers "access denied" for a moment. So does a
                        // read-only one, for good - hence two tries, not twenty.
                        Thread.Sleep(RetryMs);
                    }
                    catch (Exception ex)
                    {
                        // Deleted meanwhile: there was nothing to write.
                        if (!create && !File.Exists(path)) return false;
                        Say(Path.GetFileName(path) + (create ? " not written: " : " could not be opened to change it: ") + ex.GetType().Name + ": " + ex.Message);
                        return null;
                    }
                }
            }
        }

        /// <summary>
        /// Replaces the contents of the open plain file without making another
        /// file and without ever emptying this one. The new text goes over the old
        /// in a single write, padded with spaces to the old length when it is
        /// shorter, and only then is the file cut to size. A process killed
        /// between the two leaves the new keys followed by blanks, which is still
        /// a valid key file; one killed before the write leaves the old file.
        /// These files are a few hundred bytes, well inside one disk sector.
        /// </summary>
        private static void WriteInPlace(FileStream fs, byte[] bytes, int oldLength)
        {
            var all = bytes;
            if (bytes.Length < oldLength)
            {
                all = new byte[oldLength];
                Buffer.BlockCopy(bytes, 0, all, 0, bytes.Length);
                for (int i = bytes.Length; i < oldLength; i++) all[i] = (byte)' ';
            }
            fs.Position = 0;
            fs.Write(all, 0, all.Length);
            fs.Flush(true);
            if (all.Length != bytes.Length)
            {
                fs.SetLength(bytes.Length);
                fs.Flush(true);
            }
        }

        /// <summary>
        /// Copies a damaged locked file's exact bytes beside it, under a name no
        /// writer uses. Returns that path, or null when the copy could not be made.
        /// </summary>
        private static string SetAside(string path, byte[] raw)
        {
            var stem = Path.Combine(Path.GetDirectoryName(path), Path.GetFileNameWithoutExtension(path)
                + ".damaged-" + DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture));
            for (int n = 1; n < 10; n++)
            {
                var aside = stem + (n == 1 ? "" : "-" + n.ToString(CultureInfo.InvariantCulture)) + ".json";
                var outcome = AtomicFile.Write(aside, raw, replaceExisting: false, log: Say);
                if (outcome == AtomicFile.Outcome.Written) return aside;
                if (outcome == AtomicFile.Outcome.Failed) return null;
            }
            return null;
        }

        // ─── The two formats ─────────────────────────────────────────────────────

        private static Dictionary<string, string> NewMap() => new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        private static byte[] ReadAll(Stream stream)
        {
            using (var ms = new MemoryStream())
            {
                stream.CopyTo(ms);
                return ms.ToArray();
            }
        }

        /// <summary>UTF-8 unless a byte-order mark says otherwise, which it then consumes.</summary>
        private static string Decode(byte[] raw)
        {
            using (var reader = new StreamReader(new MemoryStream(raw), Encoding.UTF8, true))
                return reader.ReadToEnd();
        }

        private static Dictionary<string, string> Parse(string json)
        {
            var map = NewMap();
            // A flat object of strings; nothing else is expected, and anything else is ignored.
            foreach (Match m in Regex.Matches(json ?? "", "\"(?<k>[^\"\\\\]+)\"\\s*:\\s*\"(?<v>(?:[^\"\\\\]|\\\\.)*)\""))
            {
                var k = m.Groups["k"].Value;
                if (k.StartsWith("_")) continue;   // "_comment" and the like
                map[Canonical(k)] = Unescape(m.Groups["v"].Value);
            }
            return map;
        }

        /// <summary>
        /// The plain file as the import reads it. The import deletes the file
        /// afterwards, so it has to know whether it understood all of it: true only
        /// for a JSON object whose values are all text (or null), read with the
        /// framework's parser. Empty or blank counts as a valid file with no keys.
        ///
        /// <para>False means "not a key file the import may delete", and
        /// <paramref name="map"/> is then whatever keys can still be made out:
        /// the text values of an object that also holds something else, or - for a
        /// file that is not JSON at all, cut short or mistyped - what the forgiving
        /// reader finds, as <see cref="Load"/> would. Locking those only adds.</para>
        ///
        /// <para>Several names mean one provider ("anthropic" and "claude", or the
        /// same name in another case). A file that gives one provider two different
        /// keys that way is named in <paramref name="clash"/> and that provider is
        /// left out of <paramref name="map"/>: which key is meant cannot be known,
        /// and the caller must then keep the file. The same key twice is no clash,
        /// and an empty value is no key.</para>
        /// </summary>
        private static bool ReadPlainForImport(string json, out Dictionary<string, string> map, out string clash)
        {
            map = NewMap();
            clash = null;
            if (string.IsNullOrWhiteSpace(json)) return true;

            object parsed;
            try { parsed = NewJson().DeserializeObject(json); }
            catch
            {
                map = Parse(json);
                return false;
            }

            if (!(parsed is IDictionary<string, object> entries)) return false;
            var valid = true;
            var spelt = NewMap();          // id -> how the file wrote it first
            var clashes = new List<string>();
            var clashed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var entry in entries)
            {
                if (entry.Key.StartsWith("_", StringComparison.Ordinal) || entry.Value == null) continue;
                if (!(entry.Value is string value)) { valid = false; continue; }
                if (string.IsNullOrWhiteSpace(value)) continue;   // an empty box, not a key
                value = value.Trim();

                var id = Canonical(entry.Key);
                if (clashed.Contains(id)) continue;
                if (map.TryGetValue(id, out var first) && first != value)
                {
                    map.Remove(id);
                    clashed.Add(id);
                    clashes.Add(NameOf(id) + " (written as \"" + spelt[id] + "\" and \"" + entry.Key + "\")");
                    continue;
                }
                map[id] = value;
                if (!spelt.ContainsKey(id)) spelt[id] = entry.Key;
            }
            if (clashes.Count > 0) clash = string.Join("; ", clashes);
            return valid;
        }

        /// <summary>
        /// What is left of a plain file after a save has taken its key out. Written
        /// only over a plain file that was already there, never as a new one.
        /// </summary>
        private static string Render(Dictionary<string, string> map)
        {
            var sb = new StringBuilder();
            sb.AppendLine("{");
            sb.Append("  \"_comment\": \"API keys waiting to be locked to this computer by Supervertaler for Trados, Supervertaler for memoQ or Supervertaler Sidekick at its next start.\"");
            var keys = new List<string>(map.Keys);
            keys.Sort(StringComparer.OrdinalIgnoreCase);
            // The comma only when a key follows: with none left the file must still
            // be valid JSON, or the import would not take it for a key file and
            // would leave it lying there.
            sb.AppendLine(keys.Count > 0 ? "," : "");
            for (int i = 0; i < keys.Count; i++)
            {
                sb.Append("  \"").Append(Escape(keys[i])).Append("\": \"").Append(Escape(map[keys[i]] ?? "")).Append("\"");
                sb.AppendLine(i < keys.Count - 1 ? "," : "");
            }
            sb.AppendLine("}");
            return sb.ToString();
        }

        private static string Escape(string s) => (s ?? "").Replace("\\", "\\\\").Replace("\"", "\\\"");
        private static string Unescape(string s) => (s ?? "").Replace("\\\"", "\"").Replace("\\\\", "\\");

        /// <summary>
        /// The locked file, read strictly - unlike the plain file's forgiving parser,
        /// which serves hand edits. Other products write this file too, so a real
        /// JSON parser (the framework's), not a pattern: a truncated or garbled file
        /// must be recognised as damaged, never read as fewer keys. Empty or blank
        /// counts as no entries. Ids starting with "_" are ignored; an id another
        /// product wrote is kept exactly as spelt, so it survives a rewrite.
        /// </summary>
        private static bool TryParseLocked(string json, out Dictionary<string, string> map)
        {
            map = NewMap();
            if (string.IsNullOrWhiteSpace(json)) return true;
            try
            {
                if (!(NewJson().DeserializeObject(json) is IDictionary<string, object> entries)) return false;
                foreach (var entry in entries)
                {
                    if (entry.Key.StartsWith("_", StringComparison.Ordinal) || !(entry.Value is string value)) continue;
                    map[Aliases.TryGetValue(entry.Key.Trim(), out var alias) ? alias : entry.Key] = value;
                }
                return true;
            }
            catch
            {
                return false;
            }
        }

        private static string RenderLocked(Dictionary<string, string> map)
        {
            var json = NewJson();
            var sb = new StringBuilder();
            sb.AppendLine("{");
            sb.Append("  \"_comment\": \"").Append(LockedComment).Append("\"");
            var ids = new List<string>(map.Keys);
            ids.Sort(StringComparer.OrdinalIgnoreCase);
            foreach (var id in ids)
            {
                sb.AppendLine(",");
                sb.Append("  ").Append(json.Serialize(id)).Append(": ").Append(json.Serialize(map[id] ?? ""));
            }
            sb.AppendLine();
            sb.AppendLine("}");
            return sb.ToString();
        }

        // The default cap is 2 MB; a file over it would be taken for damaged.
        private static JavaScriptSerializer NewJson() => new JavaScriptSerializer { MaxJsonLength = int.MaxValue };

        private static void Say(string message)
        {
            try { Log?.Invoke(message); }
            catch { /* logging must never break a lookup or a save */ }
        }

        // ─── Does this look like a key for that provider? ─────────────────────────────

        /// <summary>
        /// A sentence when the key plainly belongs to another service, else null. Only
        /// the prefixes that are stable and public are checked; an unknown shape passes.
        /// </summary>
        public static string CheckShape(string providerKey, string key)
        {
            if (string.IsNullOrWhiteSpace(key)) return null;

            var k = key.Trim();
            var wanted = Canonical(providerKey);
            var prefix = PrefixFor(wanted);
            if (prefix == null) return null;                  // no known shape: anything goes

            var name = NameOf(wanted);

            // The service the key belongs to is decided first, not the prefix the
            // box wants. Every OpenRouter key also starts with OpenAI's "sk-", so
            // testing the wanted prefix first would wave one straight through.
            //
            // Naming the service it DOES belong to is the useful half: "this does
            // not look like an Anthropic key" leaves someone staring at a key that
            // looks perfectly fine to them; "this is your OpenAI key" ends it.
            var actual = ServiceOf(k);
            if (actual != null)
                return string.Equals(actual, name, StringComparison.Ordinal)
                    ? null
                    : "This is " + Article(actual) + " " + actual + " key, not " + Article(name) + " " + name + " one.";

            return "This does not look like " + Article(name) + " " + name
                 + " key - they start with " + prefix + ".";
        }

        /// <summary>The prefix a provider's keys are known to start with, or null.</summary>
        private static string PrefixFor(string providerKey)
        {
            switch (providerKey)
            {
                case LlmModels.ProviderClaude: return "sk-ant-";
                case LlmModels.ProviderOpenAi: return "sk-";
                case LlmModels.ProviderGemini: return "AIza";
                case LlmModels.ProviderGrok: return "xai-";
                case LlmModels.ProviderOpenRouter: return "sk-or-";
                default: return null;
            }
        }

        /// <summary>
        /// The short name a user knows a provider by, as every sentence core writes
        /// about a key uses it - "Anthropic", "OpenAI", "Gemini", "xAI" - and as a
        /// product should use it in its own sentences about a key, so that all of
        /// them say the same. Takes a provider id or any of its other names
        /// ("anthropic", "xai", any case). For a private id
        /// (<see cref="PrivateId"/>) it is the profile's own name, as the user typed
        /// it. An id core does not know comes back as it is stored: trimmed, in
        /// lower case. Nothing, or blank: an empty string.
        ///
        /// <para>Not the label of a provider in a list or a menu, which says more
        /// ("Claude (Anthropic)"): that is <c>LlmModels.GetProviderDisplayName</c>.</para>
        /// </summary>
        public static string ProviderName(string providerKey)
            => string.IsNullOrWhiteSpace(providerKey) ? "" : NameOf(Id(providerKey.Trim()));

        /// <summary>
        /// Several providers' names (<see cref="ProviderName"/>) as they are written
        /// in a sentence: "Anthropic", "Anthropic and OpenAI", "Anthropic, Gemini and
        /// OpenAI". In alphabetical order whatever order they were given in, each
        /// provider once however many of its names were given, blanks left out. An
        /// empty string for none.
        /// </summary>
        public static string ProviderNames(IEnumerable<string> providerKeys)
        {
            var names = new List<string>();
            if (providerKeys != null)
                foreach (var providerKey in providerKeys)
                {
                    var name = ProviderName(providerKey);
                    if (name.Length > 0 && !names.Contains(name)) names.Add(name);
                }
            return JoinNames(names);
        }

        /// <summary>"A", "A and B", "A, B and C", alphabetical. Sorts the list it is given.</summary>
        private static string JoinNames(List<string> names)
        {
            names.Sort(StringComparer.OrdinalIgnoreCase);
            return names.Count < 2
                ? (names.Count == 0 ? "" : names[0])
                : string.Join(", ", names.GetRange(0, names.Count - 1)) + " and " + names[names.Count - 1];
        }

        /// <summary>The name a user knows a provider by; for a private id, the profile's own name. Takes an id as <see cref="Id"/> gives it.</summary>
        private static string NameOf(string providerKey)
        {
            if (IsPrivate(providerKey))
            {
                var parts = providerKey.Split(new[] { ':' }, 3);
                return parts.Length == 3 ? parts[2] : providerKey;
            }
            switch (providerKey)
            {
                case LlmModels.ProviderClaude: return "Anthropic";
                case LlmModels.ProviderOpenAi: return "OpenAI";
                case LlmModels.ProviderGemini: return "Gemini";
                case LlmModels.ProviderGrok: return "xAI";
                case LlmModels.ProviderOpenRouter: return "OpenRouter";
                case LlmModels.ProviderMistral: return "Mistral";
                case LlmModels.ProviderDeepSeek: return "DeepSeek";
                case LlmModels.ProviderCustomOpenAi: return "Custom OpenAI";
                case LlmModels.ProviderOllama: return "Ollama";   // has no key; here so the name is the same everywhere
                case MachineTranslation.DeepL:
                case MachineTranslation.Google:
                case MachineTranslation.Microsoft: return MachineTranslation.DisplayName(providerKey);
                default: return providerKey;
            }
        }

        /// <summary>
        /// Which service a key plainly belongs to, or null. Longest prefix first:
        /// every OpenRouter key also starts with "sk-".
        /// </summary>
        private static string ServiceOf(string key)
        {
            if (key.StartsWith("sk-ant-", StringComparison.Ordinal)) return "Anthropic";
            if (key.StartsWith("sk-or-", StringComparison.Ordinal)) return "OpenRouter";
            if (key.StartsWith("sk-", StringComparison.Ordinal)) return "OpenAI";
            if (key.StartsWith("AIza", StringComparison.Ordinal)) return "Gemini";
            if (key.StartsWith("xai-", StringComparison.Ordinal)) return "xAI";
            return null;
        }

        private static string Article(string name)
        {
            if (string.IsNullOrEmpty(name)) return "a";
            return "AEIOUaeiou".IndexOf(name[0]) >= 0 ? "an" : "a";
        }
    }
}
