using FortniteReplayReader.Models.NetFieldExports;
using FortniteReplayReader.Models.NetFieldExports.Items;
using Microsoft.Extensions.Logging;
using Unreal.Core.Contracts;
using Unreal.Core.Models;
using Unreal.Core.Models.Enums;

namespace ChestCounter.ReplayReader;

/// <summary>
/// Replay reader that records, on top of the normal parse:
///  - every container actor whose "already searched" flag flips to true while it is being watched,
///  - where every player pawn was over time, and when each pawn started an interact/search,
///  - who recorded the replay (the owner) and each player's team.
/// Attribution (who opened each chest) is done afterwards in <see cref="Attribution"/>.
/// </summary>
public sealed class ChestReplayReader : FortniteReplayReader.ReplayReader
{
    public ChestReplayReader(ILogger? logger, ParseMode mode, IReadOnlySet<Type>? ignored)
        : base(logger, mode, ignored) { }

    /// <summary>The replay being read (header, info). Still available if parsing fails part-way.</summary>
    public FortniteReplayReader.Models.FortniteReplay? CurrentReplay => Replay;

    // ---- collected data -------------------------------------------------------------------

    /// <summary>Every export group path whose fields include bAlreadySearched (= a searchable container class).</summary>
    public SortedSet<string> ContainerClassPaths { get; } = new();

    /// <summary>When each actor (by NetGUID) first became visible in the replay.</summary>
    public Dictionary<uint, float> ActorFirstSeen { get; } = new();

    public Dictionary<uint, ContainerTrack> Containers { get; } = new();

    public List<PawnSample> PawnSamples { get; } = new();
    public List<InteractSample> Interacts { get; } = new();

    /// <summary>PlayerState actor id → team index.</summary>
    public Dictionary<uint, int> TeamByPlayerState { get; } = new();

    /// <summary>PlayerState actor id → bot flag.</summary>
    public Dictionary<uint, bool> BotByPlayerState { get; } = new();

    /// <summary>
    /// PlayerState actor id of the player who recorded this replay. It stays the same while you spectate
    /// someone else, so a spectated teammate's chests are never attributed to you.
    /// </summary>
    public uint? RecorderPlayerState { get; set; }

    /// <summary>Hits on non-player actors (buildings, chests…): who hit what, and whether the hit destroyed it.</summary>
    public List<ObjectHit> ObjectHits { get; } = new();

    /// <summary>Pawn actor id → PlayerState actor id (to resolve a chest's SearchingPawn to a player).</summary>
    public Dictionary<uint, uint> PlayerStateByPawnActor { get; } = new();

    private readonly Dictionary<uint, uint> _pawnChannelToState = new();

    /// <summary>Channel → export group path of the container update currently being read.</summary>
    private readonly Dictionary<uint, string> _channelGroupPath = new();

    /// <summary>Field names per interesting group (container classes and the player pawn), for discovery.</summary>
    public SortedDictionary<string, string[]> GroupFields { get; } = new();

    // ---- hooks ----------------------------------------------------------------------------

    /// <summary>
    /// Intercepts every property update so we know the class (export group path) of a container,
    /// even for level-placed chests that have no archetype reference.
    /// </summary>
    public override bool ReceiveProperties(Unreal.Core.FBitArchive archive, NetFieldExportGroup group, uint channelIndex,
        [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out INetFieldExportGroup? exportGroup, bool enablePropertyChecksum = true, bool netDeltaUpdate = false)
    {
        _channelGroupPath[channelIndex] = group.PathName;
        return base.ReceiveProperties(archive, group, channelIndex, out exportGroup, enablePropertyChecksum, netDeltaUpdate);
    }

    protected override void OnChannelOpened(uint channelIndex, NetworkGUID? actor)
    {
        base.OnChannelOpened(channelIndex, actor);
        if (actor != null && !ActorFirstSeen.ContainsKey(actor.Value))
        {
            ActorFirstSeen[actor.Value] = CurrentTimeSeconds;
        }
    }

    protected override void OnExportRead(uint channelIndex, INetFieldExportGroup? exportGroup)
    {
        base.OnExportRead(channelIndex, exportGroup);

        switch (exportGroup)
        {
            case GameState gs when gs.RecorderPlayerState is { } rec && rec.Value != 0:
                RecorderPlayerState ??= rec.Value;
                break;

            case FortPlayerState ps:
                if (Channels[channelIndex]?.ActorId is uint psActor)
                {
                    if (ps.TeamIndex is int team) TeamByPlayerState[psActor] = team;
                    if (ps.bIsABot is bool bot) BotByPlayerState[psActor] = bot;
                }
                break;

            case PlayerPawn pawn:
                HandlePawn(channelIndex, pawn);
                break;

            // Damage numbers a pawn shows when it hits something. Sent on the attacker's pawn, so we know
            // who hit; NonPlayerHitActor is the object hit (a chest, a wall…) and NonPlayerbIsFatal means it broke.
            case FortniteReplayReader.Models.NetFieldExports.RPC.BatchedDamageCues cue
                when cue.NonPlayerHitActor is uint hit && hit != 0:
                ObjectHits.Add(new ObjectHit(
                    _pawnChannelToState.TryGetValue(channelIndex, out var attacker) ? attacker : null,
                    CurrentTimeSeconds, hit, cue.NonPlayerbIsFatal == true));
                break;

            case IContainerExport c:
                HandleContainer(channelIndex, c.bAlreadySearched, c.SearchAnimationCount, c.ReplicatedLootTier, c.SearchingPawn, c.bDestroyed);
                break;

            // Library-defined container classes (only registered in some parse modes).
            case BaseContainer bc:
                HandleContainer(channelIndex, bc.bAlreadySearched ? true : null, bc.SearchAnimationCount == 0 ? null : bc.SearchAnimationCount, null, null, bc.bDestroyed ? true : null);
                break;
        }
    }

    private void HandlePawn(uint channelIndex, PlayerPawn pawn)
    {
        if (pawn.PlayerState is uint stateActor && stateActor != 0)
        {
            _pawnChannelToState[channelIndex] = stateActor;
        }

        if (!_pawnChannelToState.TryGetValue(channelIndex, out var state))
        {
            return; // pawn not linked to a player yet
        }

        if (Channels[channelIndex]?.ActorId is uint pawnActor)
        {
            PlayerStateByPawnActor[pawnActor] = state;
        }

        var location = pawn.ReplicatedMovement?.Location ?? Channels[channelIndex]?.Actor?.Location;
        if (location != null)
        {
            PawnSamples.Add(new PawnSample(state, CurrentTimeSeconds, location.X, location.Y, location.Z));
        }

        if (pawn.bStartedInteractSearch == true)
        {
            Interacts.Add(new InteractSample(state, CurrentTimeSeconds));
        }
    }

    private void HandleContainer(uint channelIndex, bool? searched, uint? animCount, int? lootTier, uint? searchingPawn, bool? destroyed)
    {
        var hasContainerFields = searched is not null || animCount is not null || lootTier is not null || searchingPawn is not null;
        if (!hasContainerFields && destroyed is null)
        {
            return; // an actor that isn't a container, or an update with nothing relevant
        }

        var channel = Channels[channelIndex];
        if (channel?.ActorId is not uint actorId)
        {
            return;
        }

        if (!Containers.TryGetValue(actorId, out var track))
        {
            // Plenty of breakable props (chairs, gnomes, fences) also send "destroyed"; only searchable
            // containers send search/loot fields, so only those start a track.
            if (!hasContainerFields) return;

            track = new ContainerTrack
            {
                ActorId = actorId,
                ClassPath = _channelGroupPath.TryGetValue(channelIndex, out var gp) ? gp : ResolveClassPath(channel),
                FirstSeen = ActorFirstSeen.TryGetValue(actorId, out var fs) ? fs : CurrentTimeSeconds,
            };
            Containers[actorId] = track;
        }

        if (channel.Actor?.Location is { } loc)
        {
            track.X = loc.X; track.Y = loc.Y; track.Z = loc.Z;
        }

        if (lootTier is int tier) track.LootTier = tier;

        if (searchingPawn is uint sp && sp != 0)
        {
            if (!track.SearchingPawns.Contains(sp)) track.SearchingPawns.Add(sp);
            track.Searches.Add(new SearchSample(sp, CurrentTimeSeconds));
        }

        if (animCount is uint ac && ac > 0 && ac != track.SearchAnimationCount)
        {
            track.SearchAnimationCount = ac;
            track.AnimCountChangedAt ??= CurrentTimeSeconds;
        }

        if (destroyed == true && track.DestroyedAt is null)
        {
            track.DestroyedAt = CurrentTimeSeconds;
        }

        if (searched == true && track.OpenedAt is null)
        {
            track.OpenedAt = CurrentTimeSeconds;
            // If the flag is already true the moment the chest comes into view, someone opened it
            // before we could see it (out of range) — don't count it.
            track.AlreadyOpenWhenSeen = CurrentTimeSeconds - track.FirstSeen < 1.0f;
        }
    }

    private string ResolveClassPath(UChannel channel)
    {
        if (channel.ArchetypeId is uint arch && _netGuidCache.TryGetPathName(arch, out var path))
        {
            return path;
        }
        return "(unknown class)";
    }

    // ---- protection against damaged data ---------------------------------------------------

    /// <summary>Packets dropped because they were damaged (see <see cref="ProcessBunch"/>).</summary>
    public int SkippedPackets { get; private set; }

    /// <summary>Stops the read (it then throws <see cref="OperationCanceledException"/>) when cancelled.</summary>
    public CancellationToken Cancellation { get; set; }

    private int _bunchesInPacket;
    private int _packetBits;

    public override void ReceivedRawPacket(ReadOnlyMemory<byte> packet)
    {
        // Thrown here, outside the parser's per-packet error handling, so it ends the whole read.
        Cancellation.ThrowIfCancellationRequested();
        _bunchesInPacket = 0;
        _packetBits = packet.Length * 8;
        base.ReceivedRawPacket(packet);
    }

    /// <summary>
    /// Every bunch takes at least one bit of its packet, so a packet can't hold more bunches than it has bits.
    /// When a damaged packet makes the parser read "bunches" without moving forward, it would loop forever
    /// (seen on a real 43.11 replay). Throwing here makes the parser drop just that packet and carry on.
    /// </summary>
    public override void ProcessBunch(DataBunch bunch)
    {
        if (++_bunchesInPacket > _packetBits || Cancellation.IsCancellationRequested)
        {
            if (!Cancellation.IsCancellationRequested) SkippedPackets++;
            throw new DamagedPacketException();
        }
        base.ProcessBunch(bunch);
    }

    private sealed class DamagedPacketException() : Exception("Damaged packet skipped.");

    protected override void Cleanup()
    {
        CollectContainerClasses();
        base.Cleanup();
    }

    /// <summary>Find every export group (class) in this replay that has a bAlreadySearched field.</summary>
    public void CollectContainerClasses()
    {
        foreach (var (path, group) in _netGuidCache.NetFieldExportGroupMap)
        {
            var fields = group?.NetFieldExports?.Where(f => f != null).Select(f => f!.Name).ToArray() ?? Array.Empty<string>();
            if (fields.Contains("bAlreadySearched"))
            {
                ContainerClassPaths.Add(path);
                GroupFields[path] = fields;
            }
            else if (path.Contains("PlayerPawn_Athena"))
            {
                GroupFields[path] = fields;
            }
        }
    }
}

public sealed class ContainerTrack
{
    public uint ActorId { get; set; }
    public string ClassPath { get; set; } = "";
    public float FirstSeen { get; set; }
    public float? OpenedAt { get; set; }
    public bool AlreadyOpenWhenSeen { get; set; }
    public uint? SearchAnimationCount { get; set; }
    public float? AnimCountChangedAt { get; set; }
    public int? LootTier { get; set; }
    /// <summary>Distinct pawns that searched it (diagnostic).</summary>
    public List<uint> SearchingPawns { get; } = new();

    /// <summary>Every SearchingPawn update, with time. Opening AND breaking a chest both set it.</summary>
    public List<SearchSample> Searches { get; } = new();

    /// <summary>When the chest was destroyed. Breaking a chest destroys it without setting the "searched" flag.</summary>
    public float? DestroyedAt { get; set; }
    public double? X { get; set; }
    public double? Y { get; set; }
    public double? Z { get; set; }
}

/// <summary>A hit on a non-player object. <paramref name="Attacker"/> is a PlayerState actor id (null if unknown).</summary>
public readonly record struct ObjectHit(uint? Attacker, float Time, uint HitActor, bool Fatal);

/// <summary>A container's SearchingPawn was set to <paramref name="Pawn"/> (a pawn actor id) at <paramref name="Time"/>.</summary>
public readonly record struct SearchSample(uint Pawn, float Time);

public readonly record struct PawnSample(uint PlayerState, float Time, double X, double Y, double Z);
public readonly record struct InteractSample(uint PlayerState, float Time);
