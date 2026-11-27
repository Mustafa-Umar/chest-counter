using Unreal.Core.Attributes;
using Unreal.Core.Contracts;
using Unreal.Core.Models.Enums;

namespace ChestCounter.ReplayReader;

/// <summary>
/// The few properties every searchable container (chest, ammo box, etc.) replicates.
/// Nullable so we can tell "not sent in this update" apart from "false".
/// </summary>
public interface IContainerExport
{
    bool? bAlreadySearched { get; }
    uint? SearchAnimationCount { get; }
    int? ReplicatedLootTier { get; }

    /// <summary>Actor id of the player pawn that searched (opened) this container.</summary>
    uint? SearchingPawn { get; }

    /// <summary>True once the container has been destroyed (e.g. broken with a pickaxe).</summary>
    bool? bDestroyed { get; }
}

/// <summary>
/// Catch-all: matches every export group the library doesn't already handle, so chest classes
/// with unknown paths (sprite chests, cannon chests, new event chests) are still read.
/// Only the three container fields are declared, so other actors simply leave them null.
/// Disabled with --safe.
/// </summary>
[NetFieldExportGroupPrefix("/", ParseMode.Minimal)]
public class AnyActorContainerFields : INetFieldExportGroup, IContainerExport
{
    [NetFieldExport("bAlreadySearched", RepLayoutCmdType.PropertyBool)]
    public bool? bAlreadySearched { get; set; }

    [NetFieldExport("SearchAnimationCount", RepLayoutCmdType.PropertyUInt32)]
    public uint? SearchAnimationCount { get; set; }

    [NetFieldExport("ReplicatedLootTier", RepLayoutCmdType.PropertyInt)]
    public int? ReplicatedLootTier { get; set; }

    [NetFieldExport("SearchingPawn", RepLayoutCmdType.PropertyObject)]
    public uint? SearchingPawn { get; set; }

    [NetFieldExport("bDestroyed", RepLayoutCmdType.PropertyBool)]
    public bool? bDestroyed { get; set; }
}

/// <summary>
/// Safe mode: only the standard container blueprint folder.
/// </summary>
[NetFieldExportGroupPrefix("/Game/Building/ActorBlueprints/Containers/", ParseMode.Minimal)]
public class StandardContainerFields : INetFieldExportGroup, IContainerExport
{
    [NetFieldExport("bAlreadySearched", RepLayoutCmdType.PropertyBool)]
    public bool? bAlreadySearched { get; set; }

    [NetFieldExport("SearchAnimationCount", RepLayoutCmdType.PropertyUInt32)]
    public uint? SearchAnimationCount { get; set; }

    [NetFieldExport("ReplicatedLootTier", RepLayoutCmdType.PropertyInt)]
    public int? ReplicatedLootTier { get; set; }

    [NetFieldExport("SearchingPawn", RepLayoutCmdType.PropertyObject)]
    public uint? SearchingPawn { get; set; }

    [NetFieldExport("bDestroyed", RepLayoutCmdType.PropertyBool)]
    public bool? bDestroyed { get; set; }
}
