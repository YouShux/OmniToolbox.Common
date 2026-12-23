using System.Collections.Frozen;
using Dalamud.Utility;
using OmniToolbox.Collections;
using OmniToolbox.Config;

namespace OmniToolbox.Items;

public static class ProtectedItemExclusions
{
    private static readonly uint[] OccultCrescentItemIDs =
    [
        49_826, 49_827, 49_828, 49_829, 49_830,
        49_831, 49_832, 49_833, 49_834, 49_835
    ];

    private static readonly Lazy<FrozenSet<uint>> DefaultItemIDSet      = new(BuildDefaultItemIDs);
    private static readonly Lazy<uint[]>          OrderedDefaultItemIDs = new(BuildOrderedDefaultItemIDs);

    public static IReadOnlyList<uint> DefaultItemIDs => OrderedDefaultItemIDs.Value;

    public static bool IsDefaultItem(uint itemID) => DefaultItemIDSet.Value.Contains(itemID);

    public static bool Contains
    (
        bool                         enabled,
        ProtectedItemExclusionConfig config,
        uint                         itemID
    )
    {
        if (!enabled)
        {
            return false;
        }

        var baseItemID = ItemUtil.GetBaseId(itemID).ItemId;
        return baseItemID != 0 &&
               !config.DisabledExcludedItemIDs.Contains(baseItemID) &&
               (DefaultItemIDSet.Value.Contains(baseItemID) || config.CustomExcludedItemIDs.Contains(baseItemID));
    }

    public static bool Normalize(ProtectedItemExclusionConfig config)
    {
        var changed = NormalizeSet(config.CustomExcludedItemIDs);
        changed |= NormalizeSet(config.DisabledExcludedItemIDs);
        changed |= config.CustomExcludedItemIDs.RemoveWhere(IsDefaultItem) > 0;
        if (changed)
        {
            config.Revision++;
        }

        return changed;
    }

    public static bool AddCustomItem
    (
        ProtectedItemExclusionConfig config,
        uint                         itemID
    )
    {
        var normalizedItemID = ItemUtil.GetBaseId(itemID).ItemId;
        if (normalizedItemID == 0 ||
            IsDefaultItem(normalizedItemID) ||
            !config.CustomExcludedItemIDs.Add(normalizedItemID))
        {
            return false;
        }

        config.DisabledExcludedItemIDs.Remove(normalizedItemID);
        config.Revision++;
        return true;
    }

    public static void MarkChanged(ProtectedItemExclusionConfig config) => config.Revision++;

    private static bool NormalizeSet(HashSet<uint> itemIDs)
    {
        var changed = itemIDs.Remove(0);
        List<uint>? toAdd = null;
        foreach (var itemID in itemIDs)
        {
            var baseItemID = ItemUtil.GetBaseId(itemID).ItemId;
            if (baseItemID == itemID)
            {
                continue;
            }

            toAdd ??= [];
            if (baseItemID != 0)
            {
                toAdd.Add(baseItemID);
            }
        }

        if (toAdd is null)
        {
            return changed;
        }

        itemIDs.RemoveWhere(static id => ItemUtil.GetBaseId(id).ItemId != id);
        itemIDs.UnionWith(toAdd);
        return true;
    }

    private static FrozenSet<uint> BuildDefaultItemIDs()
    {
        var itemIDs = new HashSet<uint>();
        foreach (var series in RelicWeaponCatalog.Series)
        {
            foreach (var stage in series.StageItemIds)
            {
                itemIDs.UnionWith(stage);
            }

            itemIDs.UnionWith(series.ShieldItemIds);
        }

        foreach (var additionalItemIDs in RelicWeaponCatalog.AdditionalItemIds.Values)
        {
            itemIDs.UnionWith(additionalItemIDs);
        }

        itemIDs.UnionWith(OccultCrescentItemIDs);
        itemIDs.UnionWith([50_430, 50_431, 50_432, 50_433]);
        itemIDs.Remove(0);
        return itemIDs.ToFrozenSet();
    }

    private static uint[] BuildOrderedDefaultItemIDs()
    {
        var itemIDs = new uint[DefaultItemIDSet.Value.Count];
        var index = 0;
        foreach (var itemID in DefaultItemIDSet.Value)
        {
            itemIDs[index++] = itemID;
        }

        Array.Sort(itemIDs);
        return itemIDs;
    }
}
