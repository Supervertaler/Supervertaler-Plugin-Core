using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace Supervertaler.Core.Tests
{
    /// <summary>
    /// The key files must never be left empty or half-written, two products saving
    /// keys at once must not lose either's key, and - since step 2 of
    /// docs/design/api-key-protection.md - several products starting at once must
    /// import a plain key file exactly once, without losing a key to a save made
    /// at the same moment. These are the tests that need a second process: a lock
    /// on a file is only real across two.
    /// </summary>
    [Tests]
    internal static class ApiKeyStoreTests
    {
        private sealed class Root : IDisposable
        {
            public readonly string Dir = Path.Combine(Path.GetTempPath(), "sv-keys-" + Guid.NewGuid().ToString("N"));
            private readonly string _previousLocked = ApiKeyStore.LockedFilePath;

            public Root()
            {
                Directory.CreateDirectory(Dir);
                SupervertalerPaths.Set(Dir);
                ApiKeyStore.RedirectLockedFile(Program.LockedPathFor(Dir));
            }

            public string Settings => Path.Combine(Dir, "settings");
            public string LockedPath => Program.LockedPathFor(Dir);

            public void WritePlain(string text)
            {
                Directory.CreateDirectory(Settings);
                File.WriteAllText(ApiKeyStore.FilePath, text, new UTF8Encoding(false));
            }

            public string[] PlainTemporaryFiles() =>
                Directory.Exists(Settings) ? Directory.GetFiles(Settings, "*.tmp") : new string[0];

            public void Dispose()
            {
                ApiKeyStore.RedirectLockedFile(_previousLocked);
                SupervertalerPaths.Reset();
                try { Directory.Delete(Dir, true); } catch { }
            }
        }

        public static void ASet_IsLocked_AndWritesNoPlainFile()
        {
            using (var r = new Root())
            {
                Assert.True(ApiKeyStore.Set("openai", "sk-one"), "written");
                Assert.True(ApiKeyStore.Set("claude", "sk-ant-two"), "second key written");
                Assert.Equal("sk-one", ApiKeyStore.Get("openai"), "first key read back");
                Assert.Equal("sk-ant-two", ApiKeyStore.Get("claude"), "second key read back");
                Assert.Equal("sk-one", Locked.Unlock(r.LockedPath, "openai"), "first key locked");
                Assert.Equal("sk-ant-two", Locked.Unlock(r.LockedPath, "claude"), "second key locked");
                Assert.True(!File.Exists(ApiKeyStore.FilePath), "no plain key file is written");
                Assert.True(!Directory.Exists(r.Settings), "nor its folder made");
                Assert.Equal(0, Directory.GetFiles(Path.GetDirectoryName(r.LockedPath), "*.tmp").Length, "no temporary locked file left");
            }
        }

        /// <summary>
        /// A save that cannot get the locked file - someone holds it without sharing
        /// - reports failure, leaves it exactly as it was, and writes no plain file
        /// in its place.
        /// </summary>
        public static void ASet_ThatCannotGetTheLockedFile_FailsAndLeavesItUnchanged()
        {
            using (var r = new Root())
            {
                ApiKeyStore.Set("openai", "sk-old");
                var before = File.ReadAllBytes(r.LockedPath);
                using (new FileStream(r.LockedPath, FileMode.Open, FileAccess.Read, FileShare.None))
                    Assert.True(!ApiKeyStore.Set("openai", "sk-new"), "reported as not written");
                Assert.True(File.ReadAllBytes(r.LockedPath).SequenceEqual(before), "locked file unchanged");
                Assert.True(!File.Exists(ApiKeyStore.FilePath), "no plain file written instead");
                Assert.Equal("sk-old", ApiKeyStore.Get("openai"), "the old key still reads");
            }
        }

        /// <summary>
        /// Kills a process in the middle of saving a key, over and over. Whenever it
        /// dies the locked file must open and hold every key, each a whole old or
        /// new value. Each round starts with a plain file still waiting to be
        /// imported, so the kills also land in a save's three steps - hold the plain
        /// file, lock the key, take it out of the plain file - and the key the plain
        /// file alone holds must survive them.
        /// </summary>
        public static void KillingAWriterMidSave_NeverLosesTheKeys()
        {
            using (var r = new Root())
            {
                ApiKeyStore.Set("gemini", "AIza-stays");
                var exe = Assembly.GetExecutingAssembly().Location;
                var rnd = new Random(7);
                const int kills = 25;
                for (int i = 0; i < kills; i++)
                {
                    r.WritePlain(Locked.Json("claude", "sk-ant-stays", "openai", "sk-kkkk"));

                    var p = Process.Start(new ProcessStartInfo(exe, $"--keys-forever \"{r.Dir}\"")
                    {
                        UseShellExecute = false,
                        RedirectStandardOutput = true,
                        CreateNoWindow = true,
                    });
                    // Wait for it to be writing, then kill it at a random moment.
                    var started = p.StandardOutput.ReadLine();
                    Assert.Equal("writing", started, "child " + i + " started writing");
                    Thread.Sleep(rnd.Next(0, 40));
                    try { p.Kill(); } catch { }
                    p.WaitForExit(10000);

                    var after = "after kill " + (i + 1) + ", ";
                    Locked.Entries(r.LockedPath);   // throws if the file does not parse
                    Assert.Equal("AIza-stays", Locked.Unlock(r.LockedPath, "gemini"), after + "the untouched locked key is still there");
                    Assert.Equal("sk-ant-stays", ApiKeyStore.Get("claude"), after + "the key only the plain file holds still reads");
                    Assert.True(Regex.IsMatch(ApiKeyStore.Get("openai") ?? "", "^sk-k+$"), after + "the key being saved is a whole old or new value");
                }

                var import = ApiKeyStore.ImportPlainFile();
                Assert.True(!import.Failed, "the import after the kills: " + import.Notice);
                Assert.True(!File.Exists(ApiKeyStore.FilePath), "the plain file is gone");
                Assert.Equal("sk-ant-stays", Locked.Unlock(r.LockedPath, "claude"), "its key is locked");
                Assert.Equal("AIza-stays", Locked.Unlock(r.LockedPath, "gemini"), "the other key is as it was");
            }
        }

        /// <summary>
        /// Kills a process in the middle of importing a plain key file, over and
        /// over: while it locks the keys, reads them back, or deletes the file.
        /// Whenever it dies, every key still reads as one whole value - from the
        /// locked file or from the plain file - and the next start's import
        /// finishes the job. A key is never gone from both.
        /// </summary>
        public static void KillingAnImporter_NeverLosesAKey()
        {
            using (var r = new Root())
            {
                var exe = Assembly.GetExecutingAssembly().Location;
                var rnd = new Random(11);
                const int kills = 25;
                for (int i = 0; i < kills; i++)
                {
                    var p = Process.Start(new ProcessStartInfo(exe, $"--import-forever \"{r.Dir}\"")
                    {
                        UseShellExecute = false,
                        RedirectStandardOutput = true,
                        CreateNoWindow = true,
                    });
                    Assert.Equal("writing", p.StandardOutput.ReadLine(), "child " + i + " started");
                    Thread.Sleep(rnd.Next(0, 40));
                    try { p.Kill(); } catch { }
                    p.WaitForExit(10000);

                    var after = "after kill " + (i + 1) + ", ";
                    if (File.Exists(r.LockedPath)) Locked.Entries(r.LockedPath);   // throws if it does not parse
                    var plainThere = File.Exists(ApiKeyStore.FilePath);
                    var plain = ApiKeyStore.Load();
                    for (int k = 0; k < 5; k++)
                    {
                        var got = ApiKeyStore.Get("k" + k);
                        if (got == null && !plainThere && !File.Exists(r.LockedPath)) continue;   // killed before its first file
                        Assert.True(Regex.IsMatch(got ?? "", "^sk-g[0-9]+-x{200}$"), after + "k" + k + " reads as one whole value: " + (got ?? "nothing"));
                    }

                    var import = ApiKeyStore.ImportPlainFile();
                    Assert.True(!import.Failed, after + "the next import goes through: " + import.Notice);
                    Assert.True(!File.Exists(ApiKeyStore.FilePath), after + "and the plain file is gone");
                    foreach (var entry in plain)
                        Assert.Equal(entry.Value, Locked.Unlock(r.LockedPath, entry.Key), after + "what the plain file held is what is locked: " + entry.Key);
                }
            }
        }

        /// <summary>
        /// Two products saving different keys at the same time: the locked file is
        /// read, changed and written under one lock, so neither loses the other's.
        /// </summary>
        public static void TwoWritersAtOnce_LoseNoKey()
        {
            using (var r = new Root())
            {
                const int each = 40;
                var go = Path.Combine(r.Dir, "go");
                var results = Program.RunChildren(2, i => $"--keys-loop \"{r.Dir}\" \"{go}\" w{i} {each}", go);
                Assert.True(results.All(x => x == "failed=0"), "every save written: " + string.Join(" / ", results));

                var locked = Locked.Entries(r.LockedPath);
                for (int w = 0; w < 2; w++)
                    for (int n = 0; n < each; n++)
                    {
                        Assert.True(locked.ContainsKey("w" + w + "_" + n), "locked key w" + w + "_" + n + " kept");
                        Assert.Equal("v" + n, Locked.Unlock(r.LockedPath, "w" + w + "_" + n), "locked key w" + w + "_" + n + " opens");
                    }
                Assert.True(!File.Exists(ApiKeyStore.FilePath), "no plain file written");
            }
        }

        /// <summary>
        /// Trados, memoQ and Sidekick starting at the same moment, each importing
        /// the same plain key file: one of them does it, the others wait for it and
        /// find nothing left to do. No key is lost, none fails, the file is gone.
        /// </summary>
        public static void ThreeProductsStartingAtOnce_ImportThePlainFileOnce()
        {
            using (var r = new Root())
            {
                var pairs = Enumerable.Range(0, 15).SelectMany(n => new[] { "p" + n, "sk-plain-" + n }).ToArray();
                r.WritePlain(Locked.Json(pairs));

                var go = Path.Combine(r.Dir, "go");
                var results = Program.RunChildren(3, i => $"--import-once \"{r.Dir}\" \"{go}\"", go);
                Assert.Equal(1, results.Count(x => x == "imported=15 failed=False"), "one product imported: " + string.Join(" / ", results));
                Assert.Equal(2, results.Count(x => x == "imported=0 failed=False"), "the other two had nothing to do: " + string.Join(" / ", results));

                Assert.True(!File.Exists(ApiKeyStore.FilePath), "the plain file is gone");
                for (int n = 0; n < 15; n++)
                    Assert.Equal("sk-plain-" + n, Locked.Unlock(r.LockedPath, "p" + n), "key p" + n + " locked");
                Assert.Equal(0, r.PlainTemporaryFiles().Length, "no temporary file left");
            }
        }

        /// <summary>
        /// A product saving keys while two others start up and import. A save holds
        /// the plain file while it locks its key, as the import does, so the two
        /// never interleave: the key being saved ends as the last value saved, never
        /// the plain file's older one, and every other plain key is locked. No save
        /// fails, nothing deadlocks.
        /// </summary>
        public static void ASaveAndImportsAtOnce_LoseNoKey_AndBringNoOlderKeyBack()
        {
            using (var r = new Root())
            {
                const int each = 40;
                // The plain file holds older values for the very keys being saved.
                var pairs = Enumerable.Range(0, each).SelectMany(n => new[] { "w0_" + n, "older" })
                    .Concat(Enumerable.Range(0, 10).SelectMany(n => new[] { "p" + n, "sk-plain-" + n })).ToArray();
                r.WritePlain(Locked.Json(pairs));

                var go = Path.Combine(r.Dir, "go");
                var results = Program.RunChildren(3, i => i == 0
                    ? $"--keys-loop \"{r.Dir}\" \"{go}\" w0 {each}"
                    : $"--import-loop \"{r.Dir}\" \"{go}\" 15", go);
                Assert.True(results.All(x => x == "failed=0"), "every save and import went through: " + string.Join(" / ", results));

                Assert.True(!ApiKeyStore.ImportPlainFile().Failed, "a last import");
                Assert.True(!File.Exists(ApiKeyStore.FilePath), "the plain file is gone");
                for (int n = 0; n < each; n++)
                    Assert.Equal("v" + n, Locked.Unlock(r.LockedPath, "w0_" + n), "saved key w0_" + n + " is the saved value, not the older one");
                for (int n = 0; n < 10; n++)
                    Assert.Equal("sk-plain-" + n, Locked.Unlock(r.LockedPath, "p" + n), "plain key p" + n + " locked");
                Assert.Equal(0, Directory.GetFiles(Path.GetDirectoryName(r.LockedPath), "*.damaged-*").Length, "nothing taken for damaged");
            }
        }
    }
}
