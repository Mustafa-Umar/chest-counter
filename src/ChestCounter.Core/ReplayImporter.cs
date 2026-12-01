using ChestCounter.ReplayReader;

namespace ChestCounter.Core;

public enum ImportOutcome
{
    Imported,
    Failed,
    /// <summary>Failed before and the file hasn't changed; not re-read unless a retry is asked for.</summary>
    KnownFailed,
    AlreadyCounted,
    StillRecording,
    NotFound,
}

public sealed record ImportResult(string FilePath, ImportOutcome Outcome, MatchRecord? Match = null, string? Message = null);

/// <summary>
/// Reads replay files into the database. Never counts the same match twice, never imports a replay
/// that Fortnite is still writing, and records failures (instead of a silent 0) so they can be retried.
/// </summary>
public sealed class ReplayImporter
{
    private readonly ChestDatabase _db;
    private readonly Func<string, CancellationToken, ReplayAnalysis> _analyze;
    private readonly SemaphoreSlim _gate = new(1, 1);

    /// <summary>A replay must be unchanged for this long before it's treated as finished.</summary>
    public TimeSpan QuietPeriod { get; set; } = TimeSpan.FromSeconds(20);

    /// <summary>
    /// A replay normally reads in a few seconds. One that takes longer than this is stopped and marked as failed,
    /// so a damaged file can never hold up the matches after it.
    /// </summary>
    public TimeSpan ReadTimeLimit { get; set; } = TimeSpan.FromMinutes(3);

    public ReplayImporter(ChestDatabase db, Func<string, ReplayAnalysis>? analyze = null)
        : this(db, analyze is null ? null : (path, _) => analyze(path)) { }

    public ReplayImporter(ChestDatabase db, Func<string, CancellationToken, ReplayAnalysis>? analyze)
    {
        _db = db;
        _analyze = analyze ?? ReplayAnalyzer.Analyze;
    }

    public async Task<ImportResult> ImportAsync(string path, bool retryFailed = false, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await Task.Run(() => Import(path, retryFailed), ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Import every .replay in a folder (oldest first).</summary>
    public async Task<List<ImportResult>> ImportFolderAsync(string folder, bool retryFailed = false, IProgress<ImportResult>? progress = null, CancellationToken ct = default)
    {
        var results = new List<ImportResult>();
        if (!Directory.Exists(folder)) return results;

        foreach (var file in Directory.EnumerateFiles(folder, "*.replay").OrderBy(File.GetLastWriteTimeUtc))
        {
            ct.ThrowIfCancellationRequested();
            var r = await ImportAsync(file, retryFailed, ct).ConfigureAwait(false);
            results.Add(r);
            progress?.Report(r);
        }
        return results;
    }

    public ImportResult Import(string path, bool retryFailed = false)
    {
        path = Path.GetFullPath(path);
        var info = new FileInfo(path);
        if (!info.Exists) return new ImportResult(path, ImportOutcome.NotFound);

        // Fast path: this exact file was already counted.
        var existing = _db.FindByPath(path);
        if (existing is { Status: MatchStatus.Ok } && existing.FileSize == info.Length)
        {
            return new ImportResult(path, ImportOutcome.AlreadyCounted, existing);
        }
        if (existing is { Status: MatchStatus.Failed } && existing.FileSize == info.Length && !retryFailed)
        {
            return new ImportResult(path, ImportOutcome.KnownFailed, existing, existing.Error);
        }

        if (!IsFinished(info))
        {
            return new ImportResult(path, ImportOutcome.StillRecording);
        }

        var analysis = AnalyzeWithTimeLimit(path);
        if (analysis.IsLive)
        {
            return new ImportResult(path, ImportOutcome.StillRecording);
        }

        var key = analysis.ReplayGuid ?? $"file:{info.Name}:{info.Length}";
        var sameReplay = _db.FindByKey(key);
        if (sameReplay is { Status: MatchStatus.Ok })
        {
            // Same match, e.g. a copy of the replay in another folder.
            return new ImportResult(path, ImportOutcome.AlreadyCounted, sameReplay);
        }

        var record = new MatchRecord
        {
            ReplayKey = key,
            FileName = info.Name,
            FilePath = path,
            FileSize = info.Length,
            RecordedAt = analysis.RecordedAt ?? info.LastWriteTime,
            ImportedAt = DateTime.Now,
            FortniteBuild = analysis.FortniteBuild,
            Playlist = analysis.Playlist,
            Status = analysis.Succeeded ? MatchStatus.Ok : MatchStatus.Failed,
            Error = analysis.Error,
            Chests = analysis.Succeeded
                ? analysis.MyOpenedByClass.Select(c => new MatchChestRow(c.ClassPath, c.ChestType, c.Count, c.Broken)).ToList()
                : new List<MatchChestRow>(),
        };

        // Replace an earlier failed attempt for this file/replay instead of adding a second row.
        var replaceId = sameReplay?.Id ?? (existing is { Status: MatchStatus.Failed } ? existing.Id : null);
        _db.SaveMatch(record, replaceId);
        _db.RecordSeenClasses(analysis.ContainerClasses);

        return new ImportResult(path, record.Status == MatchStatus.Ok ? ImportOutcome.Imported : ImportOutcome.Failed, record, record.Error);
    }

    /// <summary>
    /// Reads the replay on its own thread. If it runs past <see cref="ReadTimeLimit"/> it's asked to stop; if it
    /// still doesn't, it's left to finish in the background at low priority and the replay is reported as failed.
    /// </summary>
    private ReplayAnalysis AnalyzeWithTimeLimit(string path)
    {
        var cts = new CancellationTokenSource(); // not disposed: an abandoned read may still check it
        ReplayAnalysis? result = null;
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try { result = _analyze(path, cts.Token); }
            catch (Exception ex) { failure = ex; }
        })
        {
            IsBackground = true,
            Priority = ThreadPriority.BelowNormal,
            Name = "Replay reader",
        };
        thread.Start();

        if (!thread.Join(ReadTimeLimit))
        {
            cts.Cancel();
            thread.Join(TimeSpan.FromSeconds(5));
            return new ReplayAnalysis
            {
                Error = $"Reading this replay took longer than {ReadTimeLimit.TotalMinutes:0.#} minutes, so it was stopped. " +
                        "It's kept so it can be retried after an update.",
            };
        }
        if (failure is not null) return new ReplayAnalysis { Error = failure.GetType().Name + ": " + failure.Message };
        return result!;
    }

    /// <summary>
    /// A replay is finished when Fortnite has stopped writing to it: unchanged for <see cref="QuietPeriod"/>
    /// and not held open for writing by another process.
    /// </summary>
    public bool IsFinished(FileInfo info)
    {
        info.Refresh();
        if (DateTime.UtcNow - info.LastWriteTimeUtc < QuietPeriod) return false;
        try
        {
            using var _ = new FileStream(info.FullName, FileMode.Open, FileAccess.Read, FileShare.Read);
            return true;
        }
        catch (IOException)
        {
            return false; // still open in Fortnite
        }
    }
}
