using ChestCounter.Core;

namespace ChestCounter.Tests;

public class ImporterTests
{
    [Fact]
    public void Imports_a_match_and_counts_only_chests()
    {
        using var env = new TestEnv();
        var file = env.MakeReplay("a.replay", TimeSpan.FromMinutes(5));
        var importer = new ReplayImporter(env.Db, _ => Fake.Ok("guid-a", (Fake.RegularChest, 3), (Fake.SpriteChest, 1), (Fake.AmmoBox, 4)));

        var r = importer.Import(file);

        Assert.Equal(ImportOutcome.Imported, r.Outcome);
        var totals = env.Db.GetTotals(startingCount: 1000);
        Assert.Equal(4, totals.FromReplays);   // ammo boxes don't count
        Assert.Equal(1004, totals.Total);
        Assert.Contains(("Regular Chest", 3), totals.ByType);
        Assert.Contains(("Sprite Chest", 1), totals.ByType);
    }

    [Fact]
    public void Broken_chests_are_counted_and_reported_separately()
    {
        using var env = new TestEnv();
        var file = env.MakeReplay("a.replay", TimeSpan.FromMinutes(5));
        var analysis = Fake.Ok("guid-b");
        analysis.MyOpenedByClass.Add(new ChestCounter.ReplayReader.OpenedClassCount(Fake.RegularChest, "Regular Chest", Count: 6, Broken: 4));
        new ReplayImporter(env.Db, _ => analysis).Import(file);

        var totals = env.ReopenDb().GetTotals(1000);
        Assert.Equal(1006, totals.Total);
        Assert.Equal(4, totals.BrokenFromReplays);
        Assert.Equal(4, env.Db.GetMatches().Single().Chests.Single().Broken);
    }

    [Fact]
    public void Database_from_the_previous_version_is_upgraded_without_losing_data()
    {
        using var env = new TestEnv();
        // Build a v0.1 database by hand: match_chests without the "broken" column.
        var path = Path.Combine(env.Root, "old.db");
        using (var c = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={path}"))
        {
            c.Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = """
                CREATE TABLE matches(id INTEGER PRIMARY KEY AUTOINCREMENT, replay_key TEXT NOT NULL UNIQUE, file_name TEXT NOT NULL,
                    file_path TEXT NOT NULL, file_size INTEGER NOT NULL, recorded_at TEXT, imported_at TEXT NOT NULL, fortnite_build TEXT,
                    playlist TEXT, status TEXT NOT NULL, error TEXT, attempts INTEGER NOT NULL DEFAULT 1, file_deleted_at TEXT);
                CREATE TABLE match_chests(match_id INTEGER NOT NULL, class_path TEXT NOT NULL, chest_type TEXT NOT NULL, count INTEGER NOT NULL,
                    PRIMARY KEY(match_id, class_path));
                INSERT INTO matches(replay_key, file_name, file_path, file_size, imported_at, status) VALUES('old', 'old.replay', 'C:\\x\\old.replay', 1, '2026-11-20T10:00:00', 'Ok');
                INSERT INTO match_chests VALUES(1, '/Game/Building/ActorBlueprints/Containers/Tiered_Chest_Athena.Tiered_Chest_Athena_C', 'Regular Chest', 7);
                """;
            cmd.ExecuteNonQuery();
        }
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();

        var db = new ChestDatabase(path);

        Assert.Equal(1007, db.GetTotals(1000).Total);
        Assert.Equal(0, db.GetTotals(1000).BrokenFromReplays);
    }

    [Fact]
    public void Same_file_twice_is_counted_once()
    {
        using var env = new TestEnv();
        var file = env.MakeReplay("a.replay", TimeSpan.FromMinutes(5));
        var calls = 0;
        var importer = new ReplayImporter(env.Db, _ => { calls++; return Fake.Ok("guid-a", (Fake.RegularChest, 2)); });

        importer.Import(file);
        var second = importer.Import(file);

        Assert.Equal(ImportOutcome.AlreadyCounted, second.Outcome);
        Assert.Equal(1, calls); // not even re-read
        Assert.Equal(2, env.Db.GetTotals(0).Total);
        Assert.Single(env.Db.GetMatches());
    }

    [Fact]
    public void Same_match_copied_to_another_folder_is_counted_once()
    {
        using var env = new TestEnv();
        var original = env.MakeReplay("a.replay", TimeSpan.FromMinutes(5));
        var copy = env.MakeReplay("a-copy.replay", TimeSpan.FromMinutes(5), folder: Path.Combine(env.Root, "Backup"));
        var importer = new ReplayImporter(env.Db, _ => Fake.Ok("guid-a", (Fake.RegularChest, 2)));

        importer.Import(original);
        var r = importer.Import(copy);

        Assert.Equal(ImportOutcome.AlreadyCounted, r.Outcome);
        Assert.Equal(2, env.Db.GetTotals(0).Total);
    }

    [Fact]
    public void Unreadable_replay_is_recorded_as_failed_and_never_counted_as_zero()
    {
        using var env = new TestEnv();
        var file = env.MakeReplay("bad.replay", TimeSpan.FromMinutes(5));
        var importer = new ReplayImporter(env.Db, _ => Fake.Broken());

        var r = importer.Import(file);

        Assert.Equal(ImportOutcome.Failed, r.Outcome);
        var m = Assert.Single(env.Db.GetMatches());
        Assert.Equal(MatchStatus.Failed, m.Status);
        Assert.NotNull(m.Error);
        Assert.Equal(0, env.Db.GetTotals(0).FromReplays);
    }

    [Fact]
    public void Known_failed_replay_is_not_reread_until_retry_and_retry_replaces_the_row()
    {
        using var env = new TestEnv();
        var file = env.MakeReplay("bad.replay", TimeSpan.FromMinutes(5));
        var parserFixed = false;
        var calls = 0;
        var importer = new ReplayImporter(env.Db, _ =>
        {
            calls++;
            return parserFixed ? Fake.Ok("guid-b", (Fake.RegularChest, 5)) : Fake.Broken();
        });

        importer.Import(file);
        Assert.Equal(ImportOutcome.KnownFailed, importer.Import(file).Outcome);
        Assert.Equal(1, calls);

        parserFixed = true; // e.g. after an app update
        var retry = importer.Import(file, retryFailed: true);

        Assert.Equal(ImportOutcome.Imported, retry.Outcome);
        var m = Assert.Single(env.Db.GetMatches()); // no duplicate row
        Assert.Equal(MatchStatus.Ok, m.Status);
        Assert.Equal(2, m.Attempts);
        Assert.Equal(5, env.Db.GetTotals(0).Total);
    }

    [Fact]
    public void Replay_still_being_written_is_left_alone()
    {
        using var env = new TestEnv();
        var fresh = env.MakeReplay("live.replay", TimeSpan.FromSeconds(2));
        var calls = 0;
        var importer = new ReplayImporter(env.Db, _ => { calls++; return Fake.Ok("g", (Fake.RegularChest, 1)); });

        Assert.Equal(ImportOutcome.StillRecording, importer.Import(fresh).Outcome);
        Assert.Equal(0, calls);
        Assert.Empty(env.Db.GetMatches());
    }

    [Fact]
    public void Replay_marked_live_by_fortnite_is_not_imported()
    {
        using var env = new TestEnv();
        var file = env.MakeReplay("live.replay", TimeSpan.FromMinutes(1));
        var importer = new ReplayImporter(env.Db, _ => new ChestCounter.ReplayReader.ReplayAnalysis { ReplayGuid = "g", IsLive = true });

        Assert.Equal(ImportOutcome.StillRecording, importer.Import(file).Outcome);
        Assert.Empty(env.Db.GetMatches());
    }

    [Fact]
    public void Replay_open_in_another_process_is_left_alone()
    {
        using var env = new TestEnv();
        var file = env.MakeReplay("open.replay", TimeSpan.FromMinutes(5));
        var importer = new ReplayImporter(env.Db, _ => Fake.Ok("g", (Fake.RegularChest, 1)));

        using (new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite)) // like Fortnite writing it
        {
            Assert.Equal(ImportOutcome.StillRecording, importer.Import(file).Outcome);
        }
        Assert.Equal(ImportOutcome.Imported, importer.Import(file).Outcome);
    }

    [Fact]
    public void Class_override_changes_totals_for_past_matches()
    {
        using var env = new TestEnv();
        var file = env.MakeReplay("a.replay", TimeSpan.FromMinutes(5));
        new ReplayImporter(env.Db, _ => Fake.Ok("g", (Fake.RegularChest, 2), (Fake.MysteryBox, 3))).Import(file);

        Assert.Equal(2, env.Db.GetTotals(0).Total);               // unknown class not counted by default
        Assert.Contains(env.Db.GetContainerClasses(), c => c.ClassPath == Fake.MysteryBox && !c.Included);

        env.Db.SetClassOverride(Fake.MysteryBox, true);           // user ticks it
        Assert.Equal(5, env.Db.GetTotals(0).Total);

        env.Db.SetClassOverride(Fake.RegularChest, false);        // and unticks regular chests
        Assert.Equal(3, env.Db.GetTotals(0).Total);

        env.Db.SetClassOverride(Fake.RegularChest, null);         // back to default
        Assert.Equal(5, env.Db.GetTotals(0).Total);
    }

    [Fact]
    public void Manual_adjustments_and_settings_survive_a_restart()
    {
        using var env = new TestEnv();
        env.Db.AddAdjustment("Sprite Chest", +1, "hotkey");
        env.Db.AddAdjustment("Sprite Chest", +1, "hotkey");
        var undo = env.Db.AddAdjustment("Regular Chest", +1, "manual");
        env.Db.DeleteAdjustment(undo);
        env.Db.SaveSettings(env.Settings(s => { s.StartingCount = 1000; s.MaxAgeDays = 7; s.DeleteMode = DeleteMode.RecycleBin; }));

        var db2 = env.ReopenDb();
        var settings = db2.LoadSettings();
        Assert.True(db2.HasSavedSettings());
        Assert.Equal(1000, settings.StartingCount);
        Assert.Equal(7, settings.MaxAgeDays);
        Assert.Equal(DeleteMode.RecycleBin, settings.DeleteMode);
        Assert.Equal(1002, db2.GetTotals(settings.StartingCount).Total);
    }

    [Fact]
    public void A_replay_that_never_finishes_reading_is_stopped_and_does_not_block_the_next_one()
    {
        using var env = new TestEnv();
        var stuck = env.MakeReplay("stuck.replay", TimeSpan.FromMinutes(5));
        var good = env.MakeReplay("good.replay", TimeSpan.FromMinutes(5));
        var importer = new ReplayImporter(env.Db, (path, ct) =>
        {
            if (path.EndsWith("stuck.replay"))
            {
                while (true) { ct.ThrowIfCancellationRequested(); Thread.Sleep(10); }
            }
            return Fake.Ok("guid-good", (Fake.RegularChest, 4));
        }) { ReadTimeLimit = TimeSpan.FromMilliseconds(300) };

        var sw = System.Diagnostics.Stopwatch.StartNew();
        var r = importer.Import(stuck);

        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(5), $"took {sw.Elapsed}");
        Assert.Equal(ImportOutcome.Failed, r.Outcome);
        Assert.Contains("took longer", r.Message);
        Assert.Equal(ImportOutcome.KnownFailed, importer.Import(stuck).Outcome); // not re-read every scan
        Assert.Equal(ImportOutcome.Imported, importer.Import(good).Outcome);
        Assert.Equal(4, env.Db.GetTotals(0).FromReplays);
    }

    [Fact]
    public void A_read_that_ignores_the_stop_request_is_abandoned_and_still_does_not_block()
    {
        using var env = new TestEnv();
        using var release = new ManualResetEventSlim();
        var stuck = env.MakeReplay("stuck.replay", TimeSpan.FromMinutes(5));
        var importer = new ReplayImporter(env.Db, (_, _) => { release.Wait(); return Fake.Broken(); })
        {
            ReadTimeLimit = TimeSpan.FromMilliseconds(200),
        };

        var r = importer.Import(stuck);
        release.Set();

        Assert.Equal(ImportOutcome.Failed, r.Outcome);
        Assert.Contains("took longer", r.Message);
    }

    [Fact]
    public void Crashed_match_is_shown_as_failed_with_a_clear_reason()
    {
        using var env = new TestEnv();
        var file = env.MakeReplay("crashed.replay", TimeSpan.FromMinutes(5));
        var importer = new ReplayImporter(env.Db, _ => new ChestCounter.ReplayReader.ReplayAnalysis
        {
            Unfinished = true,
            Error = ChestCounter.ReplayReader.ReplayAnalyzer.UnfinishedMessage,
        });

        var r = importer.Import(file);

        Assert.Equal(ImportOutcome.Failed, r.Outcome);
        Assert.Contains("crashed", Assert.Single(env.Db.GetMatches()).Error);
        Assert.Equal(0, env.Db.GetTotals(0).FromReplays);
    }
}
