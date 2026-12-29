using System;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;

namespace Supervertaler.Core.Tests
{
    /// <summary>
    /// What a child process does when a two-process test starts one. Each mode
    /// waits for the parent's "go" file, does its part, and prints one line.
    /// </summary>
    internal static class Child
    {
        public static int Run(string[] a)
        {
            try
            {
                switch (a[0])
                {
                    case "--race-create": return RaceCreate(a[1], a[2], a[3]);
                    case "--hammer": return Hammer(a[1], a[2], a[3], int.Parse(a[4]));
                    case "--anchor-hammer": return AnchorHammer(a);
                    case "--open": return Open(a[1], a[2], a[3], a[4], a[5]);
                    case "--parse-reply": return ParseReply(a[1]);
                    case "--keys-forever": return KeysForever(a[1]);
                    case "--keys-loop": return KeysLoop(a[1], a[2], a[3], int.Parse(a[4]));
                    case "--import-loop": return ImportLoop(a[1], a[2], int.Parse(a[3]));
                    case "--import-once": return ImportOnce(a[1], a[2]);
                    case "--moved-from": return MovedFrom(a[1], a[2], a[3], a[4]);
                    case "--import-forever": return ImportForever(a[1]);
                    case "--copy-library": return CopyLibrary(a[1], a[2], a[3]);
                    case "--resolve-library": return ResolveLibrary(a[1], a[2], a[3]);
                    default:
                        Console.WriteLine("unknown mode " + a[0]);
                        return 2;
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine("EXCEPTION " + ex.GetType().Name + ": " + ex.Message);
                return 3;
            }
        }

        /// <summary>Copies the shared prompt library into the Trados folder, as a
        /// second Studio starting at the same moment would. Prints "copied N failed M".</summary>
        private static int CopyLibrary(string shared, string product, string goFile)
        {
            WaitFor(goFile);
            var r = ProductPromptLibrary.CopyFromShared(shared, product, "Trados");
            Console.WriteLine("copied " + r.Copied + " failed " + r.Failed.Count);
            return 0;
        }

        /// <summary>Resolves a product's library (carry-over, then copy), as a
        /// Studio or memoQ starting at the same moment would. Prints the folder used.</summary>
        private static int ResolveLibrary(string shared, string product, string goFile)
        {
            WaitFor(goFile);
            var used = ProductPromptLibrary.Resolve(shared, product);
            Console.WriteLine("used " + Path.GetFileName(used) + " | " + ProductPromptLibrary.LastResult);
            return 0;
        }

        private static void WaitFor(string goFile)
        {
            var deadline = DateTime.UtcNow.AddSeconds(30);
            while (!File.Exists(goFile))
            {
                if (DateTime.UtcNow > deadline) throw new TimeoutException("no go signal");
                Thread.Sleep(1);
            }
        }

        /// <summary>
        /// Saves the OpenAI key over and over, each time a different length, until
        /// the parent kills it. Says "writing" once it has started.
        /// </summary>
        private static int KeysForever(string root)
        {
            UseKeysUnder(root);
            var rnd = new Random();
            Console.WriteLine("writing");
            Console.Out.Flush();
            while (true)
                ApiKeyStore.Set("openai", "sk-" + new string('k', rnd.Next(10, 4000)));
        }

        /// <summary>Saves keys <paramref name="id"/>_0 .. _n-1, and says how many saves failed.</summary>
        private static int KeysLoop(string root, string goFile, string id, int n)
        {
            UseKeysUnder(root);
            WaitFor(goFile);
            int failed = 0;
            for (int i = 0; i < n; i++)
                if (!ApiKeyStore.Set(id + "_" + i, "v" + i)) failed++;
            Console.WriteLine("failed=" + failed);
            return 0;
        }

        /// <summary>Runs the start-up import <paramref name="n"/> times, and says how many failed.</summary>
        private static int ImportLoop(string root, string goFile, int n)
        {
            UseKeysUnder(root);
            WaitFor(goFile);
            int failed = 0;
            for (int i = 0; i < n; i++)
            {
                if (ApiKeyStore.ImportPlainFile().Failed) failed++;
                Thread.Sleep(1);
            }
            Console.WriteLine("failed=" + failed);
            return 0;
        }

        /// <summary>One start-up import, as a product starting does. Says what it did.</summary>
        private static int ImportOnce(string root, string goFile)
        {
            UseKeysUnder(root);
            WaitFor(goFile);
            var import = ApiKeyStore.ImportPlainFile();
            Console.WriteLine("imported=" + import.Imported + " failed=" + import.Failed);
            return 0;
        }

        /// <summary>
        /// A product that has cleared its own copies of keys and says so, thirty
        /// times over for providers prefix0..prefix29, one call each: as many
        /// read-add-write rounds on the note as it takes for two products to meet.
        /// </summary>
        private static int MovedFrom(string root, string goFile, string place, string prefix)
        {
            UseKeysUnder(root);
            WaitFor(goFile);
            var where = (KeyPlace)Enum.Parse(typeof(KeyPlace), place);
            for (int n = 0; n < 30; n++)
                ApiKeyStore.RememberMovedFrom(where, new[] { prefix + n });
            Console.WriteLine("done");
            return 0;
        }

        /// <summary>
        /// Until the parent kills it: puts a plain key file in place, as a company's
        /// key file or an older product would, and imports it - each round with new
        /// values, g1, g2, ... for the five keys k0..k4. Says "writing" once started.
        /// </summary>
        private static int ImportForever(string root)
        {
            UseKeysUnder(root);
            var plain = ApiKeyStore.FilePath;
            Directory.CreateDirectory(Path.GetDirectoryName(plain));
            Console.WriteLine("writing");
            Console.Out.Flush();
            for (int g = 1; ; g++)
            {
                var sb = new StringBuilder("{");
                for (int k = 0; k < 5; k++)
                    sb.Append(k == 0 ? "" : ",").Append("\n  \"k").Append(k).Append("\": \"sk-g").Append(g).Append('-').Append(new string('x', 200)).Append('"');
                sb.Append("\n}\n");

                // In one step, so the parent never sees half a file that this child
                // wrote; a half-written plain file has its own test.
                var temp = plain + ".new";
                File.WriteAllText(temp, sb.ToString(), new UTF8Encoding(false));
                File.Move(temp, plain);

                ApiKeyStore.ImportPlainFile();
            }
        }

        /// <summary>The parent's data root and its locked key file, never the user's.</summary>
        private static void UseKeysUnder(string root)
        {
            SupervertalerPaths.Set(root);
            ApiKeyStore.RedirectLockedFile(Program.LockedPathFor(root));
        }

        /// <summary>One only-if-absent write of this child's own content.</summary>
        private static int RaceCreate(string path, string goFile, string id)
        {
            var bytes = LicenceFile.Serialise(new LicenceRecord { VariantName = "writer-" + id });
            WaitFor(goFile);
            Console.WriteLine(LicenceFile.Write(path, bytes, replaceExisting: false));
            return 0;
        }

        /// <summary>
        /// Writes and reads the same file as fast as it can for a while. Records
        /// vary in length, so a torn read cannot parse by luck.
        /// </summary>
        private static int Hammer(string path, string goFile, string id, int ms)
        {
            var rnd = new Random(id.GetHashCode());
            int written = 0, failed = 0, ok = 0, damaged = 0, unreadable = 0, missing = 0;

            WaitFor(goFile);
            var until = DateTime.UtcNow.AddMilliseconds(ms);
            while (DateTime.UtcNow < until)
            {
                var record = new LicenceRecord
                {
                    VariantName = id + ":" + new string('x', rnd.Next(0, 4000)),
                    LicenseKey = "KEY-" + id,
                };
                if (LicenceFile.Write(path, LicenceFile.Serialise(record), replaceExisting: true)
                        == LicenceFile.WriteStatus.Written)
                    written++;
                else
                    failed++;

                switch (LicenceFile.TryRead(path, out var read, out _))
                {
                    case LicenceFile.ReadStatus.Ok:
                        // A whole record from one writer: its key and its name agree.
                        if (read.LicenseKey == "KEY-" + read.VariantName.Split(':')[0]) ok++;
                        else damaged++;
                        break;
                    case LicenceFile.ReadStatus.Damaged: damaged++; break;
                    case LicenceFile.ReadStatus.Unreadable: unreadable++; break;
                    default: missing++; break;
                }
            }

            Console.WriteLine($"written={written} failed={failed} ok={ok} damaged={damaged} unreadable={unreadable} missing={missing}");
            return 0;
        }

        /// <summary>
        /// Reconciles the anchor over and over with values that would move it
        /// the wrong way, checking after each write that neither value has moved
        /// past where it started in its forbidden direction.
        /// </summary>
        private static int AnchorHammer(string[] a)
        {
            var sharedKey = a[1];
            var legacyKey = a[2];
            var goFile = a[3];
            var iterations = int.Parse(a[4]);
            var start0 = new DateTime(long.Parse(a[5], CultureInfo.InvariantCulture), DateTimeKind.Utc);
            var seen0 = new DateTime(long.Parse(a[6], CultureInfo.InvariantCulture), DateTimeKind.Utc);
            var rnd = new Random(int.Parse(a[7]));
            var fp = MachineId.GetFingerprint();

            int violations = 0, unreadable = 0;
            WaitFor(goFile);
            for (int i = 0; i < iterations; i++)
            {
                // Half the calls legitimately move a value (start earlier, seen
                // later); half try to move each the forbidden way.
                var candidate = i % 2 == 0
                    ? start0.AddDays(rnd.Next(1, 30))
                    : start0.AddMinutes(-rnd.Next(1, 600));
                var now = i % 2 == 0
                    ? seen0.AddDays(-rnd.Next(1, 30))
                    : seen0.AddMinutes(rnd.Next(1, 600));

                TrialAnchor.Reconcile(sharedKey, legacyKey, fp, candidate, now);

                var stored = TrialAnchor.Read(sharedKey, fp);
                if (!stored.HasValue) { unreadable++; continue; }
                if (stored.Value.Start > start0 || stored.Value.Seen < seen0) violations++;
            }

            Console.WriteLine($"violations={violations} unreadable={unreadable}");
            return 0;
        }

        /// <summary>
        /// Runs a saved licence-server reply through the real parser. For
        /// checking a live reply by hand; prints only what the parser concluded.
        /// </summary>
        private static int ParseReply(string path)
        {
            var r = SupervertalerLicence.ParseLemonSqueezyResponse(File.ReadAllText(path, Encoding.UTF8));
            Console.WriteLine($"understood={r.Understood} valid={r.Valid} status={r.Status} fromAnotherStore={r.FromAnotherStore}");
            return 0;
        }

        /// <summary>Starts the licence exactly as a product does, and reports what it found.</summary>
        private static int Open(string shared, string legacy, string anchorKey, string legacyAnchorKey, string goFile)
        {
            WaitFor(goFile);
            var licence = new SupervertalerLicence(shared, legacy, anchorKey, legacyAnchorKey);
            Console.WriteLine(licence.State + " " + licence.TrialEndsUtc.Ticks.ToString(CultureInfo.InvariantCulture)
                + " " + licence.HasKey);
            return 0;
        }
    }
}
