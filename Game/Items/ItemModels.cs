using System.Collections.Frozen;
using Lumina.Excel.Sheets;

namespace OmniToolbox.Items;

public enum ItemCategory
{
    All,
    Job,
    Weapon,
    Tool,
    Armor,
    Accessory,
    Consumable,
    Material,
    Other,
    Set
}

public readonly record struct FadedOrchestrionRoll
(
    string Name,
    uint   OrchestrionID
);

public readonly record struct CraftableCollectibleEntry
(
    uint   ItemID,
    string Name
);

public readonly record struct CraftableCollectibleMaterialInfo
(
    IReadOnlyList<CraftableCollectibleEntry> Collectibles,
    bool                                     HasNonCollectibleRecipe
);

public static class CollectibleItemActions
{
    public const uint COMPANION_ACTION_ID          = 853;
    public const uint BUDDY_EQUIP_ACTION_ID        = 1_013;
    public const uint MOUNT_ACTION_ID              = 1_322;
    public const uint SECRET_RECIPE_BOOK_ACTION_ID = 2_136;
    public const uint UNLOCK_LINK_ACTION_ID        = 2_633;
    public const uint TRIPLE_TRIAD_CARD_ACTION_ID  = 3_357;
    public const uint FOLKLORE_TOME_ACTION_ID      = 4_107;
    public const uint FIELD_NOTE_ACTION_ID         = 19_743;
    public const uint ORNAMENT_ACTION_ID           = 20_086;
    public const uint ORCHESTRION_ROLL_ACTION_ID   = 25_183;
    public const uint FRAMERS_KIT_ACTION_ID        = 29_459;
    public const uint GLASSES_ACTION_ID            = 37_312;
    public const uint OCCULT_RECORD_ACTION_ID      = 43_141;
    public const uint SOUL_SHARD_ACTION_ID         = 43_142;

    public static bool IsUnlockable(uint actionID) =>
        actionID is
            COMPANION_ACTION_ID or
            BUDDY_EQUIP_ACTION_ID or
            MOUNT_ACTION_ID or
            SECRET_RECIPE_BOOK_ACTION_ID or
            UNLOCK_LINK_ACTION_ID or
            TRIPLE_TRIAD_CARD_ACTION_ID or
            FOLKLORE_TOME_ACTION_ID or
            FIELD_NOTE_ACTION_ID or
            ORNAMENT_ACTION_ID or
            ORCHESTRION_ROLL_ACTION_ID or
            FRAMERS_KIT_ACTION_ID or
            GLASSES_ACTION_ID or
            OCCULT_RECORD_ACTION_ID or
            SOUL_SHARD_ACTION_ID;

    public static bool IsItemUnlockable(Item item) =>
        item.ItemAction.IsValid && IsUnlockable(item.ItemAction.Value.Action.RowId);

    public static bool IsZoneCachedAction(uint actionID) =>
        actionID is FIELD_NOTE_ACTION_ID or SOUL_SHARD_ACTION_ID;
}

public static class CollectibleUnlockHookScope
{
    [ThreadStatic]
    private static int nativeOnlyDepth;

    public static bool IsNativeOnly => nativeOnlyDepth > 0;

    public static Scope EnterNativeOnly() => new(true);

    public readonly struct Scope : IDisposable
    {
        private readonly bool active;

        internal Scope(bool active)
        {
            this.active = active;
            if (active)
            {
                nativeOnlyDepth++;
            }
        }

        public void Dispose()
        {
            if (active && nativeOnlyDepth > 0)
            {
                nativeOnlyDepth--;
            }
        }
    }
}

public readonly record struct ItemConsumableEffects
(
    IReadOnlyList<ItemParameterBonus> NQBonuses,
    IReadOnlyList<ItemParameterBonus> HQBonuses,
    ItemRecoveryEffect?               NQRecovery,
    ItemRecoveryEffect?               HQRecovery
)
{
    public static ItemConsumableEffects Empty { get; } = new(
        Array.Empty<ItemParameterBonus>(),
        Array.Empty<ItemParameterBonus>(),
        null,
        null);
}

public readonly record struct ItemDetailData
(
    ItemSearchResult                    Item,
    bool                                IsFoodOrMedicine,
    ItemConsumableEffects               Effects,
    IReadOnlyList<uint>                 SetItemIds,
    IReadOnlyList<ItemSetInfo>          ContainingSets,
    IReadOnlyList<uint>                 BlindBoxDropPool,
    IReadOnlyList<FadedOrchestrionRoll> CraftableOrchestrionRolls
);

public readonly record struct ItemMainModelKey
(
    ulong ModelMain,
    uint  EquipSlotCategoryID
)
{
    public bool IsValid => ModelMain != 0 && EquipSlotCategoryID != 0;
}

public readonly record struct ItemParameterBonus
(
    uint   BaseParamID,
    string Name,
    int    Value,
    int    Max,
    bool   IsRelative
);

public readonly record struct ItemRecoveryEffect
(
    int Percent,
    int Max
);

public readonly record struct ItemSearchResult
(
    uint             ID,
    string           Name,
    uint             IconID,
    uint             Level,
    string           Category,
    uint             ItemUICategoryID,
    bool             HasCategory,
    string           ItemSearchCategory,
    uint             ItemSearchCategoryID,
    uint             ItemSearchCategoryIconID,
    ItemCategory     MainCategory,
    bool             IsTradable,
    bool             IsCurrency,
    bool             CanBeHQ,
    byte             DyeCount,
    ItemMainModelKey MainModel,
    ulong            JobMask,
    decimal          Patch
);

public readonly record struct ItemSetInfo
(
    ItemSearchResult                SetItem,
    IReadOnlyList<ItemSearchResult> Items
);

public readonly record struct ItemSubcategory
(
    string       Label,
    ItemCategory Category,
    uint         ItemUICategoryID,
    uint         JobID
);
