using ChestCounter.Core;
using ChestCounter.ReplayReader;
using Xunit.Abstractions;

namespace ChestCounter.Tests;

/// <summary>
/// Runs the real parser on a real replay. Point CHESTCOUNTER_SAMPLE_REPLAY at a .replay file;
/// without it this test only prints a note (and doesn't check anything).
/// The parser repo's chapter5season5.replay sample has 5 regular chests opened by the recording player.
/// </summary>
public class RealReplayTests(ITestOutputHelper output)
{
    private static string? Sample => Environment.GetEnvironmentVariable("CHESTCOUNTER_SAMPLE_REPLAY");

    [Fact]
    public void Sample_replay_parses_and_finds_the_owners_chests()
    {
        if (Sample is null || !File.Exists(Sample))
        {
            output.WriteLine("NOT RUN: set CHESTCOUNTER_SAMPLE_REPLAY to a .replay file.");
            return;
        }

        var a = ReplayAnalyzer.Analyze(Sample);

        Assert.Null(a.Error);
        Assert.True(a.OwnerFound);
        Assert.False(a.IsLive);
        Assert.NotNull(a.ReplayGuid);
        Assert.Contains(a.ContainerClasses, c => c.Contains("Tiered_Chest_Athena"));
        var chests = a.MyOpenedByClass.Where(c => ChestTypes.IsChest(c.ChestType)).ToList();
        output.WriteLine($"build {a.FortniteBuild}, guid {a.ReplayGuid}: " +
                         string.Join(", ", a.MyOpenedByClass.Select(c => $"{c.ChestType} {c.Count} ({c.Broken} broken)")));
        foreach (var e in a.Events.Where(e => e.Verdict == "you"))
        {
            output.WriteLine($"  {e.Time,6:0.0}s {e.ChestType,-24} {e.Method}");
        }

        // In this match the recording player broke 2 chests (1:31, 2:41) and opened 3 (1:45, 3:52, 6:17).
        Assert.Equal(5, chests.Sum(c => c.Count));
        Assert.Equal(2, chests.Sum(c => c.Broken));
    }

    [Fact]
    public void Sample_replay_never_counts_chests_while_you_are_spectating()
    {
        if (Sample is null || !File.Exists(Sample))
        {
            output.WriteLine("NOT RUN: set CHESTCOUNTER_SAMPLE_REPLAY to a .replay file.");
            return;
        }

        var a = ReplayAnalyzer.Analyze(Sample);
        var death = Assert.Single(a.OwnerDeathTimes);
        output.WriteLine($"owner eliminated at {death:0.0}s");

        foreach (var e in a.Events.Where(e => e.Verdict != "already-open"))
        {
            output.WriteLine($"{e.Time,7:0.0}s {e.ChestType,-24} {e.Method,-7} verdict={e.Verdict,-10} by={e.Doer ?? "-"}");
        }

        // Elimination time comes from the kill feed (this player placed 2nd and went out at 14:33).
        Assert.InRange(death, 870, 876);
        Assert.DoesNotContain(a.Events, e => e.Verdict == "you" && e.Time > death + 1);
        // Teammates' chests are recognised as theirs throughout the match.
        Assert.Contains(a.Events, e => e.Verdict == "teammate" && e.ChestType == ChestTypes.Regular);
    }

    [Fact]
    public void Sample_replay_end_to_end_import_and_cleanup()
    {
        if (Sample is null || !File.Exists(Sample))
        {
            output.WriteLine("NOT RUN: set CHESTCOUNTER_SAMPLE_REPLAY to a .replay file.");
            return;
        }

        using var env = new TestEnv();
        var copy = Path.Combine(env.Demos, "sample.replay");
        File.Copy(Sample, copy);
        File.SetLastWriteTime(copy, DateTime.Now.AddDays(-5));

        var importer = new ReplayImporter(env.Db);
        Assert.Equal(ImportOutcome.Imported, importer.Import(copy).Outcome);
        Assert.Equal(ImportOutcome.AlreadyCounted, importer.Import(copy).Outcome);
        Assert.Equal(1005, env.Db.GetTotals(1000).Total);

        var cleanup = new ReplayCleanup(env.Db);
        var r = cleanup.Run(cleanup.Plan(env.Settings(), DateTime.Now), DeleteMode.Permanent, DateTime.Now);
        Assert.Equal(1, r.Deleted);
        Assert.False(File.Exists(copy));
        Assert.Equal(1005, env.ReopenDb().GetTotals(1000).Total);
    }

    /// <summary>
    /// CHESTCOUNTER_DAMAGED_REPLAY: a replay with a damaged packet that used to make the parser loop forever
    /// (a Fortnite 43.11 match from Nov 30, 2026). It must now finish quickly, skipping that packet.
    /// </summary>
    [Fact]
    public void Damaged_replay_finishes_instead_of_looping_forever()
    {
        var path = Environment.GetEnvironmentVariable("CHESTCOUNTER_DAMAGED_REPLAY");
        if (path is null || !File.Exists(path))
        {
            output.WriteLine("NOT RUN: set CHESTCOUNTER_DAMAGED_REPLAY to a .replay file.");
            return;
        }

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var a = ReplayAnalyzer.Analyze(path, cts.Token);

        output.WriteLine($"skipped packets: {a.SkippedPackets}; yours: " +
                         string.Join(", ", a.MyOpenedByClass.Select(c => $"{c.ChestType} {c.Count} ({c.Broken} broken)")));
        Assert.Null(a.Error);
        Assert.True(a.SkippedPackets > 0);
        Assert.NotEmpty(a.MyOpenedByClass);
    }

    /// <summary>CHESTCOUNTER_UNFINISHED_REPLAY: a replay from a match where Fortnite crashed.</summary>
    [Fact]
    public void Replay_from_a_crashed_match_is_recognised()
    {
        var path = Environment.GetEnvironmentVariable("CHESTCOUNTER_UNFINISHED_REPLAY");
        if (path is null || !File.Exists(path))
        {
            output.WriteLine("NOT RUN: set CHESTCOUNTER_UNFINISHED_REPLAY to a .replay file.");
            return;
        }

        var a = ReplayAnalyzer.Analyze(path);

        Assert.True(a.Unfinished);
        Assert.False(a.IsLive);
        Assert.Equal(ReplayAnalyzer.UnfinishedMessage, a.Error);
    }
}
