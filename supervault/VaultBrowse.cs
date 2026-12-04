using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading;
using Microsoft.Data.Sqlite;

namespace Supervertaler.Core.SuperVault
{
    /// <summary>Which side of a unit a search looks in.</summary>
    public enum VaultSearchIn { Both, Source, Target }

    /// <summary>
    /// Which units an export or the EverTM browser takes: a language pair, origins, field values, a text search, dates
    /// and a user. Every part is optional; an empty filter takes everything. Turned into one SQL WHERE clause over
    /// <c>units u</c> (<see cref="Where"/>), so the work is SQLite's, never a list in memory: a field value is found
    /// through the unit_vals_val index; a search, a date or a user is one pass over the units (measured on a real
    /// EverTM of 877,620 units: 0.2-0.5 s).
    /// </summary>
    public sealed class VaultFilter
    {
        /// <summary>One base language pair in the store's (alphabetical) order, as <see cref="VaultHolding.Pair"/> ("en|nl"); null for all.</summary>
        public string Pair;
        /// <summary>Which language of <see cref="Pair"/> is the source, for <see cref="SearchIn"/> and sorting by source or target. Null: the pair's first.</summary>
        public string SourceLang;
        /// <summary>Origins to take ("" for units without one); null for all.</summary>
        public ICollection<string> Origins;
        /// <summary>Per field, the values to take: a unit with any of them (exact match). Different fields must all match.</summary>
        public Dictionary<string, List<string>> Fields = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        /// <summary>Per field, text one of its values must contain (case ignored for A-Z): what the browser's and the export window's filter boxes give.</summary>
        public Dictionary<string, string> FieldsContaining = new Dictionary<string, string>(StringComparer.Ordinal);
        /// <summary>Text the source, the target or either contains (case ignored for A-Z only, as SQLite's LIKE). Tag codes are part of the text.</summary>
        public string Search;
        public VaultSearchIn SearchIn = VaultSearchIn.Both;
        /// <summary>Created or changed on or after From and before To (UTC). Units without that date never match a date limit.</summary>
        public DateTime? CreatedFrom, CreatedTo, ChangedFrom, ChangedTo;
        /// <summary>Text the name of the user who created or last changed the unit contains (case ignored for A-Z).</summary>
        public string User;

        /// <summary>Takes everything.</summary>
        public bool IsEmpty =>
            Pair == null && Origins == null && !Fields.Any(f => f.Value != null && f.Value.Count > 0) && !FieldsContaining.Any(f => !string.IsNullOrEmpty(f.Value)) && string.IsNullOrEmpty(Search) &&
            CreatedFrom == null && CreatedTo == null && ChangedFrom == null && ChangedTo == null && string.IsNullOrEmpty(User);

        /// <summary>The pair's two languages, the source first. Null without a pair.</summary>
        public (string Source, string Target)? Direction
        {
            get
            {
                if (Pair == null) return null;
                var l = Pair.Split('|');
                if (l.Length != 2) throw new ArgumentException("A language pair is two base languages, as \"en|nl\".", nameof(Pair));
                return SourceLang == l[1] ? (l[1], l[0]) : (l[0], l[1]);
            }
        }

        /// <summary>The column holding the source text: text_a, unless the pair's second language is the source.</summary>
        internal string SourceColumn => Direction is var d && d != null && Pair.Split('|')[1] == d.Value.Source ? "u.text_b" : "u.text_a";
        internal string TargetColumn => SourceColumn == "u.text_a" ? "u.text_b" : "u.text_a";

        public VaultFilter Copy()
        {
            var f = (VaultFilter)MemberwiseClone();
            f.Origins = Origins?.ToList();
            f.Fields = Fields.ToDictionary(x => x.Key, x => x.Value?.ToList(), StringComparer.Ordinal);
            f.FieldsContaining = new Dictionary<string, string>(FieldsContaining, StringComparer.Ordinal);
            return f;
        }

        /// <summary>
        /// The WHERE clause (" WHERE ...", or "" for everything) over <c>units u</c>, with its parameters added to
        /// <paramref name="cmd"/>. No value ever becomes part of the SQL text. Origins go into a temporary table
        /// (allowed on a read-only connection), so there is no limit on how many; it is created or emptied here, so
        /// one connection can run several filters in turn.
        /// </summary>
        internal string Where(SqliteCommand cmd)
        {
            var where = new List<string>();
            if (Origins != null)
            {
                var text = cmd.CommandText;
                cmd.CommandText = "CREATE TEMP TABLE IF NOT EXISTS chosen (origin TEXT PRIMARY KEY)";
                cmd.ExecuteNonQuery();
                cmd.CommandText = "DELETE FROM temp.chosen";
                cmd.ExecuteNonQuery();
                cmd.CommandText = "INSERT OR IGNORE INTO temp.chosen VALUES ($o)";
                var p = cmd.Parameters.Add("$o", SqliteType.Text);
                foreach (var o in Origins) { p.Value = o ?? ""; cmd.ExecuteNonQuery(); }
                cmd.Parameters.Remove(p);
                cmd.CommandText = text;
                where.Add("COALESCE(u.origin, '') IN (SELECT origin FROM temp.chosen)");
            }
            if (Pair != null)
            {
                var langs = Pair.Split('|');
                if (langs.Length != 2) throw new ArgumentException("A language pair is two base languages, as \"en|nl\".", nameof(Pair));
                where.Add("u.lang_a = $pa AND u.lang_b = $pb");
                cmd.Parameters.AddWithValue("$pa", langs[0]);
                cmd.Parameters.AddWithValue("$pb", langs[1]);
            }
            int fi = 0;
            foreach (var f in Fields.Where(x => x.Value != null && x.Value.Count > 0))
            {
                var names = new List<string>();
                cmd.Parameters.AddWithValue("$fn" + fi, f.Key);
                int vi = 0;
                foreach (var v in f.Value.Distinct())
                {
                    var n = "$fv" + fi + "_" + vi++;
                    names.Add(n);
                    cmd.Parameters.AddWithValue(n, v ?? "");
                }
                where.Add("u.id IN (SELECT uv.unit_id FROM unit_vals uv WHERE uv.val_id IN (SELECT id FROM vals WHERE field = $fn" + fi + " AND value IN (" + string.Join(", ", names) + ")))");
                fi++;
            }
            foreach (var f in FieldsContaining.Where(x => !string.IsNullOrEmpty(x.Value)))
            {
                cmd.Parameters.AddWithValue("$cn" + fi, f.Key);
                cmd.Parameters.AddWithValue("$cv" + fi, "%" + EscapeLike(f.Value) + "%");
                where.Add("u.id IN (SELECT uv.unit_id FROM unit_vals uv WHERE uv.val_id IN (SELECT id FROM vals WHERE field = $cn" + fi + " AND value LIKE $cv" + fi + " ESCAPE '\\'))");
                fi++;
            }
            if (!string.IsNullOrEmpty(Search))
            {
                cmd.Parameters.AddWithValue("$s", "%" + EscapeLike(Search) + "%");
                string src = Pair == null ? null : SourceColumn, trg = Pair == null ? null : TargetColumn;
                if (SearchIn == VaultSearchIn.Source && src != null) where.Add(src + " LIKE $s ESCAPE '\\'");
                else if (SearchIn == VaultSearchIn.Target && trg != null) where.Add(trg + " LIKE $s ESCAPE '\\'");
                else where.Add("(u.text_a LIKE $s ESCAPE '\\' OR u.text_b LIKE $s ESCAPE '\\')");
            }
            void Date(string column, DateTime? from, DateTime? to, string name)
            {
                if (from != null) { where.Add(column + " >= $" + name + "f"); cmd.Parameters.AddWithValue("$" + name + "f", VaultFields.ToSeconds(from.Value)); }
                if (to != null) { where.Add(column + " < $" + name + "t"); cmd.Parameters.AddWithValue("$" + name + "t", VaultFields.ToSeconds(to.Value)); }
            }
            Date("u.created", CreatedFrom, CreatedTo, "cr");
            Date("u.changed", ChangedFrom, ChangedTo, "ch");
            if (!string.IsNullOrEmpty(User))
            {
                cmd.Parameters.AddWithValue("$user", "%" + EscapeLike(User) + "%");
                where.Add("(u.created_by IN (SELECT id FROM vals WHERE field = '@user' AND value LIKE $user ESCAPE '\\') OR u.changed_by IN (SELECT id FROM vals WHERE field = '@user' AND value LIKE $user ESCAPE '\\'))");
            }
            return where.Count == 0 ? "" : " WHERE " + string.Join(" AND ", where);
        }

        /// <summary>How many units this filter takes: one pass at most (a second at a million units). Off the UI thread; stops when <paramref name="cancel"/> fires.</summary>
        public long Count(string store, CancellationToken cancel)
        {
            if (!System.IO.File.Exists(store)) return 0;
            using (var c = VaultStore.Open(store, readOnly: true))
            using (var cmd = c.CreateCommand())
            using (cancel.Register(() => { try { SQLitePCL.raw.sqlite3_interrupt(c.Handle); } catch { } }))
            {
                try
                {
                    var where = Where(cmd);
                    cmd.CommandText = "SELECT count(*) FROM units u" + where;
                    return Convert.ToInt64(cmd.ExecuteScalar(), CultureInfo.InvariantCulture);
                }
                catch (SqliteException ex) when (ex.SqliteErrorCode == 9) { throw new OperationCanceledException(cancel); }
            }
        }

        /// <summary>
        /// Which language codes and directions the units this filter takes were stored with: one GROUP BY over them
        /// (about as long as <see cref="Count"/>), so call it off the UI thread. Stop interrupts SQLite.
        /// </summary>
        public VaultCodeCounts Codes(string store, CancellationToken cancel)
        {
            var counts = new VaultCodeCounts();
            if (!System.IO.File.Exists(store)) return counts;
            using (var c = VaultStore.Open(store, readOnly: true))
            using (var cmd = c.CreateCommand())
            using (cancel.Register(() => { try { SQLitePCL.raw.sqlite3_interrupt(c.Handle); } catch { } }))
            {
                try
                {
                    var where = Where(cmd);
                    cmd.CommandText = "SELECT lang_a, lang_b, variant, count(*) FROM units u" + where + " GROUP BY 1, 2, 3";
                    using (var r = cmd.ExecuteReader())
                        while (r.Read())
                        {
                            var (src, _, trg, _) = VaultExport.Orient(r.GetString(0), "", r.GetString(1), "", r.IsDBNull(2) ? null : r.GetString(2));
                            counts.Add(src, trg, r.GetInt64(3));
                        }
                }
                catch (SqliteException ex) when (ex.SqliteErrorCode == 9) { throw new OperationCanceledException(cancel); }
            }
            return counts;
        }

        static string EscapeLike(string s) => s.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_");
    }

    /// <summary>What the browser sorts by.</summary>
    public enum VaultSortBy { Stored, Source, Target, Created, Changed, ChangedBy, Added, Origin, Field }

    public sealed class VaultSort
    {
        public VaultSortBy By = VaultSortBy.Stored;
        /// <summary>For <see cref="VaultSortBy.Field"/>: the field (a unit with several values sorts by the first in alphabetical order).</summary>
        public string Field;
        public bool Descending;
    }

    /// <summary>One row of the EverTM browser: a stored unit, oriented to the browser's direction.</summary>
    public sealed class VaultBrowseRow
    {
        /// <summary>The row's place in the result, from 0.</summary>
        public long Index;
        public long UnitId;
        /// <summary>The unit has gone from EverTM since the result was made (removed or edited meanwhile).</summary>
        public bool Missing;
        public string SourceLang, TargetLang;   // base languages
        public string SourceRaw, TargetRaw;     // tag codes included
        public string Variant, Origin;
        public DateTime? Created, Changed, Added;   // UTC
        public string CreatedBy, ChangedBy;
        public List<(string Field, string Value)> Fields = new List<(string, string)>();

        /// <summary>The values of one field, joined with "; ".</summary>
        public string FieldText(string field) => string.Join("; ", Fields.Where(f => f.Field == field).Select(f => f.Value));

        /// <summary>As a lookup result, for the Edit window and for removing it (<see cref="VaultLibrary.Remove"/>, <see cref="VaultLibrary.Edit"/>).</summary>
        public VaultCandidate ToCandidate() => new VaultCandidate
        {
            Id = UnitId.ToString(CultureInfo.InvariantCulture),
            SourceRaw = SourceRaw, TargetRaw = TargetRaw, Variant = Variant,
            Fields = Fields.ToList(), Created = Created, Changed = Changed, CreatedBy = CreatedBy, ChangedBy = ChangedBy, Added = Added,
        };
    }

    /// <summary>
    /// The EverTM browser's view of the store. <see cref="Run"/> writes the ids of the units a filter takes, in the
    /// chosen order, into a temporary table on this object's own read-only connection; <see cref="Rows"/> then reads
    /// any stretch of them by position (a primary-key range, milliseconds wherever it is). So the browser never holds
    /// more than the rows on screen, whatever EverTM's size: at 877,620 units a run over everything takes about a
    /// second, sorted by a field about 3 s (measured on a real EverTM); 10 million units take about 12 times as long,
    /// in the background, and can be stopped. The temporary table lives in SQLite's temp file, not in this process.
    ///
    /// The store is not locked meanwhile: other Studios learn, import and remove as usual. A unit removed after the run
    /// comes back from <see cref="Rows"/> as <see cref="VaultBrowseRow.Missing"/> until the next run.
    ///
    /// One connection, so one call at a time: <see cref="Run"/> and <see cref="Rows"/> take a lock. Call Run off the UI
    /// thread; Rows is quick enough for it, but returns nothing (rather than wait) while a Run is going.
    /// </summary>
    public sealed class VaultBrowser : IDisposable
    {
        readonly SqliteConnection _c;
        readonly object _lock = new object();
        VaultFilter _filter;
        bool _running;

        public string StorePath { get; }
        /// <summary>Units in the last finished run.</summary>
        public long Count { get; private set; }
        /// <summary>The filter of the last finished run (a copy), e.g. for exporting what is shown.</summary>
        public VaultFilter Filter { get { lock (_lock) return _filter?.Copy(); } }

        public VaultBrowser(string store)
        {
            StorePath = store;
            _c = VaultStore.Open(store, readOnly: true);
        }

        /// <summary>Makes the result for <paramref name="filter"/> in <paramref name="sort"/>'s order; returns the number of units. Throws OperationCanceledException when stopped (the previous result is then gone: Count 0).</summary>
        public long Run(VaultFilter filter, VaultSort sort, CancellationToken cancel)
        {
            filter = filter?.Copy() ?? new VaultFilter();
            sort = sort ?? new VaultSort();
            lock (_lock)
            {
                _running = true;
                Count = 0;
                _filter = null;
                try
                {
                    VaultStore.Exec(_c, "DROP TABLE IF EXISTS temp.shown");
                    VaultStore.Exec(_c, "CREATE TEMP TABLE shown (pos INTEGER PRIMARY KEY, unit_id INTEGER NOT NULL)");
                    using (var cmd = _c.CreateCommand())
                    using (cancel.Register(() => { try { SQLitePCL.raw.sqlite3_interrupt(_c.Handle); } catch { } }))
                    {
                        cancel.ThrowIfCancellationRequested();
                        if (sort.By == VaultSortBy.Field)
                        {
                            cmd.CommandText = "DROP TABLE IF EXISTS temp.sortkey";
                            cmd.ExecuteNonQuery();
                            cmd.CommandText = "CREATE TEMP TABLE sortkey (unit_id INTEGER PRIMARY KEY, k TEXT)";
                            cmd.ExecuteNonQuery();
                            cmd.CommandText = "INSERT INTO temp.sortkey SELECT uv.unit_id, min(v.value) FROM vals v JOIN unit_vals uv ON uv.val_id = v.id WHERE v.field = $sortfield GROUP BY uv.unit_id";
                            cmd.Parameters.AddWithValue("$sortfield", sort.Field ?? "");
                            cmd.ExecuteNonQuery();
                            cmd.Parameters.Clear();
                        }
                        var where = filter.Where(cmd);
                        cmd.CommandText = "INSERT INTO temp.shown (unit_id) SELECT u.id FROM units u" + where + " ORDER BY " + OrderBy(filter, sort, cmd);
                        cmd.ExecuteNonQuery();
                        cancel.ThrowIfCancellationRequested();
                        cmd.Parameters.Clear();
                        cmd.CommandText = "SELECT count(*) FROM temp.shown";
                        Count = Convert.ToInt64(cmd.ExecuteScalar(), CultureInfo.InvariantCulture);
                    }
                    _filter = filter;
                    return Count;
                }
                catch (SqliteException ex) when (ex.SqliteErrorCode == 9)   // SQLITE_INTERRUPT: Stop
                {
                    try { VaultStore.Exec(_c, "DROP TABLE IF EXISTS temp.shown"); } catch { }
                    Count = 0;
                    _filter = null;
                    throw new OperationCanceledException(cancel);
                }
                catch
                {
                    try { VaultStore.Exec(_c, "DROP TABLE IF EXISTS temp.shown"); } catch { }
                    Count = 0;
                    _filter = null;   // no result: Rows returns nothing until the next run
                    throw;
                }
                finally { _running = false; }
            }
        }

        static string OrderBy(VaultFilter f, VaultSort s, SqliteCommand cmd)
        {
            string dir = s.Descending ? " DESC" : "";
            // Units without a value sort last either way, then by id, so the order is the same every time.
            string Last(string expr) => "(" + expr + ") IS NULL, " + expr + dir + ", u.id";
            switch (s.By)
            {
                case VaultSortBy.Source: return f.SourceColumn + " COLLATE NOCASE" + dir + ", u.id";
                case VaultSortBy.Target: return f.TargetColumn + " COLLATE NOCASE" + dir + ", u.id";
                case VaultSortBy.Created: return Last("u.created");
                case VaultSortBy.Changed: return Last("u.changed");
                case VaultSortBy.Added: return Last("u.added");
                case VaultSortBy.Origin: return Last("u.origin");
                case VaultSortBy.ChangedBy: return Last("(SELECT value FROM vals WHERE id = u.changed_by)");
                case VaultSortBy.Field:
                    // The units with that field and their first value go into a small table first (one pass over the
                    // field's values through unit_vals_val); each unit then costs one primary-key lookup in it. A
                    // correlated subquery per unit took 5.8 s at 877,620 units; this about a second.
                    return Last("(SELECT k FROM temp.sortkey WHERE unit_id = u.id)");
                default: return "u.id" + dir;
            }
        }

        /// <summary>Rows <paramref name="first"/> to first + count - 1 of the last run (fewer at the end). Empty while a run is going.</summary>
        public List<VaultBrowseRow> Rows(long first, int count)
        {
            var rows = new List<VaultBrowseRow>();
            if (count <= 0 || first < 0) return rows;
            if (!Monitor.TryEnter(_lock)) return rows;
            try
            {
                if (_running || _filter == null) return rows;
                var dir = _filter.Direction;
                using (var cmd = _c.CreateCommand())
                {
                    cmd.CommandText = "SELECT s.pos, s.unit_id, " + VaultStore.IndexColumns.Replace("u.id, ", "") + ", u.origin " +
                                      "FROM temp.shown s LEFT JOIN units u ON u.id = s.unit_id WHERE s.pos BETWEEN $f AND $l ORDER BY s.pos";
                    cmd.Parameters.AddWithValue("$f", first + 1);
                    cmd.Parameters.AddWithValue("$l", first + count);
                    using (var r = cmd.ExecuteReader())
                        while (r.Read())
                        {
                            var row = new VaultBrowseRow { Index = r.GetInt64(0) - 1, UnitId = r.GetInt64(1) };
                            rows.Add(row);
                            if (r.IsDBNull(2)) { row.Missing = true; continue; }
                            string la = r.GetString(2), ta = r.GetString(3), lb = r.GetString(4), tb = r.GetString(5);
                            bool flip = dir != null ? dir.Value.Source == lb && la != lb : false;
                            (row.SourceLang, row.SourceRaw, row.TargetLang, row.TargetRaw) = flip ? (lb, tb, la, ta) : (la, ta, lb, tb);
                            row.Variant = r.IsDBNull(6) ? null : r.GetString(6);
                            var m = VaultStore.ReadIndexMeta(r, 7);
                            row.Created = m.Created == null ? (DateTime?)null : VaultFields.FromSeconds(m.Created.Value);
                            row.Changed = m.Changed == null ? (DateTime?)null : VaultFields.FromSeconds(m.Changed.Value);
                            row.CreatedBy = m.CreatedBy; row.ChangedBy = m.ChangedBy;
                            if (m.Added != null && DateTime.TryParse(m.Added, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var added)) row.Added = added;
                            if (m.Fields != null) row.Fields = VaultFields.Order.SelectMany(o => m.Fields.Where(x => x.Field == o)).Concat(m.Fields.Where(x => !VaultFields.Order.Contains(x.Field))).ToList();
                            row.Origin = r.IsDBNull(13) ? null : r.GetString(13);
                        }
                }
            }
            finally { Monitor.Exit(_lock); }
            return rows;
        }

        /// <summary>
        /// Values EverTM holds for <paramref name="field"/> ("@user" for users) that some unit still has, containing
        /// <paramref name="contains"/> (null for any), alphabetically, at most <paramref name="max"/>. For the filter
        /// lists: a field with 100,000 values (Document, at scale) is narrowed by typing, never listed whole.
        /// </summary>
        public static List<string> Values(string store, string field, string contains, int max)
        {
            var list = new List<string>();
            if (!System.IO.File.Exists(store)) return list;
            using (var c = VaultStore.Open(store, readOnly: true))
            using (var cmd = c.CreateCommand())
            {
                // Users are units' columns, not unit_vals rows, and those columns have no index: a user whose units are
                // all gone is still listed (rare, and harmless: the filter then finds nothing).
                cmd.CommandText = "SELECT value FROM vals v WHERE field = $f" + (string.IsNullOrEmpty(contains) ? "" : " AND value LIKE $c ESCAPE '\\'") +
                                  (field == "@user" ? "" : " AND EXISTS (SELECT 1 FROM unit_vals uv WHERE uv.val_id = v.id)") +
                                  " ORDER BY value COLLATE NOCASE LIMIT $max";
                cmd.Parameters.AddWithValue("$f", field);
                if (!string.IsNullOrEmpty(contains)) cmd.Parameters.AddWithValue("$c", "%" + contains.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_") + "%");
                cmd.Parameters.AddWithValue("$max", max);
                using (var r = cmd.ExecuteReader()) while (r.Read()) list.Add(r.GetString(0));
            }
            return list;
        }

        public void Dispose()
        {
            lock (_lock) { try { _c.Dispose(); } catch { } }
        }
    }
    /// <summary>The language codes and directions a set of units was stored with (<see cref="VaultFilter.Codes"/>).</summary>
    public sealed class VaultCodeCounts
    {
        /// <summary>Base language ("nl") to its codes as stored ("nl", "nl-NL", "nl-BE") and their units.</summary>
        public readonly Dictionary<string, Dictionary<string, long>> ByLanguage = new Dictionary<string, Dictionary<string, long>>(StringComparer.Ordinal);
        /// <summary>Base language to the units stored with it as the source.</summary>
        public readonly Dictionary<string, long> BySource = new Dictionary<string, long>(StringComparer.Ordinal);
        public long Units { get; private set; }

        internal void Add(string source, string target, long units)
        {
            Units += units;
            foreach (var code in new[] { source, target })
            {
                var lang = VaultMarkup.BaseLanguage(code);
                if (!ByLanguage.TryGetValue(lang, out var codes)) ByLanguage[lang] = codes = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
                codes.TryGetValue(code, out var n);
                codes[code] = n + units;
            }
            var s = VaultMarkup.BaseLanguage(source);
            BySource.TryGetValue(s, out var m);
            BySource[s] = m + units;
        }

        /// <summary>The codes of <paramref name="lang"/>, most units first.</summary>
        public List<(string Code, long Units)> CodesOf(string lang) =>
            ByLanguage.TryGetValue(lang ?? "", out var codes)
                ? codes.OrderByDescending(kv => kv.Value).ThenBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => (kv.Key, kv.Value)).ToList()
                : new List<(string, long)>();

        /// <summary>
        /// The code to propose for a file of one pair: the commonest code with a country or region ("nl-NL"), since a
        /// TM in another tool is nearly always made for one; the language alone ("nl") when the units have none.
        /// </summary>
        public string DefaultCode(string lang)
        {
            var codes = CodesOf(lang);
            foreach (var (code, _) in codes) if (code.Contains("-") && !string.Equals(code, lang, StringComparison.OrdinalIgnoreCase)) return code;
            return codes.Count > 0 ? codes[0].Code : lang;
        }

        /// <summary>"nl 868,488, nl-NL 6,393, nl-BE 1,090".</summary>
        public string Describe(string lang, CultureInfo culture) =>
            string.Join(", ", CodesOf(lang).Select(c => c.Code + " " + c.Units.ToString("N0", culture)));
    }
}
