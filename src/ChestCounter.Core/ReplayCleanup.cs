namespace ChestCounter.Core;

public sealed record CleanupItem(MatchRecord Match, long Bytes, string Reason);

public sealed class CleanupPlan
{
    public List<CleanupItem> Items { get; } = new();
    public long TotalBytes => Items.Sum(i => i.Bytes);
}

public sealed record CleanupResult(int Deleted, long BytesFreed, List<string> Errors);

/// <summary>
/// Deletes old replay files to save disk space. Safe by design:
///  - only files this app imported (a row in the database) inside the Fortnite Demos folder are ever touched;
///  - counted replays are deleted by age / total size; replays that failed to read are kept longer, for a retry;
///  - files still open in Fortnite are skipped;
///  - the chest total lives in the database, so deleting a replay never changes it.
/// </summary>
public sealed class ReplayCleanup
{
    private readonly ChestDatabase _db;
    private readonly Action<string, DeleteMode> _delete;

    public ReplayCleanup(ChestDatabase db, Action<string, DeleteMode>? delete = null)
    {
        _db = db;
        _delete = delete ?? DeleteFile;
    }

    public CleanupPlan Plan(AppSettings s, DateTime now)
    {
        var plan = new CleanupPlan();

        var withFiles = _db.GetMatches()
            .Where(m => m.FileDeletedAt == null)
            .Select(m => (m, file: new FileInfo(m.FilePath)))
            .ToList();

        // Files Fortnite (or the user) already removed: just note it, nothing to delete.
        foreach (var (m, _) in withFiles.Where(x => !x.file.Exists))
        {
            _db.MarkFileDeleted(m.Id, now);
        }

        // Only Fortnite's own replay folder: a replay you imported by hand from elsewhere is never deleted.
        var demos = Path.GetFullPath(s.DemosFolder).TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
        var present = withFiles
            .Where(x => x.file.Exists && x.file.FullName.StartsWith(demos, StringComparison.OrdinalIgnoreCase) && !IsInUse(x.file))
            .ToList();

        // 1) Counted replays past the age limit.
        var ok = present.Where(x => x.m.Status == MatchStatus.Ok).OrderBy(x => x.file.LastWriteTime).ToList();
        var maxAge = TimeSpan.FromDays(Math.Max(0, s.MaxAgeDays));
        foreach (var (m, f) in ok.Where(x => now - x.file.LastWriteTime >= maxAge))
        {
            plan.Items.Add(new CleanupItem(m, f.Length, s.MaxAgeDays == 0 ? "counted" : $"counted, older than {s.MaxAgeDays} day(s)"));
        }

        // 2) Size cap over what's left: delete oldest counted replays first.
        if (s.MaxTotalGb > 0)
        {
            var capBytes = (long)(s.MaxTotalGb * 1024 * 1024 * 1024);
            var planned = plan.Items.Select(i => i.Match.Id).ToHashSet();
            var remaining = ok.Where(x => !planned.Contains(x.m.Id)).ToList();
            var total = remaining.Sum(x => x.file.Length);
            foreach (var (m, f) in remaining)
            {
                if (total <= capBytes) break;
                plan.Items.Add(new CleanupItem(m, f.Length, $"over the {s.MaxTotalGb:0.#} GB limit"));
                total -= f.Length;
            }
        }

        // 3) Replays that failed to read: kept for a retry, but not forever.
        var failedMaxAge = TimeSpan.FromDays(Math.Max(1, s.FailedMaxAgeDays));
        foreach (var (m, f) in present.Where(x => x.m.Status == MatchStatus.Failed && now - x.file.LastWriteTime >= failedMaxAge))
        {
            plan.Items.Add(new CleanupItem(m, f.Length, $"couldn't be read, older than {s.FailedMaxAgeDays} day(s)"));
        }

        return plan;
    }

    public CleanupResult Run(CleanupPlan plan, DeleteMode mode, DateTime now)
    {
        var errors = new List<string>();
        var deleted = 0;
        long freed = 0;

        foreach (var item in plan.Items)
        {
            var m = item.Match;
            try
            {
                // Re-check right before deleting: the file must still be the one we imported.
                var f = new FileInfo(m.FilePath);
                if (!f.Exists) { _db.MarkFileDeleted(m.Id, now); continue; }
                if (f.Length != m.FileSize || IsInUse(f)) continue;

                _delete(f.FullName, mode);
                _db.MarkFileDeleted(m.Id, now);
                _db.LogCleanup(m.FileName, item.Bytes, m.Id, m.Chests.Sum(c => c.Count), mode, item.Reason);
                deleted++;
                freed += item.Bytes;
            }
            catch (Exception ex)
            {
                errors.Add($"{m.FileName}: {ex.Message}");
            }
        }

        return new CleanupResult(deleted, freed, errors);
    }

    public CleanupResult RunIfEnabled(AppSettings s, DateTime now) =>
        s.CleanupEnabled ? Run(Plan(s, now), s.DeleteMode, now) : new CleanupResult(0, 0, new());

    private static bool IsInUse(FileInfo f)
    {
        try
        {
            using var _ = new FileStream(f.FullName, FileMode.Open, FileAccess.Read, FileShare.Read);
            return false;
        }
        catch (IOException)
        {
            return true;
        }
    }

    private static void DeleteFile(string path, DeleteMode mode)
    {
        if (mode == DeleteMode.RecycleBin && OperatingSystem.IsWindows())
        {
            Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(path,
                Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs,
                Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
        }
        else
        {
            File.Delete(path);
        }
    }
}
