using ChestCounter.ReplayReader;
using Unreal.Core.Models.Enums;

namespace ChestCounter.Tests;

/// <summary>
/// The "who opened / broke this chest" rules, on a hand-built replay state.
/// Player states: 1 = you (team 7), 2 = teammate (team 7), 3 = enemy (team 9).
/// Pawns: 101 = yours, 102 = teammate's, 103 = enemy's.
/// </summary>
public class AttributionTests
{
    private const uint You = 1, Mate = 2, Enemy = 3;
    private const uint YourPawn = 101, MatePawn = 102, EnemyPawn = 103;
    private const string Chest = Fake.RegularChest;

    private static ChestReplayReader NewReplay()
    {
        var r = new ChestReplayReader(null, ParseMode.Minimal, null) { RecorderPlayerState = You };
        r.TeamByPlayerState[You] = 7;
        r.TeamByPlayerState[Mate] = 7;
        r.TeamByPlayerState[Enemy] = 9;
        r.PlayerStateByPawnActor[YourPawn] = You;
        r.PlayerStateByPawnActor[MatePawn] = Mate;
        r.PlayerStateByPawnActor[EnemyPawn] = Enemy;
        return r;
    }

    private static ContainerTrack AddChest(ChestReplayReader r, uint id, float firstSeen = 0, float? opened = null, float? destroyed = null, params (uint Pawn, float Time)[] searches)
    {
        var c = new ContainerTrack { ActorId = id, ClassPath = Chest, FirstSeen = firstSeen, OpenedAt = opened, DestroyedAt = destroyed };
        foreach (var (p, t) in searches)
        {
            c.Searches.Add(new SearchSample(p, t));
            if (!c.SearchingPawns.Contains(p)) c.SearchingPawns.Add(p);
        }
        r.Containers[id] = c;
        return c;
    }

    private static OpenEvent Single(ChestReplayReader r) => Assert.Single(Attribution.Run(r));

    [Fact]
    public void Chest_you_opened_is_yours()
    {
        var r = NewReplay();
        AddChest(r, 1, opened: 10, searches: (YourPawn, 10));
        var e = Single(r);
        Assert.Equal("you", e.Verdict);
        Assert.Equal("opened", e.Method);
    }

    [Fact]
    public void Chest_you_broke_is_yours()
    {
        var r = NewReplay();
        // What a real replay shows when you break a chest: destroyed, never flagged as searched, SearchingPawn = you.
        AddChest(r, 1, firstSeen: 20, destroyed: 20, searches: (YourPawn, 20));
        var e = Single(r);
        Assert.Equal("you", e.Verdict);
        Assert.Equal("broken", e.Method);
    }

    [Fact]
    public void Chest_a_teammate_breaks_while_you_spectate_them_is_not_yours()
    {
        var r = NewReplay();
        // You're eliminated and watching your teammate: the camera follows them, but the chest records their character.
        AddChest(r, 1, destroyed: 300, searches: (MatePawn, 300));
        AddChest(r, 2, opened: 310, searches: (MatePawn, 310));
        var events = Attribution.Run(r);
        Assert.All(events, e => Assert.Equal("teammate", e.Verdict));
        Assert.DoesNotContain(events, e => e.Verdict.StartsWith("you"));
    }

    [Fact]
    public void Chest_an_enemy_opens_is_not_yours()
    {
        var r = NewReplay();
        AddChest(r, 1, opened: 10, searches: (EnemyPawn, 10));
        Assert.Equal("enemy", Single(r).Verdict);
    }

    [Fact]
    public void Cancelled_search_is_not_counted()
    {
        var r = NewReplay();
        AddChest(r, 1, searches: (YourPawn, 5)); // started searching, walked away: never opened or destroyed
        Assert.Empty(Attribution.Run(r));
    }

    [Fact]
    public void You_start_searching_but_a_teammate_finishes_it()
    {
        var r = NewReplay();
        AddChest(r, 1, opened: 10.1f, searches: new[] { (YourPawn, 9f), (MatePawn, 10f) });
        Assert.Equal("teammate", Single(r).Verdict);
    }

    [Fact]
    public void Breaking_a_chest_someone_already_opened_does_not_count_again()
    {
        var r = NewReplay();
        AddChest(r, 1, opened: 10, destroyed: 40, searches: new[] { (MatePawn, 10f), (YourPawn, 40f) });
        var e = Single(r);
        Assert.Equal("teammate", e.Verdict); // the opener gets it, not you
        Assert.Equal("opened", e.Method);
    }

    [Fact]
    public void Broken_with_only_a_destroying_hit_recorded_goes_to_the_hitter()
    {
        var r = NewReplay();
        AddChest(r, 1, destroyed: 50);
        r.ObjectHits.Add(new ObjectHit(You, 49.8f, 1, Fatal: true));
        var e = Single(r);
        Assert.Equal("you", e.Verdict);
        Assert.Equal("broken", e.Method);
    }

    [Fact]
    public void Broken_with_only_a_non_destroying_hit_from_you_is_unsure_and_not_counted()
    {
        var r = NewReplay();
        AddChest(r, 1, destroyed: 50);
        r.ObjectHits.Add(new ObjectHit(You, 48f, 1, Fatal: false));
        Assert.Equal("you?", Single(r).Verdict);
    }

    [Fact]
    public void Chest_already_open_when_it_came_into_view_is_not_counted()
    {
        var r = NewReplay();
        var c = AddChest(r, 1, firstSeen: 60, opened: 60.2f);
        c.AlreadyOpenWhenSeen = true;
        Assert.Equal("already-open", Single(r).Verdict);
    }

    [Fact]
    public void Analyzer_counts_opened_and_broken_separately_per_class()
    {
        var r = NewReplay();
        AddChest(r, 1, opened: 10, searches: (YourPawn, 10));
        AddChest(r, 2, destroyed: 20, searches: (YourPawn, 20));
        AddChest(r, 3, destroyed: 30, searches: (YourPawn, 30));
        AddChest(r, 4, destroyed: 40, searches: (MatePawn, 40));

        var mine = Attribution.Run(r).Where(e => e.Verdict == "you").ToList();
        Assert.Equal(3, mine.Count);
        Assert.Equal(2, mine.Count(e => e.Method == "broken"));
    }
}
