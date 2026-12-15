namespace OmniToolbox.Data;

internal sealed class ItemCatalogData
{
    public ItemSupplementRow[] ItemSupplements { get; set; } = [];
    public ItemPatchRow[] PatchRanges { get; set; } = [];
}

internal sealed class ItemSupplementRow
{
    public uint ItemID { get; set; }
    public uint SourceItemID { get; set; }
    public uint Source { get; set; }
    public uint? Min { get; set; }
    public uint? Max { get; set; }
    public decimal? Probability { get; set; }
}

internal sealed class ItemPatchRow
{
    public uint StartItemID { get; set; }
    public uint EndItemID { get; set; }
    public decimal Patch { get; set; }
}

internal sealed class WikiItemData
{
    public int SchemaVersion { get; set; }
    public string Source { get; set; } = string.Empty;
    public string GeneratedAtUTC { get; set; } = string.Empty;
    public int ItemCount { get; set; }
    public WikiPatchRow[] Patches { get; set; } = [];
    public uint[] UnobtainableItemIDs { get; set; } = [];
    public WikiSourceRow[] Sources { get; set; } = [];
    public WikiItemRow[] Items { get; set; } = [];
}

internal sealed class WikiPatchRow
{
    public uint ItemID { get; set; }
    public decimal Patch { get; set; }
}

internal sealed class WikiItemRow
{
    public uint ItemID { get; set; }
    public int[] SourceIndices { get; set; } = [];
}

[Flags]
internal enum WikiSourceFields : byte
{
    None = 0,
    MapID = 1,
    X = 2,
    Y = 4,
    RequiredQuests = 8,
    Costs = 16,
    GilShop = 32
}

internal sealed class WikiSourceRow
{
    public int Category { get; set; }
    public uint SourceID { get; set; }
    public string? Name { get; set; }
    public string? Detail { get; set; }
    public uint? MapID { get; set; }
    public decimal? X { get; set; }
    public decimal? Y { get; set; }
    public uint[]? RequiredQuestIDs { get; set; }
    public uint[]? CostItemIDs { get; set; }
    public bool? IsGilShop { get; set; }
    public WikiSourceFields Fields { get; set; }
}

internal sealed class DungeonSourceData
{
    public DungeonBossRow[] Bosses { get; set; } = [];
    public DungeonChestRow[] Chests { get; set; } = [];
    public DungeonBossDropRow[] BossDrops { get; set; } = [];
    public DungeonBossChestRow[] BossChests { get; set; } = [];
    public DungeonChestItemRow[] ChestItems { get; set; } = [];
}

internal sealed class DungeonBossRow
{
    public uint RowID { get; set; }
    public uint BNPCNameID { get; set; }
    public uint ContentFinderConditionID { get; set; }
    public uint FightNo { get; set; }
}

internal sealed class DungeonChestRow
{
    public uint RowID { get; set; }
    public uint ChestNo { get; set; }
    public uint ContentFinderConditionID { get; set; }
    public uint MapID { get; set; }
    public uint TerritoryTypeID { get; set; }
    public uint TreasureID { get; set; }
    public uint DungeonBossID { get; set; }
    public string Position { get; set; } = string.Empty;
}

internal sealed class DungeonBossDropRow
{
    public uint RowID { get; set; }
    public uint ContentFinderConditionID { get; set; }
    public uint FightNo { get; set; }
    public uint ItemID { get; set; }
    public uint Quantity { get; set; }
}

internal sealed class DungeonBossChestRow
{
    public uint RowID { get; set; }
    public uint ItemID { get; set; }
    public uint ContentFinderConditionID { get; set; }
    public uint Quantity { get; set; }
    public uint FightNo { get; set; }
    public uint CofferNo { get; set; }
}

internal sealed class DungeonChestItemRow
{
    public uint RowID { get; set; }
    public uint ItemID { get; set; }
    public uint ChestID { get; set; }
    public uint Min { get; set; }
    public uint Max { get; set; }
    public decimal Probability { get; set; }
}

internal sealed class QuestTurnInData
{
    public QuestTurnInRow[] Items { get; set; } = [];
}

internal sealed class QuestTurnInRow
{
    public uint ItemID { get; set; }
    public uint QuestID { get; set; }
    public uint Quantity { get; set; }
    public uint IsHQ { get; set; }
}

internal sealed class GameDataPackageIndex
{
    public int SchemaVersion { get; set; } = 1;
    public int GeneratorVersion { get; set; } = 1;
    public Dictionary<string, GameDataResourceInfo> Resources { get; set; } = new(StringComparer.Ordinal);
    public Dictionary<string, string> Groups { get; set; } = new(StringComparer.Ordinal);
    public Dictionary<string, GameDataPackageInfo> Packages { get; set; } = new(StringComparer.Ordinal);
}

internal sealed class GameDataResourceInfo
{
    public string Name { get; set; } = string.Empty;
    public string Path { get; set; } = string.Empty;
    public string Group { get; set; } = string.Empty;
    public string SHA256 { get; set; } = string.Empty;
    public long ByteLength { get; set; }
    public string[]? Header { get; set; }
    public string? GeneratedAtUTC { get; set; }
}

internal sealed class GameDataPackageInfo
{
    public string Kind { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string SHA256 { get; set; } = string.Empty;
    public string InputHash { get; set; } = string.Empty;
    public string[] Inputs { get; set; } = [];
}
