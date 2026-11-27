using ChestCounter.Core;

namespace ChestCounter.Tests;

public class CleanupTests
{
    private static string Import(TestEnv env, string name, TimeSpan age, int chests, int size = 1000, bool broken = false, string? folder = null)
    {
        var file = env.MakeReplay(name, age, size, folder);
        new ReplayImporter(env.Db, _ => broken ? Fake.Broken() : Fake.Ok("guid-" + name, (Fake.RegularChest, chests))).Import(file);
        // MakeReplay sets the age; importing doesn't change the file, but re-apply to be safe.
        File.SetLastWriteTime(file, DateTime.Now - age);
        return file;
    }

    [Fact]
    public void Deletes_old_counted_replays_and_keeps_the_total()
    {
        using var env = new TestEnv();
        var old = Import(env, "old.replay", TimeSpan.FromDays(5), chests: 4);
        var recent = Import(env, "recent.replay", TimeSpan.FromDays(1), chests: 2);
        var before = env.Db.GetTotals(1000).Total;

        var cleanup = new ReplayCleanup(env.Db);
        var result = cleanup.Run(cleanup.Plan(env.Settings(), DateTime.Now), DeleteMode.Permanent, DateTime.Now);

        Assert.Equal(1, result.Deleted);
        Assert.False(File.Exists(old));
        Assert.True(File.Exists(recent));
        Assert.Equal(before, env.Db.GetTotals(1000).Total);
        Assert.Equal(1006, env.ReopenDb().GetTotals(1000).Total); // still the same after a restart

        var log = Assert.Single(env.Db.GetCleanupLog());
        Assert.Equal("old.replay", log.FileName);
        Assert.Equal(4, log.Chests);
        Assert.NotNull(env.Db.GetMatches().Single(m => m.FileName == "old.replay").FileDeletedAt);
    }

    [Fact]
    public void Zero_days_deletes_everything_counted_but_nothing_else()
    {
        using var env = new TestEnv();
        Import(env, "a.replay", TimeSpan.FromMinutes(5), chests: 1);
        Import(env, "b.replay", TimeSpan.FromMinutes(5), chests: 2);
        var failed = Import(env, "broken.replay", TimeSpan.FromMinutes(5), chests: 0, broken: true);
        var notImported = env.MakeReplay("not-imported.replay", TimeSpan.FromDays(10));
        var inProgress = env.MakeReplay("in-progress.replay", TimeSpan.FromSeconds(1));
        var outside = Import(env, "elsewhere.replay", TimeSpan.FromDays(10), chests: 7, folder: Path.Combine(env.Root, "Downloads"));

        var cleanup = new ReplayCleanup(env.Db);
        var result = cleanup.Run(cleanup.Plan(env.Settings(s => s.MaxAgeDays = 0), DateTime.Now), DeleteMode.Permanent, DateTime.Now);

        Assert.Equal(2, result.Deleted);
        Assert.True(File.Exists(failed), "unreadable replay kept for retry");
        Assert.True(File.Exists(notImported), "file the app never imported is untouched");
        Assert.True(File.Exists(inProgress), "replay being recorded is untouched");
        Assert.True(File.Exists(outside), "replay imported from outside the Demos folder is untouched");
        Assert.Equal(10, env.Db.GetTotals(0).Total);
    }

    [Fact]
    public void Failed_replays_are_deleted_only_after_their_own_longer_limit()
    {
        using var env = new TestEnv();
        var young = Import(env, "young-broken.replay", TimeSpan.FromDays(10), chests: 0, broken: true);
        var old = Import(env, "old-broken.replay", TimeSpan.FromDays(40), chests: 0, broken: true);

        var cleanup = new ReplayCleanup(env.Db);
        cleanup.Run(cleanup.Plan(env.Settings(), DateTime.Now), DeleteMode.Permanent, DateTime.Now);

        Assert.True(File.Exists(young));
        Assert.False(File.Exists(old));
    }

    [Fact]
    public void Size_limit_deletes_oldest_first()
    {
        using var env = new TestEnv();
        const int mb = 1024 * 1024;
        var oldest = Import(env, "1.replay", TimeSpan.FromHours(30), chests: 1, size: 4 * mb);
        var middle = Import(env, "2.replay", TimeSpan.FromHours(20), chests: 1, size: 4 * mb);
        var newest = Import(env, "3.replay", TimeSpan.FromHours(10), chests: 1, size: 4 * mb);

        var cleanup = new ReplayCleanup(env.Db);
        // Age limit 3 days doesn't apply; 9 MB cap forces one deletion (12 MB → 8 MB).
        var plan = cleanup.Plan(env.Settings(s => s.MaxTotalGb = 9.0 / 1024), DateTime.Now);
        cleanup.Run(plan, DeleteMode.Permanent, DateTime.Now);

        Assert.False(File.Exists(oldest));
        Assert.True(File.Exists(middle));
        Assert.True(File.Exists(newest));
        Assert.Equal(3, env.Db.GetTotals(0).Total);
    }

    [Fact]
    public void Replay_open_in_another_process_is_not_deleted()
    {
        using var env = new TestEnv();
        var file = Import(env, "a.replay", TimeSpan.FromDays(5), chests: 1);
        var cleanup = new ReplayCleanup(env.Db);

        using (new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite))
        {
            var r = cleanup.Run(cleanup.Plan(env.Settings(), DateTime.Now), DeleteMode.Permanent, DateTime.Now);
            Assert.Equal(0, r.Deleted);
        }
        Assert.True(File.Exists(file));
    }

    [Fact]
    public void Disabled_cleanup_deletes_nothing()
    {
        using var env = new TestEnv();
        var file = Import(env, "a.replay", TimeSpan.FromDays(5), chests: 1);

        var r = new ReplayCleanup(env.Db).RunIfEnabled(env.Settings(s => s.CleanupEnabled = false), DateTime.Now);

        Assert.Equal(0, r.Deleted);
        Assert.True(File.Exists(file));
    }

    [Fact]
    public void Recycle_bin_mode_is_passed_to_the_deleter()
    {
        using var env = new TestEnv();
        Import(env, "a.replay", TimeSpan.FromDays(5), chests: 1);
        var modes = new List<DeleteMode>();
        var cleanup = new ReplayCleanup(env.Db, (path, mode) => { modes.Add(mode); File.Delete(path); });

        cleanup.Run(cleanup.Plan(env.Settings(), DateTime.Now), DeleteMode.RecycleBin, DateTime.Now);

        Assert.Equal(new[] { DeleteMode.RecycleBin }, modes);
        Assert.Equal(DeleteMode.RecycleBin, env.Db.GetCleanupLog().Single().Mode);
    }
}
