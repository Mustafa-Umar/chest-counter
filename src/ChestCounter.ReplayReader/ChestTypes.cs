namespace ChestCounter.ReplayReader;

/// <summary>
/// Maps Fortnite actor class paths to friendly chest types.
/// Confirmed from real replays:
///  - Chapter 5 (Fortnite 32.00): Tiered_Chest_Athena, Tiered_Chest_Athena_FactionChest_* (regular),
///    Tiered_Ammo_Athena (ammo box), Utility_Dumpster_01 (dumpster).
///  - This season (Fortnite 43.11): AlwaysSpawn_NormalChest (regular), AlwaysSpawn_RareChest (rare),
///    /RelicChest/…/B_TieredChest_Relics (relic), /SpritePosters/…/B_Delilah_TieredChest_Relics_Variant2 (sprite),
///    /Game/Athena/Items/ForagedItems/BuriedChest/B_Athena_BuriedChest_Chest (buried treasure).
/// Cannon chests haven't been seen in a replay yet ("Cannon" is a best guess). Anything that doesn't match
/// shows as "Other Chest" (counted) or "Unrecognised" (not counted) and can be switched per class in the app.
/// </summary>
public static class ChestTypes
{
    public const string Regular = "Regular Chest";
    public const string UnrecognisedPrefix = "Unrecognised: ";

    // Checked in order: first match wins. Matching is case-insensitive on the class path.
    private static readonly (string Needle, string Type)[] Rules =
    {
        ("BuriedChest", "Treasure Chest"),
        ("Treasure", "Treasure Chest"),
        ("Sprite", "Sprite Chest"),
        ("Cannon", "Cannon Chest"),
        ("Pirate", "Pirate Chest"),
        ("Relic", "Relic Chest"),
        ("Rare", "Rare Chest"),
        ("Ammo", "Ammo Box (not a chest)"),
        ("Dumpster", "Dumpster (not a chest)"),
        ("NormalChest", Regular),
        ("Tiered_Chest", Regular),
        ("Chest", "Other Chest"),
    };

    /// <summary>Chest types offered in the manual +1/−1 picker.</summary>
    public static readonly string[] ManualTypes =
    {
        Regular, "Rare Chest", "Treasure Chest", "Sprite Chest", "Cannon Chest", "Relic Chest", "Pirate Chest", "Other Chest",
    };

    public static string Classify(string classPath, int? lootTier)
    {
        foreach (var (needle, type) in Rules)
        {
            if (classPath.Contains(needle, StringComparison.OrdinalIgnoreCase))
            {
                return type;
            }
        }
        return "Unrecognised: " + ShortName(classPath);
    }

    public static bool IsChest(string chestType) =>
        chestType.EndsWith("Chest") && !chestType.StartsWith("Ammo");

    public static string ShortName(string classPath)
    {
        var slash = classPath.LastIndexOf('/');
        return slash >= 0 ? classPath[(slash + 1)..] : classPath;
    }
}
