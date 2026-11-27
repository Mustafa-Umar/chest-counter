using ChestCounter.Core;
using ChestCounter.ReplayReader;

namespace ChestCounter.Tests;

/// <summary>A temp folder with a database and a fake Fortnite Demos folder, deleted afterwards.</summary>
public sealed class TestEnv : IDisposable
{
    public string Root { get; } = Path.Combine(Path.GetTempPath(), "cc-test-" + Guid.NewGuid().ToString("N")[..8]);
    public string Demos => Path.Combine(Root, "Demos");
    public string DbPath => Path.Combine(Root, "test.db");
    public ChestDatabase Db { get; }

    public TestEnv()
    {
        Directory.CreateDirectory(Demos);
        Db = new ChestDatabase(DbPath);
    }

    public ChestDatabase ReopenDb() => new(DbPath);

    public AppSettings Settings(Action<AppSettings>? tweak = null)
    {
        var s = new AppSettings { DemosFolder = Demos, MaxAgeDays = 3, FailedMaxAgeDays = 30, CleanupEnabled = true };
        tweak?.Invoke(s);
        return s;
    }

    /// <summary>Create a fake replay file that looks finished (last written <paramref name="age"/> ago).</summary>
    public string MakeReplay(string name, TimeSpan age, int sizeBytes = 1000, string? folder = null)
    {
        var path = Path.Combine(folder ?? Demos, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, new byte[sizeBytes]);
        File.SetLastWriteTime(path, DateTime.Now - age);
        return path;
    }

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try { Directory.Delete(Root, recursive: true); } catch { /* best effort */ }
    }
}

public static class Fake
{
    public const string RegularChest = "/Game/Building/ActorBlueprints/Containers/Tiered_Chest_Athena.Tiered_Chest_Athena_C";
    public const string AmmoBox = "/Game/Building/ActorBlueprints/Containers/Tiered_Ammo_Athena.Tiered_Ammo_Athena_C";
    public const string SpriteChest = "/SpriteGameplay/Containers/B_SpriteChest.B_SpriteChest_C";
    public const string MysteryBox = "/NewFeature/Containers/B_MysteryBox.B_MysteryBox_C";

    public static ReplayAnalysis Ok(string guid, params (string Class, int Count)[] mine) => new()
    {
        ReplayGuid = guid,
        RecordedAt = new DateTime(2026, 11, 20, 18, 0, 0),
        FortniteBuild = "++Fortnite+Release-38.10",
        Playlist = "Playlist_DefaultSquad",
        OwnerFound = true,
        MyOpenedByClass = mine.Select(m => new OpenedClassCount(m.Class, ChestTypes.Classify(m.Class, null), m.Count)).ToList(),
        ContainerClasses = mine.Select(m => m.Class).Distinct().ToList(),
    };

    public static ReplayAnalysis Broken(string? guid = null) => new()
    {
        ReplayGuid = guid,
        Error = "MalformedPacketException: unsupported replay version",
    };
}
