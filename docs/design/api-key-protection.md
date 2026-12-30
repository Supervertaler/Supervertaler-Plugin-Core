# API keys locked to the computer

**Status: decisions taken 30 Oct 2026. Step 1 built in core on 30 Oct 2026 and since
released in every Windows product. Step 2 built in core on 29 Dec 2026 (core branch
`api-key-lock-step2`, not merged; see §13); the Windows products follow, one at a time.
On 29 Dec 2026 Michael brought step 2 forward for the Windows products, without waiting
for the Workbench Mac build that §5 lists first.** Written 2026-10-30. Covers
Supervertaler for Trados, Supervertaler for memoQ, Sidekick and Workbench (and the
Python core package). Building comes afterwards, one product at a time.

On 30 Oct 2026 Michael chose to lock stored API keys to the computer – Windows
encryption tied to the user's sign-in, kept outside the portable data folder – on
condition that no type of user is worse off. This note shows, user type by user type,
that the condition holds, and settles how each product does it.

---

## For Michael: what changes, user by user

**Today** every product keeps your keys as plain text in your data folder:
`D:\Supervertaler\settings\api-keys.json` (shared by Trados, memoQ and Sidekick) and
`D:\Supervertaler\workbench\settings\settings.json` (Workbench's own copy). Every copy
of that folder – on a sync service, in a backup, in a support zip – carries working keys
with it.

**Afterwards** each computer keeps the keys locked by Windows to your Windows sign-in,
in `C:\Users\mbeijer\AppData\Roaming\Supervertaler\api-keys.locked.json`. The data
folder holds no usable key. On a Mac, Workbench uses the Mac's Keychain.

| Who | What they notice | Worse off? |
|---|---|---|
| **One PC** (most users) | Nothing. Existing keys are moved over by themselves. A new key is pasted once, as now. | No |
| **Office network with roaming profiles** | Nothing. The keys follow you to any office PC, because they sit in the part of your Windows profile that travels with you – the same place Windows keeps the key that unlocks them. | No (to be checked once on a real network, see §8) |
| **Several people sharing one Windows sign-in** | Same as today: anyone signed in as that account can use the keys. | No |
| **Citrix, Remote Desktop, FSLogix** | Works wherever the Windows profile is kept between sessions – which Trados itself already needs. | No |
| **Administrator resets the Windows password of a local account** | The keys can no longer be unlocked. The product says so, names the key, and asks you to paste it again. Never a silent failure, never "wrong key". | One re-paste per key. Windows loses its own saved passwords the same way. |
| **Network (domain) account reset by IT** | Nothing: Windows gets its key back from the network. | No |
| **Microsoft-account or work-account sign-in reset online** | Probably like a local reset (to be checked). If so, the same message and one re-paste. | At worst one re-paste |
| **GroupShare users** | Like their GroupShare password: locked to their Windows sign-in, entered once per computer. That password fails silently today; after step 1 it moves into the same locked file and gets the same "can't be read" message (decision 5). | No |
| **Company hands out one key** | Put the plain `api-keys.json` in the settings folder as now. The next product to start locks the keys and removes the file. | No |
| **Two PCs, a synced data folder, or two Windows accounts on one PC** | Each key is pasted once on each computer (and each Windows account), and a changed key is changed on each. Softened: in step 1 every PC quietly makes its own locked copy from the plain file, so a PC you use at least once in the months before step 2 needs nothing retyped even then. | **Yes – the one real cost** |
| **Workbench on a Mac** | Keys go into the Keychain. The .dmg is signed with your Apple Developer ID, so macOS treats each update as the same app and asks nothing. One "allow?" when someone moves between the pip version and the .dmg, and possibly after a Python update for the pip version (§3). | Hardly: a rare one-off question |

**Two steps, so nobody loses a key while the products update at different times.**
Step 1: every product learns to read and write the locked keys, and keeps the plain
file going exactly as now. Step 2, eight weeks after the last of the four step-1
releases: the plain copies go. Nothing becomes safer in step 1 – it exists so that step 2
costs nobody a key.

**When to replace a key.** After step 2, if your data folder was ever synced, shared or
handed to someone while it held the plain file, create a new key at the provider, paste
it in, and delete the old one there. Before step 2 there is no point: a new key would go
into the plain file too.

**What it does not do.** A program already running under your own Windows account can
still read your keys – nothing that stores a key on the computer prevents that. And
copies made before step 2 (old backups, sync history, the Recycle Bin) are out of
reach, which is why replacing the key is the advice above.

Your five decisions of 30 Oct 2026 are recorded at the end (§12).

---

## 1. What exists today

Verified against the code on 30 Oct 2026 (core main 85af3b2, Trados 63c9715, memoQ
348a864, Sidekick 0cf5d4b, Workbench 5002bb3, Python core 411bab2).

### Where keys are stored

| # | Where | Form | Written by | Read by |
|---|---|---|---|---|
| 1 | `<data root>\settings\api-keys.json` | **plain** | core `ApiKeyStore` (Trados, memoQ, memoQ prompt editor); Sidekick `lib\sharedkeys.ahk` | the same; one entry per provider, including Sidekick's machine-translation keys (`deepl`, `google`, `microsoft`, `modernmt`) and `custom_openai` |
| 2 | `<data root>\trados\settings\settings.json`, `aiSettings.apiKeys.*_protected` | DPAPI | Trados, on every settings save (`AiApiKeys` setters) | `LlmClient.ResolveApiKey` as a fallback; copied into #1 by `ApiKeyStore.MigrateFrom` at start-up |
| 3 | same file, `aiSettings.customOpenAiProfiles[].apiKey` | **plain** | Trados AI settings | Trados, for its OpenAI-compatible endpoints |
| 4 | same file, `groupShareServers[].passwordProtected` | DPAPI | Trados GroupShare settings | `ServerTmClient` (not an AI key; see "Found along the way", item 3) |
| 5 | `%LOCALAPPDATA%\Supervertaler.memoQ\shared.txt`, `apikey` and `apikey.memoq` | **plain** | memoQ (`SharedSettings`); `apikey.memoq` is a plain copy of the key memoQ itself keeps encrypted | `ApiKeys.Fallback` |
| 6 | memoQ's own MT settings resource (`SupervertalerSecureSettings.ApiKey`) | encrypted by memoQ | memoQ | `ApiKeys.Fallback`. memoQ's store, not ours; left alone |
| 7 | Sidekick `settings.ini`, section `[Keys]`; legacy `ChatGptAPI.ini` | **plain** | Sidekick providers window (writes #1 and this) | `SK_Key` fallback; `ai.ahk` reads the legacy file. The installer suggests putting Sidekick *inside* the data folder (`<data root>\sidekick\`), so this is usually in the portable folder too |
| 8 | `<data root>\workbench\settings\settings.json`, `api_keys` and `custom_openai_profiles[].api_key` | **plain** | Workbench `save_api_keys`, and every `_save_unified_settings`, which rewrites the whole file | Workbench (four readers, below); core `LlmClient.ResolveApiKey` as its last fallback |
| 9 | `api_keys.txt` in up to five places (data root, `~\Supervertaler`, script folder variants) | **plain** | nothing now | Workbench legacy fallback and migration |

On a Mac, Workbench keeps #8 and #9 under its Mac data root. Workbench never reads #1:
today its keys and the plugins' keys are separate, except that Trados falls back to
Workbench's copy (memoQ does not).

### Who reads them

- **Trados:** core's `LlmClient.ResolveApiKey` – #1, then Trados's own keys (#2), then
  #8. Called from about fifteen places, once per action or batch run, never per segment.
- **memoQ:** its own `ApiKeys.Resolve` – #1 through core's `ApiKeyStore`, then #5, then
  #6 – in both the plugin and the prompt editor.
- **Sidekick:** one funnel, `SK_Key` (#1, then #7), used by `ai.ahk`, `providers.ahk`
  and `quicktrans.ahk`.
- **Workbench:** at least four separate readers – `Supervertaler.py` `load_api_keys`
  (via `_load_settings_section`), `modules/llm_clients.py` `load_api_keys`,
  `modules/batch_offload.py` `_resolve_api_key` (from a `settingsPath`), and a fallback
  in `modules/pdf_rescue_Qt.py`. Plus the copy in Python core,
  `supervertaler_core/llm.py` `load_api_keys`, whose other user, Otto, is retired.
- **The MCP server** (`src/Supervertaler.McpServer`) reads no AI key. It reads only the
  per-session bridge token from the data folder.

### Found along the way

Flagged rather than silently built on:

1. **The doc comments say plain text is deliberate.** `ApiKeyStore` and memoQ's
   `ApiKeys` both argue that a hand-editable file gets rotated and that anyone who can
   read it can read the whole profile. The second half does not hold for a portable data
   folder, which travels where the profile does not. Step 1 rewrites both comments.
2. **`DpapiSecret` says a blob is bound to "the Windows user AND the machine".** It is
   bound to the user's Windows key, which travels with a roaming profile (§2). Wording
   fix in step 1.
3. **The GroupShare password fails silently.** An unreadable one becomes an empty
   password: the settings panel shows a blank box and `ServerTmClient` sends an empty
   password to the server. And it sits inside the data folder, so on a folder shared by
   two PCs each PC's save makes it unreadable on the other. Decision 5.
4. **Trados warns about nothing on a second PC.** `WarnIfKeysUnreadable` checks
   Trados's own locked copies (#2). On a second PC sharing the data folder they are
   always unreadable, even when #1 supplies a working key. Goes away in step 1, which
   asks the new store instead.
5. **Sidekick writes the shared file without the lock core takes**, so a Sidekick save
   at the same moment as a Trados or memoQ save can lose one of them. Step 1 gives
   Sidekick the same lock for both files.
6. **Workbench's error messages still name `api_keys.txt`**, a file it has not used
   since keys moved into `settings.json`.
7. **Workbench's `BUILD_MACOS.md` still describes ad-hoc signing.** The release build is
   `build_macos_signed.sh`, which signs with a Developer ID and notarises. The first
   version of this note took its "unsigned" premise from the former (§12, decision 3).

---

## 2. The rule

> **The data folder never holds a usable key. A key is stored only in a form that works
> for one Windows account (or one Mac login), outside the data folder.**
>
> **A key that cannot be unlocked is reported as such, by name, with what to do. It is
> never shown as an empty box and never sent to a provider as a blank or wrong key.**

**Why outside the data folder, not encrypted where it is.** A locked key can be opened
only by the account that locked it. Inside a data folder shared by two PCs, each PC
would lock the key its own way, the folder would carry that to the other PC, and the
other PC could no longer open it: the two would take turns asking for the key. That is
exactly what the GroupShare password does today (§1, "Found along the way", item 3). Kept in the Windows
profile instead, each PC has its own copy, and a roaming profile carries it to every PC
where the same sign-in works.

**How Windows does it (DPAPI, "current user").** Windows encrypts with a key of the
user's own, which it keeps in `%APPDATA%\Microsoft\Protect\<SID>\`, unlocked by the
user's password. That folder is in the *roaming* part of the profile, which is why the
locked keys go in `%APPDATA%` too: where Windows' key travels, ours travels with it.

- **The user changes their own password:** Windows re-locks its key with the new
  password. Nothing changes.
- **A domain account is reset by IT:** a domain-joined PC backs up the user's key to a
  domain controller, so it can be recovered after a reset (Microsoft's Event 4692
  documentation). Nothing changes.
- **An administrator resets a local account's password:** Windows cannot unlock its key
  without the old password. Everything locked with it, ours included, becomes
  unreadable, with error 0x8009000B, "Key not valid for use in specified state".
- **A Microsoft account or Entra ID (work) account reset online:** not settled by the
  documentation found. To be checked (§8). Either way it lands on the same handled
  path.

**Why a file and not Windows Credential Manager.** Credential Manager is DPAPI
underneath, but it can be restricted by policy on managed PCs, and its structure is
awkward to call from AutoHotkey. A DPAPI file is what the GroupShare password already
uses, it takes two calls from any language, and the products already know how to lock
and replace a key file safely.

**What the rule does not cover.** A program running under the user's own account can
unlock the keys without a prompt, as it can on any desktop. And copies already made –
backups, sync history, the Recycle Bin – are out of reach. §6 covers replacing keys.

This is encryption at rest using the operating system's own facility, which is the
example the EU Cyber Resilience Act gives for protecting stored secrets (obligations
from 11 Dec 2027).

---

## 3. Storage

### Windows: one locked file per Windows account

`%APPDATA%\Supervertaler\api-keys.locked.json` – beside `config.json`, the pointer every
product already reads to find the data root. For Michael:
`C:\Users\mbeijer\AppData\Roaming\Supervertaler\api-keys.locked.json`.

Same flat shape and provider ids as `api-keys.json`, so the existing parsers (core's
regex, Sidekick's `Jxon_Load`, Python's `json`) read it unchanged. Each value is the key
locked by Windows, in base64:

```json
{
  "_comment": "Supervertaler API keys, locked by Windows to this Windows account. They cannot be read on another computer or by another account. Change them in any product's settings.",
  "claude": "AQAAANCMnd8BFdERjHoAwE/Cl+sBAAAA…",
  "deepl": "AQAAANCMnd8BFdERjHoAwE/Cl+sBAAAA…",
  "trados:custom_openai:Acme server": "AQAAANCMnd8BFdERjHoAwE/Cl+sBAAAA…"
}
```

The contract every implementation must keep identical, or a key locked by one product
will not open in another:

- **What is locked:** the key, trimmed, as UTF-8 bytes – no byte-order mark, no
  terminating zero.
- **How:** `CryptProtectData`, current-user scope, flag `CRYPTPROTECT_UI_FORBIDDEN`
  (never a prompt), no description, **no extra entropy**. An entropy value would be
  public in these repositories and would add nothing.
- **Stored as:** standard base64 with padding, no line breaks.
- **Ids:** the provider ids already in `api-keys.json`, with the same aliases
  (`anthropic` → `claude`, `custom` → `custom_openai`). A product's private keys – a named
  OpenAI-compatible profile in Trados or Workbench – get a prefixed id
  (`trados:custom_openai:<profile name>`, `workbench:custom_openai:<profile name>`). The
  existing parser rejects `"` and `\` in an id, so those are dropped from profile names
  when forming one. Ids are case-insensitive, as now.
- **Ids starting with `_` are ignored**, and **every product keeps entries it does not
  know** when it rewrites the file: Trados must not drop Sidekick's DeepL key.
- **No format version.** The file name is the version. A different format later gets a
  different name.

**Writing** follows `ApiKeyStore.Update` exactly: one read-modify-write under an
exclusive open that shares only delete, the new file written beside the old one and
renamed over it (`AtomicFile`), retried for up to a second if another product holds it.
The file is the old keys or the new ones, never neither. Abandoned temporary files are
swept as now.

**Reading** gives each key one of three answers: **present**, **absent**, or
**unreadable** (the file has an entry, but Windows refuses to unlock it). The Windows
error code goes to the log, and the message is the same whatever the cause: the
product cannot reliably tell a password reset from a file copied from elsewhere, and the
user's remedy is the same.

- **An unreadable entry is kept** until the user enters a new key for that provider,
  which replaces it. Some causes are temporary (a profile loaded oddly, a domain
  controller not yet reachable after a reset), and deleting the entry would destroy a key
  that would have come back.
- **A damaged file** (not valid JSON) makes every lookup "unreadable", with a message
  naming the file. At the next write it is renamed aside to
  `api-keys.locked.damaged-<yyyyMMdd-HHmmss>.json`, never overwritten. It holds only
  locked values, so keeping it costs nothing and keeps the evidence.
- **No in-memory cache.** Unlocking one key should take around a millisecond (to be
  measured in step 1), and callers resolve a key once per action or batch run. A cache
  would be state that can go stale when another product changes a key.

**Scale:** one entry per provider and profile – about fifteen today, never thousands –
and one lookup per AI action or batch run. Designed for the same at 100 times the usage:
the lookup count grows with actions, not with segments.

### Mac: the Keychain (Workbench)

Through the `keyring` package (MIT licence; macOS backend only): **one** Keychain item,
service `Supervertaler`, account `api-keys`, holding the same JSON map with plain
values. keyring (25.6.0, read 30 Oct 2026) calls Apple's Security framework from inside
Workbench's own process – `SecItemCopyMatching`, `SecItemAdd`, `SecItemDelete` – on the
login keychain, so macOS sees **the program running Workbench** as the one asking.

**Who macOS asks about.** The login keychain records with each item the app that
created it, by the app's *designated requirement*: for a Developer ID–signed app, its
bundle identifier and the developer's Team ID. A program that meets the requirement
reads the item without a question; any other gets the "allow?" dialog (Apple's Code
Signing Guide and TN2206; Apple DTS in forum thread 654410, §11).

- **The .dmg** is signed with Michael's Developer ID and notarised by
  `build_macos_signed.sh`, with bundle identifier `com.michaelbeijer.supervertaler` and
  no custom requirement. Every update with the same identifier and Team ID meets the
  same requirement, so **no question – at first use or after any update.** A renewed
  certificate keeps the Team ID and should change nothing; that is inferred from the
  requirement's shape and checked on every release (§8). A different Team ID or
  identifier would make every Mac user answer once.
- **pip or source** (`pip install supervertaler`): macOS sees the Python interpreter, not
  Workbench. So other scripts run by that Python read the item without a question – no
  worse than Windows, where any program under the user's account can unlock the keys
  (§2) – and whether a Python update brings the question back depends on how that
  Python is signed. Since v1.10.351 (16 Jul 2026), the last release with a .dmg, Mac
  users who stayed current run Workbench this way, so on many Macs the item will first
  be created by Python.
- **Moving between the two** costs one question, which "Always Allow" answers for good.
  One item rather than one per provider is what keeps it to one question, not one per
  key.

**A save re-creates the item.** keyring saves by deleting the item and adding a new one,
so the item then belongs to whichever program saved it (someone alternating between pip
and the .dmg, saving keys in both, is asked again each time). And if Workbench is killed
between the delete and the add, every key is gone: in step 1 the next start's sync
restores them from the plain file, in step 2 nothing would. So Workbench saves the way
`AtomicFile` writes a file: the new map first into a second item, `api-keys.new`, then the
main item, then the second item is deleted. A read that finds no main item uses
`api-keys.new`.

**One open risk on current macOS.** Apple forum thread 844097 reports repeated keychain
prompts after upgrading a Developer ID–signed app on macOS 26.6, put down to a securityd
fault Apple has filed and, at its latest reply, not fixed. The app there used the older
`SecKeychain…` calls, which keyring does not. The per-release Mac check (§8) runs on the
newest macOS.

Failure path: a frozen PyInstaller build can end up with no working keyring backend
(keyring finds its backends through entry points, which freezing can lose). Workbench
then keeps the plain copy, as today, and says so once (§7, M7). The macOS build must be
checked for this on every release (§8).

### Linux (Workbench run from source)

`keyring`'s Secret Service backend where one is running. Otherwise the plain copy stays
and Workbench says so once, as on a Mac without a Keychain. No Linux build ships, so
nothing more.

---

## 4. How each product does it

### Core (Trados and memoQ)

- `ApiKeyStore` keeps its public surface (`Get`, `Set`, `MigrateFrom`, `CheckShape`,
  `FilePath`), so the fifteen Trados call sites and memoQ's `ApiKeys` do not change. It
  gains `Status(provider)` (present, absent, unreadable) and one method that returns the
  sentence a product shows when a key is missing or unreadable (§7), so every product and
  every call site says the same thing.
- `DpapiSecret` gains a variant of `Unprotect` that reports failure and the Windows
  error code, instead of returning "" for both "nothing" and "refused".
- The locked file's path can be redirected for tests, the way `SupervertalerPaths.Set`
  redirects the data root. **Without that, the existing tests would write the user's
  real locked file**: they redirect only the data root, and this file lives in
  `%APPDATA%`.
- `LlmClient.ResolveApiKey`: locked store per the step rules (§5). Its last fallback,
  Workbench's plain `settings.json`, is removed in step 2.

### Trados

- At start-up (where `SettingsService.Current` calls `MigrateFrom` today): the step-1
  sync, later the step-2 import (§5).
- AI Settings: each provider's key box shows the key, or the unreadable message for that
  provider. `WarnIfKeysUnreadable` goes; its job is done per provider by `Status`.
- OpenAI-compatible profiles: the key is also written to
  `trados:custom_openai:<profile name>` in step 1, and only there in step 2. Renaming a
  profile moves its entry.
- Step 2: stops writing `aiSettings.apiKeys`, clears it after the import, and clears
  `customOpenAiProfiles[].apiKey`.
- **GroupShare password (decision 5)**, a separate small change after step 1: stored in
  the same locked file as `trados:groupshare:<server address>`; the user name stays in
  `settings.json`. Read: the locked file first, else today's `passwordProtected` if
  this PC can read it, which is then copied into the locked file. An unreadable password
  gets M1 and M2 (§7) – never a blank box, never an empty password sent to the server.
  Saves write the locked file and, until step 2, `passwordProtected` too, for an older
  Trados; step 2 clears it. Because each PC reads its own locked copy first, two PCs
  sharing a data folder stop taking turns asking for it.

### memoQ

- The sync or import runs inside `ApiKeys.EnsureMigrated`, which both the plugin and the
  prompt editor already pass through.
- The options form and the prompt editor's settings form show the unreadable message per
  provider. The engine's error (via `EngineContext.ApiKey`) uses core's sentence instead
  of letting a blank key reach the provider.
- Step 2: stops writing `apikey` and seeding `apikey.memoq` in `shared.txt`, and clears
  both. memoQ's own encrypted copy (#6) is imported into the locked file, so the prompt
  editor, which cannot read memoQ's resource, still finds it.
- `tools\apikeys-test.ps1` already asserts that the harness never touches the real key
  file. It gains the same assertion for the locked file.

### Sidekick (AutoHotkey)

`lib\sharedkeys.ahk` gains lock and unlock functions calling Windows directly through
`DllCall`, in `crypt32.dll`: `CryptProtectData` and `CryptUnprotectData`, with
`CryptBinaryToStringW` and `CryptStringToBinaryW` for base64 (flags
`CRYPT_STRING_BASE64 | CRYPT_STRING_NOCRLF`), so even base64 is Windows' own. Each output
buffer is freed with `LocalFree`. Where it goes wrong if done carelessly:

- **The `DATA_BLOB` layout** is a 4-byte length and a pointer: 16 bytes with padding on
  64-bit AutoHotkey, 8 on 32-bit. Build it with `A_PtrSize`, never a fixed size.
- **The byte count must exclude the terminating zero** that `StrPut` counts. Locking one
  byte too many gives a key with a stray NUL that core reads back as a different key.
  The cross-product test (§8) exists for this.
- **The lock.** Both files are opened the way core opens them – exclusive, sharing only
  delete – for the read-modify-write, retried for up to a second, and replaced by
  rename as core does (try while holding; if the volume refuses, let go and try once
  more). A read that meets a held file waits and retries rather than reporting "absent".
- Messages appear in the providers window and wherever an action needs a key.
- Step 2: blanks the `[Keys]` values in `settings.ini` after importing them, and imports
  and deletes `ChatGptAPI.ini`. Machine-translation keys are covered like the rest:
  they cost money too.

### Workbench (Python)

- **First, one reader.** The four readers (§1) are funnelled through one function in
  `modules/llm_clients.py` before anything else changes. Changing four in step is how
  one gets missed.
- **Windows:** `ctypes` calls to `CryptProtectData` and `CryptUnprotectData` – no new
  dependency, and the same file and contract as the plugins. The lock uses
  `CreateFileW` through `ctypes` with the same sharing as core, because Python's own
  `open` shares read and write and so would not exclude the other products.
- **Mac and Linux:** `keyring`, as §3.
- `_save_unified_settings` rewrites the whole `settings.json`, so in step 2 the
  `api_keys` section is dropped on load and never written back, and
  `custom_openai_profiles[].api_key` moves to `workbench:custom_openai:<profile name>`
  (written there as well from step 1).
- `batch_offload`'s `settingsPath` route reads the locked store through the same
  function. A key passed in a job file as `apiKey` is the caller's choice and stays.
- Workbench **joins the shared keys** (decision 1): one key per provider for all four
  products. At its first step-1 start it adds its own keys where the shared store has
  none, never overwriting – the rule `MigrateFrom` already follows. Where its own key
  differs, the shared one wins and M8 (§7) names those providers, once.
- The messages that name `api_keys.txt` are replaced by core's sentences (§7).

### Python core

`supervertaler_core.llm.load_api_keys` is a copy of Workbench's old reader. If nothing
else uses it now that Otto is retired, it is removed rather than ported (`LLMClient`
already takes the key as an argument). Otherwise it calls Workbench's single reader.

---

## 5. Rollout in two steps

**Step 0** is every release in the field today. **Step 1** adds the locked file and keeps
the plain one. **Step 2** removes the plain copies. "Plain file" below is the shared
`<data root>\settings\api-keys.json`. The product-private plain copies (#3, #5, #7, #8,
#9 in §1) follow the same steps inside their own product.

### What each step does with a key X

| | reads X | saves X | removes X |
|---|---|---|---|
| **Step 0** (today) | plain | plain | plain |
| **Step 1** | plain if it has X, else locked | plain, then locked | plain, then locked |
| **Step 2** | locked if it holds a readable X, else plain | removes X from plain if the plain file exists, then locked | plain, then locked |

A save counts as done when the file that decides is written: the plain file in step 1
(a failed locked write is logged, and the next start's sync repeats it), the locked file
in step 2.

*As built in core (§13, step 2, decision 1), a step-2 save does these in the other order:
it holds the plain file, locks the key, and then takes the key out of the plain file. The
order in the table would cost a key whenever the locked file cannot be written.*

**At start-up:**

- **Step 1 sync:** each key in the plain file is copied into the locked file where the
  locked file lacks it or holds something else. It **adds and replaces, never removes**:
  a damaged or half-written plain file must not be able to empty the locked one.
- **Step 2 import:** with the plain file held exclusively throughout, each of its keys is
  locked (replacing what is there – the plain file is something somebody put there, so
  it is newer), read back and compared, and only when **every** key has been locked and
  verified is the plain file deleted, while still held, as `ApiKeyStore` already deletes
  an empty file. If any key fails, the plain file stays, the product keeps reading that
  key from it, and the user is told (§7, M5). Keys are never deleted before they have
  been saved somewhere else.

**One ordering rule: the plain file first, then the locked file.** Each file is locked
only while it is written, and the two are never held together – except by the import,
which takes the plain file first. One order everywhere means no two products can each
wait for the other. And it makes a crash between the two writes harmless:

- Step 1 saving K2 dies after the plain file: plain K2, locked K1. Reads take plain (K2),
  and the next sync copies K2 into the locked file.
- Step 2 saving K2 dies after removing X from the plain file: locked still K1. The save
  is lost, visibly – the box shows K1 – and is redone. Nothing stale overwrites a newer
  key.

### Walking through mixed versions

| Situation | Result |
|---|---|
| Step 1 next to step 1, same PC | Same as today: the plain file decides. |
| Step 0 saves a key, step 1 reads | Step 1 reads plain first: sees it. |
| Step 1 saves, step 0 reads | Step 1 wrote the plain file too: seen. |
| Step 2 has imported (plain file gone), step 1 reads | Plain has nothing, so step 1 reads the locked file, which the import filled. |
| Step 1 saves after the import | It recreates the plain file with that one key. Step 1 reads plain for that key and locked for the rest; step 2 reads locked, which step 1 also wrote. The next step-2 start imports it and deletes the file again. |
| Step 2 saves while a step-1 product's plain file exists | Step 2 removes X from the plain file, so step 1 falls through to the locked file and sees the new key. |
| Two PCs, synced data folder, both step 1 | Plain file decides, as today. Each PC's sync builds its own locked copy: this is what makes step 2 painless for two-PC users. |
| Two PCs, one at step 2 | Its import deletes the plain file; the sync service deletes it on the other PC, whose step-1 products read their locked copy built earlier. |
| **Step 0 next to step 2** | Not covered. A product left at step 0 cannot see keys saved by a step-2 product, and a step-2 product sees a step-0 save only after its next start. This is why step 2 waits until all four products have shipped step 1 and users have had time to update (decision 2). |
| **Downgrade past step 2** | A product rolled back to step 0 after the plain copies are gone finds no key and asks for it. Said in the step-2 release notes. |

**Known, accepted:** a key deleted in a step-0 product while a step-1 product is in use
comes back from the locked file, because the sync never removes. It is rare (deleting a
key in a product you have not updated, during the step-1 months) and visible, and it
is the price of the sync never being able to wipe the locked file.

### What happens to the existing plain copies

| Copy | Step 1 | Step 2 |
|---|---|---|
| `<data root>\settings\api-keys.json` | kept and written, as now | imported, verified, **deleted** |
| Trados `aiSettings.apiKeys` (locked, in the data folder) | kept | imported once, cleared, no longer written |
| Trados `customOpenAiProfiles[].apiKey` | kept and written | moved to the locked file, cleared |
| memoQ `shared.txt` `apikey`, `apikey.memoq` | kept | imported, cleared, no longer written |
| Sidekick `settings.ini` `[Keys]`, `ChatGptAPI.ini` | kept and written | imported; `[Keys]` blanked, `ChatGptAPI.ini` deleted |
| Workbench `settings.json` `api_keys`, profile `api_key` | kept and written | imported, removed from the file |
| Workbench `api_keys.txt` (any of the five places) | read as now | imported, deleted |
| Trados `groupShareServers[].passwordProtected` (locked, in the data folder) | kept; after the GroupShare change, a fallback that is still written | cleared, no longer written |

Deleted means deleted, not moved to the Recycle Bin, which would keep the plain text, and
not overwritten first, which means nothing on an SSD or in a synced folder's history.
The company-key route is the same import: a plain `api-keys.json` placed in
`<data root>\settings\` at any time after step 2 is picked up at the next start, locked
and removed. So is a key typed into that file by hand, which keeps the "paste a line
into a text file" way of replacing a key open.

### What goes in which release

- **Step 1, per product:** the locked store, the sync, the messages, and the fixes in
  §1 that step 1 touches (doc comments, Sidekick's lock, Workbench's single reader,
  Trados's warning). Order: core first (one core worker), then Trados and memoQ (one
  core version), Sidekick, Workbench for Windows and Mac. The Help pages in the same
  round (§10).
- **Before the Workbench step-1 Mac build:** confirm that Michael's Apple Developer
  membership is paid. Notarising needs an active membership; without one, a new .dmg is
  one macOS warns about. Renewing under the same Team ID changes nothing for the
  Keychain (§3). The step-1 Mac release ships as a signed, notarised .dmg again.
- **GroupShare password:** its own small Trados release after step 1 (§4, decision 5).
- **Step 2, all products:** the import, the removal of the plain copies, the end of
  core's Workbench fallback. Ships eight weeks after the last of the four step-1
  releases (decision 2). The step-2 release notes carry the replace-your-key advice (§6)
  and the downgrade note.

The Mac follows the same two steps, although only Workbench runs there: the same rules
everywhere are easier to keep right than a Mac shortcut.

---

## 6. Replacing (rotating) keys

**When.** A key should be replaced if, while it was stored in plain text (Trados since
18.20.187 of 6 Sep 2026, memoQ and Sidekick since they adopted the same file, Workbench
always), the data folder was:

- synced to a cloud or NAS service that anyone else can open, or
- shared with colleagues, or placed on a network drive others can read, or
- copied to anyone else – a support zip, a backup held by someone else, a disposed or
  repaired computer.

A data folder that only ever lived on the user's own computer and own backups needs
nothing.

**Not before step 2.** Until the plain copies go, a new key is written to the plain file
as well and travels the same way. The advice goes out with step 2.

**How.** Create a new key in the provider's console, paste it into any Supervertaler
product, then delete the old key in the provider's console. The last part is what makes
old copies worthless.

**Where users are told:** the step-2 release notes, a Help page on API keys (§10), and
one sentence in the import notice (M4) pointing to it (decision 4).

---

## 7. Messages users see

Every message names the provider, says what happened in plain words, and says what to
do. `<Settings>` is each product's own place: AI Settings (Trados), Supervertaler
options (memoQ), AI providers & keys (Sidekick), Settings → AI (Workbench).

**M1 – unreadable key, in settings, beside that provider's key box:**
> Your Anthropic key can't be read on this computer – it was saved under another Windows
> sign-in, or your Windows password was reset. Paste the key in again; nothing else is
> affected.

**M2 – unreadable key when an action needs it** (instead of calling the provider):
> Can't use your Anthropic key – it can't be read on this computer (saved under another
> Windows sign-in, or your Windows password was reset). Paste it in again in <Settings>.

The GroupShare password gets the same two messages, naming the server: "Your GroupShare
password for <server> can't be read on this computer – …", and nothing is sent to the
server until it is entered again.

**M3 – a fixed line under the key box:**
> Saved on this computer only, locked to your Windows sign-in.

(Mac: "Saved in your Mac's Keychain.")

**M4 – after an import** (once, in the settings window and the log, never a pop-up – with
a product still at step 1 it can recur). Rewritten on 29 Dec 2026 after the first test
by hand: a user does not know a new system was introduced, so the notice says that
first, and what it means, before it suggests replacing a key. Final wording, approved by
Michael, with every other outcome of the import in the same voice, in §13 point 21. In
short:
> **New: your API keys are now stored more safely.**
> Until now they were also kept as readable text in your Supervertaler data folder. They
> are now kept only on this computer, encrypted and locked to your Windows sign-in. Your 8 keys were
> moved and the old file was removed. Nothing changes in how you work.
>
> If your data folder has ever been synced, shared or copied to another computer or a
> cloud service, the old file may still exist there, so it is worth replacing those keys
> at the provider. [Why, and how to do it](https://docs.supervertaler.com/api-keys#your-keys-were-moved)

**M5 – an import that failed:**
> **Your API keys could not be moved to safer storage.**
> They are still kept as readable text in D:\Supervertaler\settings\api-keys.json and are
> still used from there, so nothing changes for now. Supervertaler tries again at its
> next start. Reason: <reason>.

**M6 – a damaged locked file:**
> The file holding your locked API keys was damaged and has been set aside as
> <path>. Please paste your keys in again.

**M7 – no Keychain (Mac) or secret store (Linux):**
> Your Mac's Keychain isn't available to Supervertaler, so your keys stay in
> Supervertaler's settings file as before.

**M8 – Workbench's first step-1 start, where its own key differed from the shared one**
(once, in the status line and the log):
> Workbench now uses the same API keys as Supervertaler for Trados, memoQ and Sidekick.
> Your Workbench key for OpenAI was different; the shared one is used from now on.

A missing key that was never there keeps today's wording ("No API key set for
Anthropic…"). Only an unreadable one gets M1 or M2. Telling the two apart is the point of
the three answers in §3.

---

## 8. Tests

### Offline, core (`tests\`, run without Trados or memoQ)

All against a temporary data root and a temporary locked-file path; never the user's.

1. **Round trip:** save, read back, and assert the key's text appears nowhere in the
   locked file, in UTF-8 or UTF-16.
2. **Unreadable entry, made for real:** a value locked *with* an entropy value, so
   `CryptUnprotectData` without it refuses. Plus one with a flipped byte. Assert:
   status unreadable, `Get` null, the message is M1 or M2, the entry is still in the
   file afterwards, and saving a new key replaces it.
3. **The state table.** Every combination of plain file (absent, has K1, has K2,
   damaged, empty) and locked file (absent, K1, K2, unreadable entry, damaged), for
   step 1 and for step 2: what a read returns, and what the files hold after the sync
   or import. This one table is the mixed-version test and the crash test – a crash
   between two writes is just one of these states – and it asserts the key each state
   yields, not how many keys there are.
4. **The sync never removes:** a damaged or empty plain file leaves the locked file
   untouched.
5. **Import failure:** the locked file held exclusively by the test so the write fails.
   The plain file must stay, the key must still be read from it, and M5 must be the
   report.
6. **Half-written files:** a truncated locked file is damaged, set aside at the next
   write, and reported with M6; an abandoned temporary file is swept and the real file is
   intact.
7. **Unknown entries survive:** a `deepl` entry and a `workbench:custom_openai:…` entry
   are still there after core rewrites the file.
8. **Two writers at once:** two processes saving different keys at the same moment, both
   kept – as `ApiKeyStoreTests` already does for the plain file, using its child-process
   helper.
9. **No blank key reaches a provider:** `ResolveApiKey` with an unreadable entry gives
   the caller M2, not an empty string.

### Offline, across the three languages

A PowerShell script, run with `-File`, in which Sidekick's functions lock a key into a
temporary locked file, Python's do the same with another, and core reads both – then the
other way round. Each implementation's lock and unlock functions take the file path as a
parameter, so the test needs no switch in any product. This catches the encoding and
`DATA_BLOB` mistakes of §4, which no single-language test can.

### Offline, products

- memoQ `tools\apikeys-test.ps1`: the real locked file is byte-identical before and after
  a harness run, as it already asserts for the plain file.
- Trados: the offline `.dev` tests cover the start-up sync and import against a
  temporary data root. With the GroupShare change: an unreadable password gives the
  message and no request goes out with an empty password.
- Workbench: unit tests for the Windows functions (round trip, unreadable, damaged,
  lock), and `keyring` with its in-memory backend for the Mac logic – including a save
  stopped after the main item is deleted, after which the keys still read from
  `api-keys.new`. And M8 when Workbench's own key differs from the shared one.

### Once, by hand, on real systems

- **Local password reset** (Michael can do this in ten minutes): create a spare local
  Windows account, sign in, paste a made-up key, reset that account's password from
  Michael's administrator account, sign in again, and see M1 – not an empty box, not a
  401.
- **Roaming profile on a domain:** a tester in an office with roaming profiles enters a
  key on one PC and uses it on another. Before step 2.
- **Citrix or FSLogix:** a tester, same check across two sessions.
- **Microsoft account or Entra ID online reset:** what happens, so the Help page can say
  it plainly.
- **Mac, every release, on the newest macOS:** the frozen build finds the Keychain
  backend; `codesign -d -r-` gives the same designated requirement as the previous
  build; and updating from the previous build brings no "allow?" at all. Once: a key
  saved by the pip version, then read by the .dmg, asks exactly once.
- **32- and 64-bit Studio:** a key saved in Studio 2024 is read in Studio 2026. The
  format does not depend on bitness, but both are installed side by side and it costs a
  minute.

---

## 9. Not in this plan

- No setting to turn locking off, and no "export keys" feature. Nobody has asked for
  either, and the import route covers the company key and hand editing.
- Nothing against programs running under the user's own account (§2).
- No change to memoQ's own encrypted key store (#6).
- The GroupShare password is not in the step-1 releases. It follows as its own small
  Trados change (§4, decision 5).

---

## 10. For the Help pages (later)

Pages that name `api-keys.json` today: `trados\settings\ai-settings.md`,
`memoq\getting-started.md`, `memoq\prompt-editor.md`, `sidekick\installation.md`,
`sidekick\settings.md`, and Workbench's `get-started/api-keys` page. Each needs:

- where keys are kept now, and that the data folder no longer holds them;
- "once per computer and Windows account", and why;
- what the "can't be read" message means and what to do;
- the company-key route (drop `api-keys.json` into the settings folder);
- when to replace a key (§6), in step 2;
- on a Mac, the one Keychain question when moving between the pip version and the .dmg;
- on the Trados GroupShare settings page, when that change ships: the password is kept
  the same way, and what "can't be read" means there.

---

## 11. Sources

- Microsoft, Event 4692 "Backup of data protection master key was attempted":
  domain-joined PCs back up the user's DPAPI key to a domain controller so secrets
  survive a password reset –
  https://learn.microsoft.com/en-us/previous-versions/windows/it-pro/windows-10/security/threat-protection/auditing/event-4692
- ESET knowledge base, error 0x8009000B after an administrator reset a local password
  in Computer Management –
  https://techcenter.eset.nl/en/kb/articles/error-after-resetting-user-password-in-windows-computer-management
- Apple, Keychain Access user guide, on "Always Allow" –
  https://support.apple.com/guide/keychain-access/kyca17140/mac
- Apple, Code Signing Guide, "Code Signing Tasks": Keychain Services does not tell older
  and newer versions apart when both are signed with the same identifier and designated
  requirement –
  https://developer.apple.com/library/archive/documentation/Security/Conceptual/CodeSigningGuide/Procedures/Procedures.html
- Apple, TN2206 "macOS Code Signing In Depth": the designated requirement is how updates
  are recognised; a keychain item trusts the app that created it –
  https://developer.apple.com/library/archive/technotes/tn2206/_index.html
- Apple Developer Forums, thread 654410 (Apple DTS): a Developer ID designated
  requirement names the identifier and the Team ID, not one certificate; a changed
  requirement counts as different code – https://developer.apple.com/forums/thread/654410
- Apple Developer Forums, thread 844097: repeated keychain prompts after an app upgrade
  on macOS 26.6, a securityd fault not fixed at the latest reply –
  https://developer.apple.com/forums/thread/844097
- keyring 25.6.0, `keyring/backends/macOS/api.py`: in-process `SecItem…` calls; a save
  deletes the item and adds a new one – https://github.com/jaraco/keyring
- keyring issue #619, a program whose signature changes must be allowed again, per
  Keychain item (the pip case) – https://github.com/jaraco/keyring/issues/619

---

## 12. Decisions taken (30 Oct 2026)

Put to Michael one at a time; his answers of 30 Oct 2026, in his words. The plan above
already follows them.

1. **Workbench joins the shared keys?** *Decided: yes – one key per provider for all four
   products; where Workbench's own key differs, the shared one wins and Workbench says
   once which ones changed (M8).* "Yes, share them."

2. **How long between step 1 and step 2?** *Decided: step 2 comes eight weeks after the
   last of the four step-1 releases* – well before the CRA date of 11 Dec 2027.
   "Eight weeks."

3. **Mac: the Keychain question after each Workbench update.** *Premise corrected, so no
   choice was needed.* The first version of this note took the Mac build to be unsigned
   (§1, item 7) and offered ways to live with a question after every update. Michael:
   "I'm pretty sure I went through all the trouble and that it is code signed." It is:
   the README says the .dmg is "Code-signed and Apple-notarised", and
   `build_macos_signed.sh` signs with a Developer ID Application certificate and
   notarises. So, as long as Mac builds stay Developer ID–signed, macOS asks nothing
   after updates – checked against Apple's documentation, §3. What remains: one question
   when moving between the pip version and the .dmg, and confirming the Apple Developer
   membership is paid before the Workbench step-1 Mac build (§5).

4. **How loudly to advise replacing keys?** *Decided: the one sentence goes in the import
   notice (M4) as well as the step-2 release notes and the Help page.* "Yes, in the
   notice too."

5. **The GroupShare password the same way?** *Decided: yes – into the same locked file,
   with the same "can't be read" messages, as a separate small Trados change after step
   1 (§4).* "Yes, same way."

---

## 13. In core, as built

Step 1 first, as it was built on 30 Oct 2026; then step 2, built on 29 Dec 2026, which
replaces parts of it. A product worker building step 2 reads the step-2 part.

### Step 1 (30 Oct 2026)

Core branch `api-key-lock-step1`. What the product workers call, and what was decided
where the plan above is silent.

**API** (`ApiKeyStore`, unchanged surface plus):

- `Status(id)` – `ApiKeyStatus.Present`, `Absent` or `Unreadable`, by the step-1 read rule.
  `Get(id)` returns null for both absent and unreadable.
- `MissingKeyMessage(id, settingsPlace)` – M2, or "No API key set for Anthropic. Add one in
  AI Settings." when there is none; null when the key is there. `UnreadableKeyNote(id)` – M1,
  or null. `LockedKeyLine` – M3.
- `SyncLocked()` – the step-1 start-up sync. Returns `Locked` (count), `Failed`, and
  `Notice` (M6, when a damaged locked file was set aside). Call it once per start, after
  `MigrateFrom`.
- `LockedFilePath`; `Log` (wire it to the product's log: Windows error codes, set-asides,
  failed locked writes; never a key).
- `PrivateId(product, kind, name)` – `trados:custom_openai:Acme server`. An id with a colon
  lives in the locked file only; `Get`/`Set`/`Status` take it like any other id.
- `LlmClient.ResolveApiKey(id, localKeys, settingsPlace, out problem)` – null plus the
  sentence to show. The old two-argument overload still compiles and returns null, never a
  blank or fallback key, for an unreadable one; a call site has to use the new overload (or
  `MissingKeyMessage`) for the user to see M2.
- `DpapiSecret.TryUnprotect(value, out plain, out windowsError)`.
- Test-only, internal: `ApiKeyStore.RedirectLockedFile(path)` and `DefaultLockedFilePath`.
  **Any test or harness that redirects the data root and then saves a key or runs the sync
  must also redirect the locked file**, or it writes the user's real one – and the sync
  replaces entries there. memoQ's `tools\apikeys-test.ps1` section 4 is such a harness.

**Decided while building:**

1. **The sync holds the plain file** (others may read it, not write it) until the locked
   file is written. §5 says the two files are held together only by the import; without
   it, a sync at one product's start could overwrite in the locked file a key another
   product saved a moment before. Same order as everywhere – plain first – so no deadlock;
   tested with a saver and a syncer racing.
2. **An empty save never removes a locked entry this account cannot unlock.** Settings
   dialogs save every box on OK, and that box was empty because the key could not be read.
   It stays until a new key replaces it (§3).
3. **A removal counts only when both files are written**; a save counts when the plain file
   is (§5). A key left in the locked file would still be read.
4. **`MigrateFrom` never adds a key either file holds, and adds nothing past a damaged or
   unopenable locked file.** Otherwise, after a step-2 import, a step-1 Trados start would
   put its older copy back in the plain file, which step 1 reads first, and the sync would
   lock it over the newer key.
5. **An unreadable shared key ends `ResolveApiKey`'s search**: the plugin's own copy or
   Workbench's may be older, and the provider would answer "invalid key".
6. **A locked file that cannot be opened after waiting a second is "unreadable"**, not
   absent, with its own sentence ("could not be opened … Try again in a moment."). So is a
   damaged one ("is damaged: <path>"). Neither wording is in §7.
7. **A damaged file is copied aside, not renamed**: its exact bytes go to
   `api-keys.locked.damaged-<yyyyMMdd-HHmmss>.json` (local time) while the file is still
   held, then the file is replaced in one step. A rename would leave a moment with no file,
   in which another product could create one and lose a write.
8. **Strict JSON with `JavaScriptSerializer`** (framework assembly System.Web.Extensions,
   now referenced in `Supervertaler.Core.props`). The framework's other reader,
   `JsonReaderWriterFactory`, accepts a truncated file (`{"claude": "…",` parses), so it
   cannot tell damage. A 0-byte or blank file counts as no entries; a blank value or one
   that unlocks to "" counts as no key.
9. **Ids are kept as spelt** when core rewrites the file (lookups ignore case); ids starting
   with `_` are dropped on rewrite, as in the plain file.
10. **Error codes seen offline:** 0x8007000D (invalid data) both for a value locked with an
    entropy and for a flipped byte. 0x8009000B is the password-reset case, for the manual
    check in §8.

**Measured** (core tests, this PC): one unlock 0.27 ms; one whole lookup from the locked
file (read, parse, unlock) 0.8 ms; a start-up sync of 15 keys with nothing to change 6–8 ms.

**Not built here:** step 2 (import, M4, M5, test 5, the step-2 half of the state table),
the cross-language script (§8), the GroupShare password, and all product changes in §4.
M6 says "Please paste your keys in again" although in step 1 the sync restores every key
the plain file still has; worth a softer step-1 wording when a product first shows it.

### Step 2 (29 Dec 2026)

Core branch `api-key-lock-step2`, cut from core main d7d6f84. Core only: the products'
own plain copies (§5, "What happens to the existing plain copies") are each product's
step 2.

**What core does now**

- **Saving** writes the locked file and nothing else. Core never creates the plain file
  and never writes a key into it.
- **Reading** takes the locked file's key when this Windows account can unlock one, else
  the key in a plain file that is still there (§5). So a key whose import has not
  happened yet, or failed, still works.
- **At start-up**, `ImportPlainFile()` locks every key in the plain file, reads each one
  back from the locked file on disk, and only when every key has come back deletes the
  plain file – deleted outright: not the Recycle Bin, no overwrite pass – through the
  same open handle that read it, so the file deleted is the file read. A plain file
  that appears later (a company's key file, a key typed by hand, a save by a product
  still at step 1) is taken the same way at the next start.
- **`LlmClient.ResolveApiKey`** no longer reads Workbench's `settings.json`. Its order is
  the shared keys, then the plugin's own keys (until the plugin has cleared them).

**API, for the product workers**

- `SyncLocked()` and `LockedKeySync` are gone. Call `ImportPlainFile()` once per start
  where `SyncLocked()` was called, then `MigrateFrom`. It returns a `PlainKeyImport`:
  `Imported` (keys locked and read back), `Failed` (the plain file is still there; no key
  was lost; the next start tries again) and `Notice` (the sentence for the settings
  window's status line: M4, M5, M6 or one of the two new ones below; null when there was
  nothing to import; already logged). A product that still calls `SyncLocked()` does not
  compile, on purpose: core's step 2 cannot be taken without the product's.
- `Set` has the same signature, but **now returns false when the locked file cannot be
  written**. In step 1 that save still counted, because the plain file decided. A product
  must show a failed save.
- `MigrateFrom(local)` now locks a product's own keys into the locked file, never the
  plain one, and still never past a key either file holds. A product may clear its own
  copy of a key only when `IsLocked(id)` is true (point 19 below; this line first said
  "once `Status(id)` is `Present`", which was not enough).
- `Get`, `Status`, `MissingKeyMessage`, `UnreadableKeyNote`, `PrivateId`, `Load`,
  `FilePath`, `LockedFilePath`, `Log`, `CheckShape`: unchanged. `Load()` is the plain
  file only, normally empty now.
- A test or harness still has to redirect both the data root and the locked file.

**Decided while building**

1. **A save locks the key first and takes it out of the plain file second**, holding the
   plain file throughout. §5's table has it the other way round (plain first). With that
   order, on a computer where the locked file cannot be written – the very case in which
   a plain file is still there – every OK in a settings dialogue would take the keys out
   of the plain file and then fail to lock them: keys lost. In the order built, a failed
   save changes nothing and the key that worked still works. The price: if a product dies
   between the two writes, the plain file still has the older key and the next start's
   import locks it over the new one. That needs a crash within a few milliseconds while a
   plain file exists, and it shows (the box has the older key).
2. **The lock is still "plain file first, then locked file", and still the file itself.**
   The import holds the plain file, closed to every other reader and writer, from its
   read to its delete; a save holds it the same way. Trados, memoQ and Sidekick starting
   at once: one imports, the others wait up to a second and then find no file. A save
   and an import never interleave, so an import cannot lock an older key over one being
   saved.
3. **Nothing is deleted that was not fully understood.** The import deletes the plain
   file only when it is a JSON object whose values are all text, read with the
   framework's parser. Anything else – cut short, a comma too many, a settings file put
   there by mistake – is left byte for byte and reported. The keys that can still be made
   out in it are locked all the same, since that only adds: a key typed by hand with a
   slip works, and the file waits for the user. New wording, not in §7: "The file <path>
   is not a valid API key file, so it has been left where it is. The 1 API key found in
   it is locked to this computer; check the file, then delete it." (with no key found:
   "Correct it, or delete it if you no longer need it.")
4. **A plain file with no keys** – empty, `{}`, a comment only – is deleted without a
   notice.
5. **A delete that fails** (a read-only file, as a company might hand one out) loses
   nothing: the keys are locked already and are read from the locked file. It is reported
   and tried again at every start. New wording: "Your API keys from <path> are locked to
   this computer, but the file could not be removed (<reason>). Supervertaler tries again
   at its next start; you can also delete the file yourself."
6. **Saving past a plain file that cannot be changed** (read-only, or held by another
   program for more than a second): a key the file does not mention saves as usual, and
   so does the same key again. A different key for a provider the file does hold is
   refused and logged with the file's path, because the next start would lock the file's
   key over it. Without this exception no key at all could be saved while such a file
   exists.
7. **M5 gives core's reason, without "Windows said:"**: "the locked key file could not be
   written", "the file could not be opened: …", "Windows would not lock 2 API keys", "the
   Anthropic key did not read back from the locked key file". Windows' own words are
   rarely available at that point, and the reason never contains a key.
8. **M4 counts the keys in the file**, also ones the locked file already held ("Locked 1
   API key … replace that key …" for one). When a damaged locked file was set aside
   during the import, M6 follows M4 in the same notice.
9. **The locked file is rewritten by an import only when a key differs.** A plain file
   that cannot be removed does not cause a write at every start.
10. **The import sweeps abandoned temporary files beside the plain file** (older than five
    minutes): left by a writer that was killed, they hold plain keys too. Since the review
    below core itself no longer makes such files; a product still at step 1 does.
11. **An unreadable locked key with a plain key beside it reads as the plain key** (§5's
    rule, taken literally: "locked if it holds a readable X, else plain"), and the import
    then replaces the unreadable entry.
12. **Found in the step-1 code:** the plain file was rendered with a comma after its
    comment line even when no key followed, which is not valid JSON. The old reader never
    noticed. Fixed, because the import would otherwise never delete a plain file that a
    save had just emptied.

**After review (29 Dec 2026)**

An independent reading of the first step-2 commit found five cases the tests did not
cover. Each was reproduced with a test that failed, then fixed. The data folder may be
synced between computers, so "another program puts a new `api-keys.json` in place while
core is working on the old one" is an ordinary event, not a theoretical one.

13. **The import deletes the file it read, not the file's name.** It used to delete by
    path. Holding the file open keeps other programs from opening it, but not from
    renaming a new file over its name, which is how sync tools and editors save. A file
    delivered between the read and the delete was deleted unread, and the import said all
    was well. Now the plain file is opened with the right to delete it and deleted through
    that handle. A file that arrived meanwhile stays, whole, is noted in the log ("Another
    api-keys.json arrived while the previous one was being locked; it is locked at the
    next start.") and is imported at the next start. Until then the keys of the file that
    was read are the ones in use.
14. **A save changes the plain file in place, through the handle that read it,** instead
    of writing `api-keys.json.<random>.tmp` beside it and renaming that over it. The
    temporary file was a second file of unlocked keys in a folder that may be synced, left
    behind if the product was killed at that moment; and the rename had the weakness of
    point 13. In place means: the new text is written over the old in one write, padded
    with spaces to the old length when it is shorter, and the file is cut to size
    afterwards. Killed before the write, the old file is there; killed after it, the new
    keys followed by blanks, which is still a valid key file. The file is never emptied
    first. (The locked file is still replaced by temporary file and rename: it lives in
    `%APPDATA%`, holds no readable key, and must never be seen half-written.)
15. **Two names for one provider with two different keys** – "anthropic" and "claude",
    "xai" and "grok", or the same name in another case. The import used to lock whichever
    came last and delete the file, losing the other without a word. Now neither is locked
    and the file stays, reported by name: "The file <path> holds two different keys for
    Anthropic (written as "anthropic" and "claude"), so it has been left where it is and
    neither has been locked. Take out the one you do not use. The other 1 API key in it is
    locked to this computer." The provider goes on using the key it used before (the one
    the forgiving reader finds, as in step 1). The same key under two names is no clash;
    an empty value is no key and no longer blanks a key given under another name.
16. **A lookup looks at the locked file twice when a plain file was there.** A lookup
    reads the locked file, then the plain file. Another product's import could run
    entirely in between, so the lookup found the key in neither and answered "no key".
    The import writes the locked file before it deletes the plain one, so a second look
    at the locked file settles it. With no plain file – the ordinary case – a lookup is
    still one read.
17. **A plain file that is there but cannot be opened** (held by a sync tool or scanner
    for more than a second, or no permission) no longer reads as "No API key set". The
    key is reported as unreadable, naming the file: "Can't use your Anthropic key – the
    API key file <path> could not be read (another program has it open, or you have no
    permission to read it). Try again in a moment." and, beside the key box, "Your
    Anthropic key can't be read just now – the API key file <path> could not be read
    (…)." A key the locked file holds is read all the same.

**Decided by Michael (29 Dec 2026): a plain file's key still wins, and the import says so**

18. **A plain file always wins over a key that is already locked, however old the file
    is.** That is §5's rule: whoever puts an `api-keys.json` in the data folder means it
    to be used, which is how a company hands out a new key and how a product still at
    step 1 saves. There is no check of which is newer. In a synced folder that can bring
    an old key back: a key is replaced in the settings on this computer, and later an old
    `api-keys.json` returns to the data folder (the other laptop was offline and still
    had it, the sync tool restores an earlier version, a backup is put back). At the next
    start the import locks the old file's key over the new one, the key box shows the old
    key and the provider refuses it.

    Put to Michael with four alternatives (leave it; say so; fill gaps only; compare
    ages), he chose **"say so"**. The rule stays. When an import replaces a key that was
    already locked on this computer, and readable, with a **different** one, the notice
    ends with one more sentence naming the provider:

    > Locked 1 API key from <path> to this computer and removed the file. If that folder
    > was ever shared or synced, replace that key at the provider – see Help. **It
    > replaced the Anthropic key saved on this computer with the one from the file.**

    With several: "It replaced the Anthropic and OpenAI keys saved on this computer with
    the ones from the file." (three or more: "the Anthropic, Gemini and OpenAI keys", in
    alphabetical order). The sentence follows whichever notice the import gives once the
    keys are locked – M4, "…but the file could not be removed…", "…is not a valid API key
    file…", the two-spellings notice – and comes before M6. It is not said when the file's
    key is the one already locked, when the provider had no key, or when the locked entry
    could not be unlocked by this account (that was no key the user had here; the wording
    for it is unchanged). A plain file that cannot be removed says it once: at the next
    start the locked key is already the file's. Provider names only, never any part of a
    key, in the notice and in the log.

    Not changed: a save that locked the new key but could not take the old one out of a
    plain file is still only logged ("the next start puts the older one back"); the next
    start's import then says which key it replaced. The alternatives not taken – fill
    gaps only, compare ages – stay available if a stale file ever turns up in practice.

**Clearing a product's own copy: `IsLocked`, not `Status` (29 Dec 2026)**

19. **A product clears its own copy of a key only when that key is locked and readable
    here: `ApiKeyStore.IsLocked(id)` is true.** The rule first read "once `Status(id)`
    is `Present`". That was a trap, found by the first product built on it: `Status`
    answers whether there is a key to *use*, and by the read rule a key that is so far
    only in a plain `api-keys.json` is Present too. After an import that failed, nothing
    is locked, yet `Status` said Present, and the product blanked its own copies. The
    plain file was then the only place those keys existed.

    `IsLocked(id)` is new and additive: true only when the locked file holds an entry for
    the provider (or private id) that this Windows account can unlock to a non-empty key.
    False for a key that is only in a plain file, an entry locked under another sign-in
    or tampered with, a damaged or unavailable locked file, and no key. It reads the
    locked file once and never throws. `Status`, `Get` and the rest answer exactly as
    before. `MigrateFrom` clears nothing itself, so it needed no change beyond its
    description.

**One name per provider in every sentence about a key (29 Dec 2026)**

20. **`ApiKeyStore.ProviderName(id)` is the one authority for what a provider is called
    in a sentence about its key**, in core's notices and in every product's. Michael
    decided that all products say "Your Anthropic key could not be saved, so the key used
    before is still in use."; two products had built it from their own labels and said
    "Claude (Anthropic)" and, for Gemini, "Google". The names:

    | Id (other names accepted) | Name |
    |---|---|
    | `claude` (`anthropic`) | Anthropic |
    | `openai` | OpenAI |
    | `gemini` | Gemini |
    | `grok` (`xai`, `x.ai`) | xAI |
    | `mistral` | Mistral |
    | `deepseek` | DeepSeek |
    | `openrouter` | OpenRouter |
    | `custom_openai` (`custom`) | Custom OpenAI |
    | `ollama` | Ollama |
    | `deepl` | DeepL |
    | `google` | Google Translate |
    | `microsoft` | Microsoft Translator |

    Any case, spaces ignored. A private id (`trados:custom_openai:Acme server`) gives the
    profile's own name, "Acme server". An id core does not know comes back trimmed and in
    lower case; nothing or blank gives an empty string. `ProviderNames(ids)` gives the
    list as a sentence writes it – "Anthropic", "Anthropic and OpenAI", "Anthropic,
    Gemini and OpenAI" – alphabetical, each provider once. Both are additive; the names
    in core's existing notices are unchanged.

    "Google" alone is Google Translate, never Gemini. The longer labels of
    `LlmModels.GetProviderDisplayName` ("Claude (Anthropic)", "Gemini (Google)") remain
    what a list or a menu of providers shows; they are not for sentences about a key.

**The import's notices, rewritten (29 Dec 2026)**

21. **Every outcome of the import now says first what happened, in the user's terms, and
    comes in parts.** `PlainKeyImport` has, besides `Notice`: `Heading` (one sentence, for
    bold), `Paragraphs` (in order; empty, never null), `LinkText` and `LinkUrl` (null
    when the notice has no link), and `LinkAfterParagraph`: the number, from 0, of the
    paragraph the link belongs to – the advice – or -1 when there is no link. A product
    shows the link at the end of that paragraph or directly under it and does not work
    out the place itself: the advice is not always the last paragraph (M6 can follow). `Notice` is the same words as one plain string –
    heading, then the paragraphs, a space between – with no link, no web address and no
    "see Help". The address is written once, in `ApiKeyStore.KeysMovedHelpUrl`; the
    link's words are `ApiKeyStore.KeysMovedHelpLinkText`. The log line is the notice
    followed by ` [file: <path>; keys moved: <n>]`.

    The only words about Windows are "locked to your Windows sign-in"
    (`ApiKeyStore.LockedToSignIn`). A product on another system puts its own equivalent
    in their place and keeps the rest word for word.

    Wording A is Michael's, approved as written. B to E and the singular forms follow it
    and are still to be put to him.

    **A – keys moved, old file removed** (not a failure; link shown)

    - Heading: "New: your API keys are now stored more safely."
    - Paragraph 1: "Until now they were also kept as readable text in your Supervertaler data
      folder. They are now kept only on this computer, encrypted and locked to your Windows sign-in. Your 8
      keys were moved and the old file was removed. Nothing changes in how you work."
    - Paragraph 2 (the advice): "If your data folder has ever been synced, shared or copied to
      another computer or a cloud service, the old file may still exist there, so it is worth
      replacing those keys at the provider."
    - Link: "Why, and how to do it" to
      `https://docs.supervertaler.com/api-keys#your-keys-were-moved`

    With one key, singular throughout:

    - Heading: "New: your API key is now stored more safely."
    - Paragraph 1: "Until now it was also kept as readable text in your Supervertaler data
      folder. It is now kept only on this computer, encrypted and locked to your Windows sign-in. Your key
      was moved and the old file was removed. Nothing changes in how you work."
    - Paragraph 2: "…so it is worth replacing that key at the provider."

    **B – keys moved, but the old file could not be removed** (failure; link shown)

    - Heading: "The old API key file could not be removed."
    - Paragraph 1: "Your 2 keys are now kept on this computer, encrypted and locked to your Windows sign-in,
      and are used from there. The old file, which holds them as readable text, could not be
      removed (<Windows' reason>): <path>. Supervertaler tries again at its next start; you
      can also delete the file yourself."
      One key: "Your key is now kept on this computer, encrypted and locked to your Windows sign-in, and is
      used from there. The old file, which holds it as readable text, could not be removed
      (…): <path>. …"
    - Paragraph 2: the advice, as in A.

    **C – not a valid key file** (failure; file left as it is)

    - Heading: "Your API key file could not be read completely."
    - Paragraph 1, keys could be made out: "The file <path> is not a valid API key file, so
      it has been left where it is. The 2 keys found in it are now kept on this computer,
      encrypted and locked to your Windows sign-in. Check the file, then delete it." (one key: "The key
      found in it is now kept on this computer, …")
      Then the advice and the link.
    - Paragraph 1, no key could be made out: "The file <path> is not a valid API key file, so
      it has been left where it is. Correct it, or delete it if you no longer need it." No
      advice, no link.

    **D – two different keys for one provider** (failure; file left as it is)

    - Heading: "Your API key file holds two different keys for the same provider."
    - Paragraph 1: "The file <path> holds two different keys for Anthropic (written as
      "anthropic" and "claude"), so it has been left where it is and neither has been moved.
      Take out the one you do not use. The other 2 keys in it are now kept on this computer,
      encrypted and locked to your Windows sign-in." (one other key: "The other key in it is now kept …";
      no other key: the sentence is left out, and so are the advice and the link.)
    - Then, when other keys were moved, the advice and the link.

    **E – nothing could be moved** (M5; failure; no link)

    - Heading: "Your API keys could not be moved to safer storage."
    - Paragraph 1: "They are still kept as readable text in <path> and are still used from
      there, so nothing changes for now. Supervertaler tries again at its next start. Reason:
      <reason>." The reasons are core's own: "the locked key file could not be written", "the
      file could not be opened: <what Windows said>", "Windows would not lock 2 API keys",
      "the Anthropic key did not read back from the locked key file".

    **Added to paragraph 1 of A, B, C or D when it applies** (unchanged): " It replaced the
    Anthropic key saved on this computer with the one from the file." / " It replaced the
    Anthropic and OpenAI keys saved on this computer with the ones from the file."

    **Last paragraph of any of them when a damaged locked file was set aside on the way**
    (M6, unchanged): "The file holding your locked API keys was damaged and has been set
    aside as <path>. Please paste your keys in again."

    Rules: the "New:" heading is only on A, the one that is about the change; B to E are
    about a problem and say so first. The advice and the link appear exactly when at least
    one key was moved out of a readable file. The file's path is not in A at all; in B to E
    it stays, because the user is asked to do something with that file. "See Help" is gone
    from every key notice. No notice and no log line holds any part of a key.

    Superseded by this point: the wordings quoted in points 3, 5, 7, 8 and 15 above, and
    in point 18 the notice that the replaced-key sentence was shown after. What those
    points say happens is unchanged; only the words are.

**The "keys were moved" notice is kept until it has been shown (29 Dec 2026)**

22. **The gap.** `ImportPlainFile()` returns notice A once, to the start that moved the
    keys, and core kept nothing. A product shows it in its settings window; a user who
    did not open that window in that session never saw it, because at the next start
    there is no plain file and the import has nothing to say. Most users open the AI
    settings rarely, so most would have missed the one message that tells them a key
    that sat in a synced folder is worth replacing.

    **The rule.** A successful move is remembered until a product has actually shown the
    notice, once per Windows account on this computer:

    - When an import ends as A (keys moved, old file removed), core writes
      `api-keys.moved.json` beside the locked file (`%APPDATA%\Supervertaler`, not the
      data folder, so not synced). It holds the provider ids that were moved, the ids
      whose saved key was replaced, and the path of a damaged locked file set aside on
      the way. Never any part of a key. Written by temporary file and rename, while the
      plain file is still held, so products starting together write it one after the
      other.
    - `ApiKeyStore.PendingMovedNotice()` gives the notice built from that file, in the
      same parts as an import result, or null. Fetching it changes nothing and logs
      nothing.
    - `ApiKeyStore.MovedNoticeSeen()` removes the file. A product calls it when the
      notice has actually been on screen.
    - Keys moved by a later start before the notice was seen join the same note: one
      notice, each provider counted once, every replaced key named.
    - Whichever Supervertaler product gets to it first shows it, and no other does. The
      move happened once on this computer, so it is told once on this computer.
    - Outcomes B to E are not kept. The file they are about is still there, so every
      start's `ImportPlainFile()` finds and reports them again.

    **When it goes wrong.**

    - *The note cannot be written:* the move still counts. The note is held in memory, so
      this product can show the notice until it closes; the log says "it can be shown in
      this session only".
    - *The note cannot be removed:* logged; the notice is shown once more.
    - *The note is damaged:* not shown; logged; the next move writes a good one over it.
    - *A product is killed in the instant between removing the plain file and writing the
      note* (a few milliseconds): the notice is lost. Writing the note first would
      instead leave a note saying "the old file was removed" when the removal then
      failed, which is worse because it is untrue.
    - *Two products show it in the same instant,* each having read the note before the
      other removed it: it is seen twice. Harmless.
    - *A move happens while one product is showing the notice:* the note may be written
      again just after it was removed, and the notice is then shown once more, with the
      later keys in it. Nothing is lost.

    Tested at 15 providers; the note is a few hundred bytes and is read once per call.

**The kept notice says where the keys were (29 Dec 2026)**

23. **The gap.** The kept note recorded which providers were moved, not where their keys
    had been readable, so `PendingMovedNotice()` always said "in your Supervertaler data
    folder … the old file was removed … If your data folder has ever been synced". For a
    key that was only in a product's own file – Sidekick's own folder, Workbench's or
    Trados's settings in the data folder (a file that stays), memoQ's settings under
    `%LOCALAPPDATA%` – that was untrue whenever another product, or a later start,
    showed the notice.

    **The rule.** The note records the places, from a closed list, and core builds the
    words from the set. A product that has taken its own copies out of its own settings
    says so with `ApiKeyStore.RememberMovedFrom(KeyPlace place, providerIds)`; core's own
    import records the shared file. Places join like providers do, each once. Nothing a
    product passes ends up in a sentence: the place is one of four tokens, and core has
    the words. The note file gains `"places": ["shared", "sidekick"]`; a note without it
    reads as the shared file; a token this build does not know is left out.

    Adding to the note is read, add, write. It is done while the locked key file is
    held, the one lock every writer of keys already takes, so two products adding at the
    same moment do not lose each other's part (without it, three products reporting at
    once kept a third of ninety providers; with it, all ninety).

    **Decided here.** A place that is on this computer only brings no advice to replace
    keys: memoQ's settings alone give one paragraph and no link. The advice appears when
    at least one place is a folder that could have been synced or copied, and names that
    folder. "Those keys" in the advice then means the keys of the notice as a whole: the
    note does not record which key was in which place, and it would be a longer note and
    a longer sentence to say so. One wording for "taken out of a file that stays": "the
    old copies were removed" (Workbench's own notice said "the readable copies").

    **Places** (the closed list; token in the note, who passes it, words in the notice)

    | Token | `KeyPlace` | Passed by | In paragraph 1 | Could it have been synced? |
    |---|---|---|---|---|
    | `shared` | `SharedFile` | core's own import only | "in your Supervertaler data folder" | yes |
    | `data` | `DataFolderSettings` | Supervertaler for Trados, Workbench | "in your Supervertaler data folder" | yes |
    | `sidekick` | `SidekickFolder` | Sidekick | "in Sidekick's own folder" | yes |
    | `memoq` | `MemoQSettings` | Supervertaler for memoQ | "in the settings of Supervertaler for memoQ on this computer" | no |

    **How the notice is built from the set of places** (N = number of providers in the note)

    - Heading, unchanged: "New: your API keys are now stored more safely." (one key: "New:
      your API key is now stored more safely.")
    - Paragraph 1: "Until now they were also kept as readable text <WHERE>. They are now
      kept only on this computer, encrypted and locked to your Windows sign-in. Your N keys were moved and
      <REMOVED>. Nothing changes in how you work." One key: "Until now it was also kept as
      readable text <WHERE>. It is now kept only on this computer, encrypted and locked to your Windows
      sign-in. Your key was moved and <REMOVED>. Nothing changes in how you work."
    - <WHERE>: the places' words, each once, always in this order – data folder, Sidekick,
      memoQ – joined as "A", "A and B", "A, B and C". `shared` and `data` are the same
      folder and give "in your Supervertaler data folder" once.
    - <REMOVED>: "the old file was removed" when the only place is `shared`; otherwise "the
      old copies were removed" (one key: "the old copy was removed").
    - Paragraph 2, the advice, with the link: "If <FOLDER> has ever been synced, shared or
      copied to another computer or a cloud service, <LEFT> may still exist there, so it is
      worth replacing those keys at the provider." (one key: "that key").
      - <FOLDER>: "your data folder" when the data folder is among the places and Sidekick's
        is not; "either folder" when both are; "that folder" when Sidekick's folder is the
        only place; "Sidekick's own folder" when it is there with memoQ's settings only.
      - <LEFT>: "the old file" when the only place is `shared`; otherwise "the old copies"
        (one key: "the old copy").
      - **No advice and no link** when memoQ's settings are the only place: they are on this
        computer only. `LinkAfterParagraph` is then -1.
    - The replaced-key sentence and the damaged-file paragraph follow as before.

    **Every combination, word for word** (three keys)

    1. `shared` only – Michael's approved text, unchanged: "Until now they were also kept as
       readable text in your Supervertaler data folder. They are now kept only on this
       computer, encrypted and locked to your Windows sign-in. Your 3 keys were moved and the old file was
       removed. Nothing changes in how you work." / "If your data folder has ever been
       synced, shared or copied to another computer or a cloud service, the old file may
       still exist there, so it is worth replacing those keys at the provider."
    2. `data` only, or `shared` + `data`: "…in your Supervertaler data folder. … Your 3 keys
       were moved and the old copies were removed. …" / "If your data folder has ever been
       synced, shared or copied to another computer or a cloud service, the old copies may
       still exist there, so it is worth replacing those keys at the provider."
    3. `sidekick` only: "Until now they were also kept as readable text in Sidekick's own
       folder. They are now kept only on this computer, encrypted and locked to your Windows sign-in. Your
       3 keys were moved and the old copies were removed. Nothing changes in how you work." /
       "If that folder has ever been synced, shared or copied to another computer or a cloud
       service, the old copies may still exist there, so it is worth replacing those keys at
       the provider."
    4. `memoq` only: "Until now they were also kept as readable text in the settings of
       Supervertaler for memoQ on this computer. They are now kept only on this computer,
       encrypted and locked to your Windows sign-in. Your 3 keys were moved and the old copies were
       removed. Nothing changes in how you work." No second paragraph, no link.
    5. data folder (`shared` or `data`) + `sidekick`: "…in your Supervertaler data folder and
       in Sidekick's own folder. … the old copies were removed. …" / "If either folder has
       ever been synced, shared or copied to another computer or a cloud service, the old
       copies may still exist there, so it is worth replacing those keys at the provider."
    6. data folder + `memoq`: "…in your Supervertaler data folder and in the settings of
       Supervertaler for memoQ on this computer. … the old copies were removed. …" / "If your
       data folder has ever been synced, … the old copies may still exist there, …"
    7. `sidekick` + `memoq`: "…in Sidekick's own folder and in the settings of Supervertaler
       for memoQ on this computer. … the old copies were removed. …" / "If Sidekick's own
       folder has ever been synced, … the old copies may still exist there, …"
    8. data folder + `sidekick` + `memoq`: "…in your Supervertaler data folder, in Sidekick's
       own folder and in the settings of Supervertaler for memoQ on this computer. … the old
       copies were removed. …" / "If either folder has ever been synced, … the old copies may
       still exist there, …"

    One key, Sidekick only, as the model for every singular: "Until now it was also kept as
    readable text in Sidekick's own folder. It is now kept only on this computer, encrypted and locked to
    your Windows sign-in. Your key was moved and the old copy was removed. Nothing changes in
    how you work." / "If that folder has ever been synced, shared or copied to another
    computer or a cloud service, the old copy may still exist there, so it is worth replacing
    that key at the provider."

**"Encrypted and locked" (30 Dec 2026)**

24. Approved by Michael on 30 Dec 2026: in paragraph 1 of the "keys were moved" notice,
    "They are now kept only on this computer, locked to your Windows sign-in." becomes
    "They are now kept only on this computer, encrypted and locked to your Windows
    sign-in." (one key: "It is now kept only on this computer, encrypted and locked to
    your Windows sign-in."). It applies to every places wording; nothing else in the
    notice changes. The sentences quoted in points 20 to 23 and in section 7 above have
    been brought up to date. `ApiKeyStore.LockedToSignIn` is unchanged ("locked to your
    Windows sign-in"), because the other notices and the line under a key field still
    use it without "encrypted"; those are listed in the hand-over note for a decision.

**"Encrypted and locked" in the problem notices too (30 Dec 2026)**

25. Approved by Michael on 30 Dec 2026, after point 24: the notices about a file that was
    not removed say it as well. Only these words are added; the rest of each notice is
    as it was, and the sentences quoted in the points above have been brought up to date.

    - **B, the file is kept** (a company's shared key file, or it could not be removed):
      "Your 2 keys are now kept on this computer, encrypted and locked to your Windows
      sign-in, and are used from there." One key: "Your key is now kept on this computer,
      encrypted and locked to your Windows sign-in, and is used from there."
    - **C and D, the file is left to be checked:** "The key found in it is now kept on this
      computer, encrypted and locked to your Windows sign-in." Several: "The 2 keys found in
      it are now kept on this computer, encrypted and locked to your Windows sign-in."
    - **E, two different keys for one provider:** "The other key in it is now kept on this
      computer, encrypted and locked to your Windows sign-in." Several: "The other 2 keys in
      it are now kept on this computer, encrypted and locked to your Windows sign-in."

    Not changed, on purpose: the line under a key field (`ApiKeyStore.LockedKeyLine`,
    "Saved on this computer only, locked to your Windows sign-in."), the "saved under
    another Windows sign-in" messages, and `ApiKeyStore.LockedToSignIn` itself. Every
    notice now says "encrypted and" before that constant; the line under a key field
    does not.

**For Michael to decide** (described, not changed)

*b. Every lookup reads the locked file from disk.* `Get`, `Status`, `MissingKeyMessage`
and `UnreadableKeyNote` each open and parse the locked file again; nothing is cached, on
purpose, because a cache would be state that goes stale the moment another product saves
a key. One lookup costs 0.25 ms with 15 keys, so a settings window that asks three
things about each of 15 providers spends about 11 ms. While a plain file is still there,
a lookup of a key that is in neither file reads the locked file twice and the plain file
once. **Tested at 15 keys, designed for tens.** The file has one entry per provider or
named server profile, so hundreds of entries would mean hundreds of profiles; the import
was measured at 1,500 keys (0.4 s), lookups were not. If a product ever looks keys up in
a loop – once per segment, say – it should ask once and keep the answer for that run.

**Known, accepted**

- **The very same name twice in one plain file** (`"claude"` on two lines) is not seen as
  a clash: the framework's JSON reader keeps the last one before core sees the file, as
  every JSON reader does. Only differing spellings are caught.
- **M5's "still being used from that file" is not true of one case:** the locked file
  holds an older key this account can unlock, the plain file a newer one, and the import
  keeps failing. Reads then take the older locked key until an import succeeds. It needs
  a locked file that can be read but not written.
- **A product at step 1 beside one at step 2** behaves as §5's table says; the step-1
  product recreates the plain file on its saves, and the next step-2 start removes it.
- **Workbench's own keys** are no longer found by Trados. A user whose only key was in
  Workbench's `settings.json`, and who never started a step-1 Workbench (which copied its
  keys into the shared ones), is asked for the key.

**Measured** (core tests, ThinkPad): one unlock 0.09 ms; one lookup from the locked file
0.25 ms; a start with no plain file 0.06 ms; an import of 15 keys 16 ms; an import of
1,500 keys 0.4 s.

**Tests** (`tests\LockedKeyTests.cs`, `tests\ApiKeyStoreTests.cs`; temporary folders
only, and the run checks that the user's own key files are untouched): the step-2 state
table (six plain files by five locked files, read before, import, read after, second
import); the import that cannot write the locked file (§8, test 5); the read-back check
itself, and an import whose write succeeds but whose keys do not read back; a plain file
that cannot be deleted, one held by another program, one that is not a key file; a save
beside a plain file; the company-key and hand-typed routes; the rows of §5 with a
product still at step 1; three processes importing at once; a saver and two importers at
once; a writer and an importer each killed twenty-five times at a random moment; and the
six tests of the review (a file delivered during an import and during a save, a save
watched for new files in the data folder, two spellings of one provider, a lookup
overtaken by an import, a plain file that cannot be opened), each of which fails on the
code as it was before the review; and the replaced-key sentence (a different key: said;
the same key: not said; two providers: both named; an unreadable locked key: not said;
a file that cannot be removed: said once), also in every cell of the state table; and
`IsLocked` (a plain-only key after a failed import: present to use, not locked; locked
and readable: locked; locked under another sign-in, tampered, empty, or in a damaged
file: not locked). Checked
by breaking the code on purpose, six ways (a save that takes the key out of the plain
file although locking failed; an import that deletes a file it did not understand, that
skips the read-back, that deletes although locking failed, that does not hold the plain
file; a read that ignores the plain file): each made at least one test fail.

**Not built here:** every product's own step 2 (§4, §5), the cross-language script
(§8), the GroupShare password, the Help pages, the Mac.
