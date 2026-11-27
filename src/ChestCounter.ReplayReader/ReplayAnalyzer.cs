using Unreal.Core.Models.Enums;

namespace ChestCounter.ReplayReader;

/// <summary>
/// Reads one Fortnite .replay file (offline) and returns what the app needs:
/// identity, build, and every container the replay owner opened, grouped by class.
/// </summary>
public static class ReplayAnalyzer
{
    public static ReplayAnalysis Analyze(string path)
    {
        // The catch-all export finds containers with unknown class paths (new chest types).
        var reader = new ChestReplayReader(null, ParseMode.Full, new HashSet<Type> { typeof(StandardContainerFields) });
        string? error = null;

        try
        {
            reader.ReadReplay(path);
        }
        catch (Exception ex)
        {
            error = ex.GetType().Name + ": " + ex.Message;
            try { reader.CollectContainerClasses(); } catch { /* best effort */ }
        }

        var replay = reader.CurrentReplay;
        var events = error == null ? Attribution.Run(reader) : SafeRun(reader);

        var mine = events
            .Where(e => e.Verdict == "you")
            .GroupBy(e => e.ClassPath)
            .Select(g => new OpenedClassCount(g.Key, ChestTypes.Classify(g.Key, null), g.Count(), g.Count(e => e.Method == "broken")))
            .OrderBy(c => c.ChestType)
            .ToList();

        return new ReplayAnalysis
        {
            ReplayGuid = NullIfEmpty(replay?.Header?.Guid),
            RecordedAt = replay?.Info?.Timestamp is { } ts && ts.Year > 2000 ? ts : null,
            LengthSeconds = replay?.Info?.LengthInMs / 1000.0,
            IsLive = replay?.Info?.IsLive ?? false,
            FortniteBuild = reader.Branch,
            Playlist = NullIfEmpty(replay?.GameData?.CurrentPlaylist),
            OwnerFound = reader.RecorderPlayerState.HasValue,
            OwnerDeathTimes = OwnerDeaths(replay),
            Error = error ?? (reader.RecorderPlayerState.HasValue ? null : "Couldn't find who recorded this replay, so chests can't be attributed to you."),
            MyOpenedByClass = mine,
            ContainerClasses = reader.ContainerClassPaths.ToList(),
            Events = events,
        };
    }

    private static List<OpenEvent> SafeRun(ChestReplayReader reader)
    {
        try { return Attribution.Run(reader); } catch { return new(); }
    }

    private static string? NullIfEmpty(string? s) => string.IsNullOrWhiteSpace(s) ? null : s;

    /// <summary>When the replay owner was eliminated (seconds into the replay), from the elimination feed.</summary>
    private static List<float> OwnerDeaths(FortniteReplayReader.Models.FortniteReplay? replay)
    {
        var ownerId = replay?.PlayerData?.FirstOrDefault(p => p.IsReplayOwner)?.PlayerId;
        if (ownerId is null || replay?.Eliminations is null) return new();
        return replay.Eliminations
            .Where(e => !e.Knocked && e.EliminatedInfo?.Id == ownerId && e.Info is not null)
            .Select(e => e.Info.StartTime / 1000f)
            .OrderBy(t => t)
            .ToList();
    }
}

public sealed class ReplayAnalysis
{
    /// <summary>Unique id Fortnite gives each recording; used so a match is never counted twice.</summary>
    public string? ReplayGuid { get; init; }
    public DateTime? RecordedAt { get; init; }
    public double? LengthSeconds { get; init; }

    /// <summary>True while Fortnite is still recording this file (match in progress).</summary>
    public bool IsLive { get; init; }
    public string? FortniteBuild { get; init; }
    public string? Playlist { get; init; }
    public bool OwnerFound { get; init; }

    /// <summary>When the replay owner was eliminated, in seconds (diagnostic; after this you are spectating).</summary>
    public List<float> OwnerDeathTimes { get; init; } = new();

    /// <summary>Set when the replay couldn't be fully read. Such a match must not be counted as 0.</summary>
    public string? Error { get; init; }
    public bool Succeeded => Error == null;

    public List<OpenedClassCount> MyOpenedByClass { get; init; } = new();
    public List<string> ContainerClasses { get; init; } = new();
    public List<OpenEvent> Events { get; init; } = new();
}

/// <summary>Containers of one class you opened or broke in a match; <paramref name="Broken"/> of them were broken.</summary>
public sealed record OpenedClassCount(string ClassPath, string ChestType, int Count, int Broken = 0);
