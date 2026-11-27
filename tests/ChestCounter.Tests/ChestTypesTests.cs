using ChestCounter.ReplayReader;

namespace ChestCounter.Tests;

public class ChestTypesTests
{
    [Theory]
    [InlineData(Fake.RegularChest, "Regular Chest", true)]
    [InlineData("/Game/Building/ActorBlueprints/Containers/Tiered_Chest_Athena_FactionChest_Generic_Parent.Tiered_Chest_Athena_FactionChest_Generic_Parent_C", "Regular Chest", true)]
    [InlineData(Fake.AmmoBox, "Ammo Box (not a chest)", false)]
    [InlineData("/Game/Building/ActorBlueprints/Containers/Utility_Dumpster_01.Utility_Dumpster_01_C", "Dumpster (not a chest)", false)]
    [InlineData(Fake.SpriteChest, "Sprite Chest", true)]
    // Real class names from a Fortnite 43.11 replay (this season):
    [InlineData("/Game/Building/ActorBlueprints/Containers/AlwaysSpawn_NormalChest.AlwaysSpawn_NormalChest_C", "Regular Chest", true)]
    [InlineData("/Game/Building/ActorBlueprints/Containers/AlwaysSpawn_RareChest.AlwaysSpawn_RareChest_C", "Rare Chest", true)]
    [InlineData("/RelicChest/Gameplay/B_TieredChest_Relics.B_TieredChest_Relics_C", "Relic Chest", true)]
    [InlineData("/SpritePosters/Gameplay/RelicChests/B_Delilah_TieredChest_Relics_Variant2.B_Delilah_TieredChest_Relics_Variant2_C", "Sprite Chest", true)]
    [InlineData("/Game/Athena/Items/ForagedItems/BuriedChest/B_Athena_BuriedChest_Chest.B_Athena_BuriedChest_Chest_C", "Treasure Chest", true)]
    [InlineData("/Pirate/Items/B_CannonChest.B_CannonChest_C", "Cannon Chest", true)]
    [InlineData("/Pirate/Items/B_TreasureChest_Buried.B_TreasureChest_Buried_C", "Treasure Chest", true)]
    public void Classifies_known_containers(string path, string expectedType, bool countsByDefault)
    {
        var type = ChestTypes.Classify(path, null);
        Assert.Equal(expectedType, type);
        Assert.Equal(countsByDefault, ChestTypes.IsChest(type));
    }

    [Fact]
    public void Unknown_containers_are_shown_but_not_counted_by_default()
    {
        var type = ChestTypes.Classify(Fake.MysteryBox, null);
        Assert.StartsWith(ChestTypes.UnrecognisedPrefix, type);
        Assert.Contains("B_MysteryBox", type);
        Assert.False(ChestTypes.IsChest(type));
    }
}
