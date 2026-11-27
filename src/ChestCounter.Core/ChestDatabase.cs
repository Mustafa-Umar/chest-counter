using System.Globalization;
using ChestCounter.ReplayReader;
using Microsoft.Data.Sqlite;

namespace ChestCounter.Core;

/// <summary>
/// Permanent chest history in a single SQLite file. The total lives here, not in the replay files,
/// so replays can be deleted without losing anything.
/// </summary>
public sealed class ChestDatabase
{
    private readonly string _connectionString;
    private readonly object _writeLock = new();

    public string FilePath { get; }

    public ChestDatabase(string filePath)
    {
        FilePath = filePath;
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(filePath))!);
        _connectionString = new SqliteConnectionStringBuilder { DataSource = filePath, ForeignKeys = true }.ToString();
        Migrate();
    }

    public static string DefaultPath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ChestCounter", "chestcounter.db");

    private SqliteConnection Open()
    {
        var c = new SqliteConnection(_connectionString);
        c.Open();
        return c;
    }

    private void Migrate()
    {
        using var c = Open();
        Exec(c, """
            PRAGMA journal_mode = WAL;
            CREATE TABLE IF NOT EXISTS matches(
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                replay_key TEXT NOT NULL UNIQUE,
                file_name TEXT NOT NULL,
                file_path TEXT NOT NULL,
                file_size INTEGER NOT NULL,
                recorded_at TEXT,
                imported_at TEXT NOT NULL,
                fortnite_build TEXT,
                playlist TEXT,
                status TEXT NOT NULL,
                error TEXT,
                attempts INTEGER NOT NULL DEFAULT 1,
                file_deleted_at TEXT
            );
            CREATE INDEX IF NOT EXISTS ix_matches_path ON matches(file_path);
            CREATE TABLE IF NOT EXISTS match_chests(
                match_id INTEGER NOT NULL REFERENCES matches(id) ON DELETE CASCADE,
                class_path TEXT NOT NULL,
                chest_type TEXT NOT NULL,
                count INTEGER NOT NULL,
                PRIMARY KEY(match_id, class_path)
            );
            CREATE TABLE IF NOT EXISTS manual_adjustments(
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                at TEXT NOT NULL,
                chest_type TEXT NOT NULL,
                delta INTEGER NOT NULL,
                note TEXT
            );
            CREATE TABLE IF NOT EXISTS cleanup_log(
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                at TEXT NOT NULL,
                file_name TEXT NOT NULL,
                bytes INTEGER NOT NULL,
                match_id INTEGER,
                chests INTEGER,
                mode TEXT NOT NULL,
                reason TEXT NOT NULL
            );
            CREATE TABLE IF NOT EXISTS class_overrides(class_path TEXT PRIMARY KEY, include INTEGER NOT NULL);
            CREATE TABLE IF NOT EXISTS seen_classes(class_path TEXT PRIMARY KEY, first_seen TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS settings(key TEXT PRIMARY KEY, value TEXT NOT NULL);
            """);

        // v0.2: how many of the counted chests were broken rather than opened.
        if (!ColumnExists(c, "match_chests", "broken"))
        {
            Exec(c, "ALTER TABLE match_chests ADD COLUMN broken INTEGER NOT NULL DEFAULT 0");
        }
    }

    private static bool ColumnExists(SqliteConnection c, string table, string column)
    {
        using var cmd = c.CreateCommand();
        cmd.CommandText = $"PRAGMA table_info({table})";
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            if (string.Equals(r.GetString(1), column, StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }

    // ---- matches ---------------------------------------------------------------------------

    public MatchRecord? FindByKey(string replayKey) => QueryMatches("WHERE replay_key = $p", replayKey).FirstOrDefault();

    public MatchRecord? FindByPath(string filePath) =>
        QueryMatches("WHERE file_path = $p COLLATE NOCASE ORDER BY id DESC", Path.GetFullPath(filePath)).FirstOrDefault();

    public List<MatchRecord> GetMatches() => QueryMatches("ORDER BY COALESCE(recorded_at, imported_at) DESC", null);

    /// <summary>Insert a new match, or replace a previous failed attempt (same id) with the new result.</summary>
    public long SaveMatch(MatchRecord m, long? replaceId = null)
    {
        lock (_writeLock)
        {
            using var c = Open();
            using var tx = c.BeginTransaction();

            if (replaceId is long oldId)
            {
                Exec(c, "DELETE FROM match_chests WHERE match_id = $id", ("$id", oldId));
                Exec(c, """
                    UPDATE matches SET replay_key=$key, file_name=$name, file_path=$path, file_size=$size, recorded_at=$rec,
                        imported_at=$imp, fortnite_build=$build, playlist=$pl, status=$st, error=$err,
                        attempts = attempts + 1, file_deleted_at=NULL
                    WHERE id=$id
                    """, MatchParams(m).Append(("$id", oldId)).ToArray());
                m.Id = oldId;
            }
            else
            {
                Exec(c, """
                    INSERT INTO matches(replay_key, file_name, file_path, file_size, recorded_at, imported_at, fortnite_build, playlist, status, error)
                    VALUES($key, $name, $path, $size, $rec, $imp, $build, $pl, $st, $err)
                    """, MatchParams(m).ToArray());
                m.Id = Scalar<long>(c, "SELECT last_insert_rowid()");
            }

            foreach (var ch in m.Chests)
            {
                Exec(c, "INSERT INTO match_chests(match_id, class_path, chest_type, count, broken) VALUES($id, $cp, $ct, $n, $b)",
                    ("$id", m.Id), ("$cp", ch.ClassPath), ("$ct", ch.ChestType), ("$n", ch.Count), ("$b", ch.Broken));
            }

            tx.Commit();
            return m.Id;
        }
    }

    private static IEnumerable<(string, object?)> MatchParams(MatchRecord m) => new (string, object?)[]
    {
        ("$key", m.ReplayKey), ("$name", m.FileName), ("$path", Path.GetFullPath(m.FilePath)), ("$size", m.FileSize),
        ("$rec", Iso(m.RecordedAt)), ("$imp", Iso(m.ImportedAt)), ("$build", m.FortniteBuild), ("$pl", m.Playlist),
        ("$st", m.Status.ToString()), ("$err", m.Error),
    };

    public void MarkFileDeleted(long matchId, DateTime at)
    {
        lock (_writeLock)
        {
            using var c = Open();
            Exec(c, "UPDATE matches SET file_deleted_at = $at WHERE id = $id", ("$at", Iso(at)), ("$id", matchId));
        }
    }

    private List<MatchRecord> QueryMatches(string tail, string? param)
    {
        using var c = Open();
        var list = new List<MatchRecord>();
        using (var cmd = c.CreateCommand())
        {
            cmd.CommandText = "SELECT id, replay_key, file_name, file_path, file_size, recorded_at, imported_at, fortnite_build, playlist, status, error, attempts, file_deleted_at FROM matches " + tail;
            if (param != null) cmd.Parameters.AddWithValue("$p", param);
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                list.Add(new MatchRecord
                {
                    Id = r.GetInt64(0),
                    ReplayKey = r.GetString(1),
                    FileName = r.GetString(2),
                    FilePath = r.GetString(3),
                    FileSize = r.GetInt64(4),
                    RecordedAt = ParseIso(r.IsDBNull(5) ? null : r.GetString(5)),
                    ImportedAt = ParseIso(r.GetString(6)) ?? DateTime.MinValue,
                    FortniteBuild = r.IsDBNull(7) ? null : r.GetString(7),
                    Playlist = r.IsDBNull(8) ? null : r.GetString(8),
                    Status = Enum.Parse<MatchStatus>(r.GetString(9)),
                    Error = r.IsDBNull(10) ? null : r.GetString(10),
                    Attempts = r.GetInt32(11),
                    FileDeletedAt = ParseIso(r.IsDBNull(12) ? null : r.GetString(12)),
                });
            }
        }

        if (list.Count == 0) return list;

        var byId = list.ToDictionary(m => m.Id);
        using (var cmd = c.CreateCommand())
        {
            cmd.CommandText = $"SELECT match_id, class_path, count, broken FROM match_chests WHERE match_id IN ({string.Join(",", byId.Keys)})";
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                var path = r.GetString(1);
                // Re-classify on read, so improved chest-type rules apply to old matches too.
                byId[r.GetInt64(0)].Chests.Add(new MatchChestRow(path, ChestTypes.Classify(path, null), r.GetInt32(2), r.GetInt32(3)));
            }
        }
        return list;
    }

    // ---- manual adjustments ----------------------------------------------------------------

    public long AddAdjustment(string chestType, int delta, string? note = null)
    {
        lock (_writeLock)
        {
            using var c = Open();
            Exec(c, "INSERT INTO manual_adjustments(at, chest_type, delta, note) VALUES($at, $t, $d, $n)",
                ("$at", Iso(DateTime.Now)), ("$t", chestType), ("$d", delta), ("$n", note));
            return Scalar<long>(c, "SELECT last_insert_rowid()");
        }
    }

    public void DeleteAdjustment(long id)
    {
        lock (_writeLock)
        {
            using var c = Open();
            Exec(c, "DELETE FROM manual_adjustments WHERE id = $id", ("$id", id));
        }
    }

    public List<ManualAdjustment> GetAdjustments()
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT id, at, chest_type, delta, note FROM manual_adjustments ORDER BY id DESC";
        using var r = cmd.ExecuteReader();
        var list = new List<ManualAdjustment>();
        while (r.Read())
        {
            list.Add(new ManualAdjustment(r.GetInt64(0), ParseIso(r.GetString(1)) ?? DateTime.MinValue, r.GetString(2), r.GetInt32(3), r.IsDBNull(4) ? null : r.GetString(4)));
        }
        return list;
    }

    // ---- container classes -----------------------------------------------------------------

    public void RecordSeenClasses(IEnumerable<string> classPaths)
    {
        lock (_writeLock)
        {
            using var c = Open();
            foreach (var p in classPaths)
            {
                Exec(c, "INSERT OR IGNORE INTO seen_classes(class_path, first_seen) VALUES($p, $at)", ("$p", p), ("$at", Iso(DateTime.Now)));
            }
        }
    }

    /// <summary>Force a class in or out of the count. null removes the override (back to the default rule).</summary>
    public void SetClassOverride(string classPath, bool? include)
    {
        lock (_writeLock)
        {
            using var c = Open();
            if (include is bool inc)
                Exec(c, "INSERT INTO class_overrides(class_path, include) VALUES($p, $i) ON CONFLICT(class_path) DO UPDATE SET include = $i", ("$p", classPath), ("$i", inc ? 1 : 0));
            else
                Exec(c, "DELETE FROM class_overrides WHERE class_path = $p", ("$p", classPath));
        }
    }

    public Dictionary<string, bool> GetClassOverrides()
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT class_path, include FROM class_overrides";
        using var r = cmd.ExecuteReader();
        var d = new Dictionary<string, bool>(StringComparer.Ordinal);
        while (r.Read()) d[r.GetString(0)] = r.GetInt32(1) == 1;
        return d;
    }

    public List<ContainerClassInfo> GetContainerClasses()
    {
        var overrides = GetClassOverrides();
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT class_path, first_seen FROM seen_classes ORDER BY class_path";
        using var r = cmd.ExecuteReader();
        var list = new List<ContainerClassInfo>();
        while (r.Read())
        {
            var path = r.GetString(0);
            var type = ChestTypes.Classify(path, null);
            var overridden = overrides.TryGetValue(path, out var inc);
            list.Add(new ContainerClassInfo(path, type, overridden ? inc : ChestTypes.IsChest(type), overridden, ParseIso(r.GetString(1)) ?? DateTime.MinValue));
        }
        return list;
    }

    /// <summary>Does this class count towards the total? Overrides win; otherwise only real chests count.</summary>
    public static bool IsIncluded(string classPath, IReadOnlyDictionary<string, bool> overrides) =>
        overrides.TryGetValue(classPath, out var inc) ? inc : ChestTypes.IsChest(ChestTypes.Classify(classPath, null));

    // ---- totals ----------------------------------------------------------------------------

    public Totals GetTotals(int startingCount)
    {
        var overrides = GetClassOverrides();
        var byType = new Dictionary<string, int>();
        var fromReplays = 0;
        var broken = 0;

        foreach (var m in GetMatches().Where(m => m.Status == MatchStatus.Ok))
        {
            foreach (var ch in m.Chests.Where(ch => IsIncluded(ch.ClassPath, overrides)))
            {
                byType[ch.ChestType] = byType.GetValueOrDefault(ch.ChestType) + ch.Count;
                fromReplays += ch.Count;
                broken += ch.Broken;
            }
        }

        var fromManual = 0;
        foreach (var a in GetAdjustments())
        {
            byType[a.ChestType] = byType.GetValueOrDefault(a.ChestType) + a.Delta;
            fromManual += a.Delta;
        }

        return new Totals
        {
            StartingCount = startingCount,
            FromReplays = fromReplays,
            BrokenFromReplays = broken,
            FromManual = fromManual,
            ByType = byType.Where(kv => kv.Value != 0).OrderByDescending(kv => kv.Value).Select(kv => (kv.Key, kv.Value)).ToList(),
        };
    }

    // ---- cleanup log -----------------------------------------------------------------------

    public void LogCleanup(string fileName, long bytes, long? matchId, int? chests, DeleteMode mode, string reason)
    {
        lock (_writeLock)
        {
            using var c = Open();
            Exec(c, "INSERT INTO cleanup_log(at, file_name, bytes, match_id, chests, mode, reason) VALUES($at, $f, $b, $m, $c, $mode, $r)",
                ("$at", Iso(DateTime.Now)), ("$f", fileName), ("$b", bytes), ("$m", matchId), ("$c", chests), ("$mode", mode.ToString()), ("$r", reason));
        }
    }

    public List<CleanupLogEntry> GetCleanupLog()
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT id, at, file_name, bytes, match_id, chests, mode, reason FROM cleanup_log ORDER BY id DESC";
        using var r = cmd.ExecuteReader();
        var list = new List<CleanupLogEntry>();
        while (r.Read())
        {
            list.Add(new CleanupLogEntry(r.GetInt64(0), ParseIso(r.GetString(1)) ?? DateTime.MinValue, r.GetString(2), r.GetInt64(3),
                r.IsDBNull(4) ? null : r.GetInt64(4), r.IsDBNull(5) ? null : r.GetInt32(5), Enum.Parse<DeleteMode>(r.GetString(6)), r.GetString(7)));
        }
        return list;
    }

    // ---- settings --------------------------------------------------------------------------

    /// <summary>False on first run (nothing saved yet), so the app can ask for the starting count.</summary>
    public bool HasSavedSettings()
    {
        using var c = Open();
        return Scalar<long>(c, "SELECT COUNT(*) FROM settings") > 0;
    }

    public AppSettings LoadSettings()
    {
        var s = new AppSettings();
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT key, value FROM settings";
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            var v = r.GetString(1);
            switch (r.GetString(0))
            {
                case nameof(AppSettings.DemosFolder): s.DemosFolder = v; break;
                case nameof(AppSettings.StartingCount): s.StartingCount = int.Parse(v, CultureInfo.InvariantCulture); break;
                case nameof(AppSettings.AutoImport): s.AutoImport = bool.Parse(v); break;
                case nameof(AppSettings.CleanupEnabled): s.CleanupEnabled = bool.Parse(v); break;
                case nameof(AppSettings.MaxAgeDays): s.MaxAgeDays = int.Parse(v, CultureInfo.InvariantCulture); break;
                case nameof(AppSettings.MaxTotalGb): s.MaxTotalGb = double.Parse(v, CultureInfo.InvariantCulture); break;
                case nameof(AppSettings.FailedMaxAgeDays): s.FailedMaxAgeDays = int.Parse(v, CultureInfo.InvariantCulture); break;
                case nameof(AppSettings.DeleteMode): s.DeleteMode = Enum.Parse<DeleteMode>(v); break;
                case nameof(AppSettings.HotkeyEnabled): s.HotkeyEnabled = bool.Parse(v); break;
                case nameof(AppSettings.HotkeyChestType): s.HotkeyChestType = v; break;
            }
        }
        return s;
    }

    public void SaveSettings(AppSettings s)
    {
        var values = new (string, string)[]
        {
            (nameof(s.DemosFolder), s.DemosFolder),
            (nameof(s.StartingCount), s.StartingCount.ToString(CultureInfo.InvariantCulture)),
            (nameof(s.AutoImport), s.AutoImport.ToString()),
            (nameof(s.CleanupEnabled), s.CleanupEnabled.ToString()),
            (nameof(s.MaxAgeDays), s.MaxAgeDays.ToString(CultureInfo.InvariantCulture)),
            (nameof(s.MaxTotalGb), s.MaxTotalGb.ToString(CultureInfo.InvariantCulture)),
            (nameof(s.FailedMaxAgeDays), s.FailedMaxAgeDays.ToString(CultureInfo.InvariantCulture)),
            (nameof(s.DeleteMode), s.DeleteMode.ToString()),
            (nameof(s.HotkeyEnabled), s.HotkeyEnabled.ToString()),
            (nameof(s.HotkeyChestType), s.HotkeyChestType),
        };

        lock (_writeLock)
        {
            using var c = Open();
            using var tx = c.BeginTransaction();
            foreach (var (k, v) in values)
            {
                Exec(c, "INSERT INTO settings(key, value) VALUES($k, $v) ON CONFLICT(key) DO UPDATE SET value = $v", ("$k", k), ("$v", v));
            }
            tx.Commit();
        }
    }

    // ---- helpers ---------------------------------------------------------------------------

    private static void Exec(SqliteConnection c, string sql, params (string Name, object? Value)[] ps)
    {
        using var cmd = c.CreateCommand();
        cmd.CommandText = sql;
        foreach (var (n, v) in ps) cmd.Parameters.AddWithValue(n, v ?? DBNull.Value);
        cmd.ExecuteNonQuery();
    }

    private static T Scalar<T>(SqliteConnection c, string sql)
    {
        using var cmd = c.CreateCommand();
        cmd.CommandText = sql;
        return (T)Convert.ChangeType(cmd.ExecuteScalar()!, typeof(T), CultureInfo.InvariantCulture);
    }

    private static string? Iso(DateTime? d) => d?.ToString("o", CultureInfo.InvariantCulture);

    private static DateTime? ParseIso(string? s) =>
        s != null && DateTime.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var d) ? d : null;
}
