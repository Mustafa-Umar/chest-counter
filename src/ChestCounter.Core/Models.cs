namespace ChestCounter.Core;

public enum MatchStatus { Ok, Failed }

public enum DeleteMode { Permanent, RecycleBin }

public sealed class MatchRecord
{
    public long Id { get; set; }
    public string ReplayKey { get; set; } = "";
    public string FileName { get; set; } = "";
    public string FilePath { get; set; } = "";
    public long FileSize { get; set; }
    public DateTime? RecordedAt { get; set; }
    public DateTime ImportedAt { get; set; }
    public string? FortniteBuild { get; set; }
    public string? Playlist { get; set; }
    public MatchStatus Status { get; set; }
    public string? Error { get; set; }
    public int Attempts { get; set; }
    public DateTime? FileDeletedAt { get; set; }

    /// <summary>Containers opened by you in this match, per actor class.</summary>
    public List<MatchChestRow> Chests { get; set; } = new();
}

/// <summary>Containers of one class you got in a match; <paramref name="Broken"/> of the <paramref name="Count"/> were broken, the rest opened.</summary>
public sealed record MatchChestRow(string ClassPath, string ChestType, int Count, int Broken = 0);

public sealed record ManualAdjustment(long Id, DateTime At, string ChestType, int Delta, string? Note);

public sealed record CleanupLogEntry(long Id, DateTime At, string FileName, long Bytes, long? MatchId, int? Chests, DeleteMode Mode, string Reason);

/// <summary>A container class seen in any replay, with whether it currently counts towards the total.</summary>
public sealed record ContainerClassInfo(string ClassPath, string ChestType, bool Included, bool IsOverridden, DateTime FirstSeen);

public sealed class AppSettings
{
    public string DemosFolder { get; set; } = DefaultDemosFolder;

    /// <summary>Chests opened before using the app (e.g. 1000 when the quest finished).</summary>
    public int StartingCount { get; set; }

    public bool AutoImport { get; set; } = true;

    public bool CleanupEnabled { get; set; } = true;

    /// <summary>Delete counted replays older than this many days (0 = as soon as they're counted).</summary>
    public int MaxAgeDays { get; set; } = 3;

    /// <summary>Keep at most this many GB of counted replays; oldest deleted first (0 = no limit).</summary>
    public double MaxTotalGb { get; set; }

    /// <summary>Replays that couldn't be read are kept this long for a retry after a parser update.</summary>
    public int FailedMaxAgeDays { get; set; } = 30;

    public DeleteMode DeleteMode { get; set; } = DeleteMode.Permanent;

    public bool HotkeyEnabled { get; set; } = true;

    /// <summary>Chest type the manual +1 hotkey adds.</summary>
    public string HotkeyChestType { get; set; } = ReplayReader.ChestTypes.Regular;

    public static string DefaultDemosFolder =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"FortniteGame\Saved\Demos");
}

public sealed class Totals
{
    public int StartingCount { get; init; }
    public int FromReplays { get; init; }

    /// <summary>How many of <see cref="FromReplays"/> you broke rather than opened.</summary>
    public int BrokenFromReplays { get; init; }
    public int FromManual { get; init; }
    public int Total => StartingCount + FromReplays + FromManual;

    /// <summary>Per chest type: replays + manual adjustments (starting count isn't split by type).</summary>
    public IReadOnlyList<(string ChestType, int Count)> ByType { get; init; } = Array.Empty<(string, int)>();
}
