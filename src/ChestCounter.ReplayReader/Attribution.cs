namespace ChestCounter.ReplayReader;

/// <summary>
/// Decides, for every container in a replay, whether it was opened or broken and by whom.
///
/// What replays record (confirmed on a real replay):
///  - OPENING a chest sets its "searched" flag and its SearchingPawn (the character who opened it);
///  - BREAKING a chest destroys it and also sets SearchingPawn (the character who broke it), without the flag.
/// So the opener/breaker is the last SearchingPawn set at or before the moment it was opened/destroyed.
/// A search that was started and cancelled (no open, no destroy) doesn't count.
///
/// Counted as yours ("you") only when that character is yours. This doesn't depend on the replay camera:
/// while you spectate a teammate, the chests they open or break carry *their* character → "teammate".
/// Weaker hints (you were interacting nearby, you hit it) only ever give "you?", which is not counted.
/// </summary>
public static class Attribution
{
    // Unreal units are centimetres.
    public const double NearDistance = 500;          // 5 m
    public const float InteractWindowBefore = 6f;    // seconds before the open
    public const float InteractWindowAfter = 0.5f;
    public const float PositionMaxAge = 3f;          // ignore positions older than this

    public static List<OpenEvent> Run(ChestReplayReader r)
    {
        var samplesByPlayer = r.PawnSamples
            .GroupBy(s => s.PlayerState)
            .ToDictionary(g => g.Key, g => g.OrderBy(s => s.Time).ToArray());

        var hitsByActor = r.ObjectHits
            .GroupBy(h => h.HitActor)
            .ToDictionary(g => g.Key, g => g.OrderBy(h => h.Time).ToList());

        var events = new List<OpenEvent>();

        foreach (var c in r.Containers.Values)
        {
            hitsByActor.TryGetValue(c.ActorId, out var hits);
            hits ??= new List<ObjectHit>();
            var fatal = hits.LastOrDefault(h => h.Fatal);

            // Was it actually opened or broken? (A started-then-cancelled search is neither.)
            float? doneAt = c.OpenedAt ?? c.DestroyedAt ?? (fatal.Fatal ? fatal.Time : (float?)null) ?? c.AnimCountChangedAt;
            if (doneAt is null) continue;

            // Broken = destroyed before (or without) being opened. Opened first and destroyed later = opened.
            var broken = (c.DestroyedAt.HasValue || fatal.Fatal) && (c.OpenedAt is null || c.OpenedAt >= (c.DestroyedAt ?? fatal.Time) - 0.5f);
            var openedBeforeBreak = c.OpenedAt is float o && c.DestroyedAt is float destroyedAt && o < destroyedAt - 0.5f;

            // Who did it: the last SearchingPawn set at or before that moment.
            var doer = c.Searches.Where(s => s.Time <= doneAt.Value + 0.5f).Select(s => (uint?)s.Pawn).LastOrDefault();
            string? doerRelation = doer is uint pawn
                ? (r.PlayerStateByPawnActor.TryGetValue(pawn, out var doerState) ? Relation(r, doerState) : "pawn(unresolved)")
                : null;

            var t = doneAt.Value;
            var ev = new OpenEvent
            {
                Time = t,
                ClassPath = c.ClassPath,
                ChestType = ChestTypes.Classify(c.ClassPath, c.LootTier),
                LootTier = c.LootTier,
                AlreadyOpenWhenSeen = !broken && c.AlreadyOpenWhenSeen,
                ChestLocationKnown = c.X.HasValue,
                Broken = broken,
                OpenedBeforeBreak = openedBeforeBreak,
                Doer = doerRelation,
                Breaker = broken ? doerRelation ?? (fatal.Fatal && fatal.Attacker is uint att ? Relation(r, att) : "unknown") : null,
                HitBy = hits.Where(h => h.Attacker.HasValue).Select(h => h.Attacker!.Value).Distinct().Select(p => Relation(r, p)).ToList(),
            };

            // Everyone the chest ever recorded as searching it (diagnostic).
            ev.Searchers = c.SearchingPawns
                .Select(p => r.PlayerStateByPawnActor.TryGetValue(p, out var state) ? Relation(r, state) : "pawn(unresolved)")
                .ToList();

            // Diagnostic signals (never enough on their own to count a chest as yours).
            var interactors = r.Interacts
                .Where(i => i.Time >= t - InteractWindowBefore && i.Time <= t + InteractWindowAfter)
                .Select(i => i.PlayerState)
                .Distinct()
                .ToList();
            ev.Interactors = interactors.Select(p => Relation(r, p)).ToList();
            ev.InteractLeadSeconds = interactors.Select(p =>
            {
                var last = r.Interacts.Where(i => i.PlayerState == p && i.Time <= t + InteractWindowAfter).Max(i => i.Time);
                return (float)Math.Round(t - last, 2);
            }).ToList();
            ev.OwnerInteracted = r.RecorderPlayerState is uint rec && interactors.Contains(rec);

            if (c.X.HasValue)
            {
                double best = double.MaxValue;
                uint? bestPlayer = null;
                foreach (var (player, samples) in samplesByPlayer)
                {
                    var s = LatestAtOrBefore(samples, t + InteractWindowAfter);
                    if (s is null || t - s.Value.Time > PositionMaxAge) continue;
                    var d = Dist(s.Value, c.X.Value, c.Y!.Value, c.Z!.Value);
                    if (d < best) { best = d; bestPlayer = player; }
                    if (r.RecorderPlayerState == player) ev.OwnerDistance = Math.Round(d);
                }
                if (bestPlayer.HasValue)
                {
                    ev.NearestPlayer = Relation(r, bestPlayer.Value);
                    ev.NearestDistance = Math.Round(best);
                }
            }

            (ev.Verdict, ev.Method) = Decide(ev);
            events.Add(ev);
        }

        return events.OrderBy(e => e.Time).ToList();
    }

    private static (string Verdict, string Method) Decide(OpenEvent ev)
    {
        var method = ev.Broken ? "broken" : "opened";

        // The chest's own record of who opened/broke it.
        if (ev.Doer is not null and not "pawn(unresolved)") return (ev.Doer, method);

        // Broken with no searcher recorded: the player who landed the destroying hit, if the replay has it.
        if (ev.Broken && ev.Breaker is not null and not "unknown" and not "pawn(unresolved)") return (ev.Breaker, method);

        if (ev.AlreadyOpenWhenSeen) return ("already-open", "opened");

        // Weak hints only: never counted.
        if (ev.Broken && ev.HitBy.Contains("you")) return ("you?", "broken");
        if (ev.NearestPlayer is not null && ev.NearestDistance <= NearDistance)
        {
            return (ev.NearestPlayer == "you" ? "you?" : ev.NearestPlayer, ev.Broken ? "broken" : "opened");
        }
        if (ev.OwnerInteracted) return ("you?", "opened");
        if (ev.Interactors.Count == 1) return (ev.Interactors[0] == "you" ? "you?" : ev.Interactors[0], "opened");
        return ("unknown", ev.Broken ? "broken" : "opened");
    }

    /// <summary>"you", "teammate", "enemy" or "bot" relative to the replay owner.</summary>
    private static string Relation(ChestReplayReader r, uint playerState)
    {
        if (r.RecorderPlayerState is not uint rec) return "player(owner unknown)";
        if (playerState == rec) return "you";

        var bot = r.BotByPlayerState.TryGetValue(playerState, out var b) && b;
        if (r.TeamByPlayerState.TryGetValue(rec, out var myTeam) &&
            r.TeamByPlayerState.TryGetValue(playerState, out var theirTeam) &&
            myTeam == theirTeam)
        {
            return bot ? "teammate(bot)" : "teammate";
        }
        return bot ? "bot" : "enemy";
    }

    private static PawnSample? LatestAtOrBefore(PawnSample[] samples, float t)
    {
        int lo = 0, hi = samples.Length - 1, found = -1;
        while (lo <= hi)
        {
            var mid = (lo + hi) / 2;
            if (samples[mid].Time <= t) { found = mid; lo = mid + 1; } else hi = mid - 1;
        }
        return found >= 0 ? samples[found] : null;
    }

    private static double Dist(PawnSample s, double x, double y, double z)
    {
        var dx = s.X - x; var dy = s.Y - y; var dz = s.Z - z;
        return Math.Sqrt(dx * dx + dy * dy + dz * dz);
    }
}

public sealed class OpenEvent
{
    public float Time { get; set; }
    public string ClassPath { get; set; } = "";
    public string ChestType { get; set; } = "";
    public int? LootTier { get; set; }
    public bool AlreadyOpenWhenSeen { get; set; }
    public bool ChestLocationKnown { get; set; }

    /// <summary>"opened" or "broken".</summary>
    public string Method { get; set; } = "opened";
    public bool Broken { get; set; }
    public bool OpenedBeforeBreak { get; set; }

    /// <summary>Who opened or broke it (relation to you), from the chest's SearchingPawn at that moment.</summary>
    public string? Doer { get; set; }

    /// <summary>Who broke it (relation to you), if it was broken.</summary>
    public string? Breaker { get; set; }

    /// <summary>Everyone who hit it.</summary>
    public List<string> HitBy { get; set; } = new();
    public string? NearestPlayer { get; set; }
    public double? NearestDistance { get; set; }
    public double? OwnerDistance { get; set; }
    public bool OwnerInteracted { get; set; }
    public List<string> Searchers { get; set; } = new();
    public List<string> Interactors { get; set; } = new();
    public List<float> InteractLeadSeconds { get; set; } = new();
    public string Verdict { get; set; } = "";
}
