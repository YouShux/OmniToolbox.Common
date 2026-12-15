using System.Collections.Frozen;
using System.Threading;
using System.Threading.Tasks;
using Lumina.Excel.Sheets;
using OmenTools;
using OmenTools.Info.Game.ItemSource;
using OmenTools.Info.Game.ItemSource.Enums;
using OmenTools.Interop.Game.Lumina;

namespace OmniToolbox.Collections;

public sealed partial class CollectionSourceService
{
    private static readonly (uint ItemId, CollectionSourceCategory Category)[] FixedCurrencyCategories =
    [
        (1, CollectionSourceCategory.Gil),
        (20, CollectionSourceCategory.CompanySeals),
        (21, CollectionSourceCategory.CompanySeals),
        (22, CollectionSourceCategory.CompanySeals),
        (25, CollectionSourceCategory.PvP),
        (21_067, CollectionSourceCategory.PvP),
        (36_656, CollectionSourceCategory.PvP),
        (40_479, CollectionSourceCategory.PvP),
        (30_341, CollectionSourceCategory.Duty),
        (27, CollectionSourceCategory.TheHunt),
        (10_307, CollectionSourceCategory.TheHunt),
        (26_533, CollectionSourceCategory.TheHunt),
        (26_807, CollectionSourceCategory.Fate),
        (29, CollectionSourceCategory.MGP),
        (41_629, CollectionSourceCategory.MGP),
        (10_308, CollectionSourceCategory.Scrips),
        (10_309, CollectionSourceCategory.Scrips),
        (10_310, CollectionSourceCategory.Scrips),
        (10_311, CollectionSourceCategory.Scrips),
        (17_833, CollectionSourceCategory.Scrips),
        (17_834, CollectionSourceCategory.Scrips),
        (25_199, CollectionSourceCategory.Scrips),
        (25_200, CollectionSourceCategory.Scrips),
        (33_913, CollectionSourceCategory.Scrips),
        (33_914, CollectionSourceCategory.Scrips),
        (41_784, CollectionSourceCategory.Scrips),
        (41_785, CollectionSourceCategory.Scrips),
        (28_063, CollectionSourceCategory.RestorationZone),
        (47_343, CollectionSourceCategory.RestorationZone),
        (47_594, CollectionSourceCategory.RestorationZone),
        (47_868, CollectionSourceCategory.FieldOperations),
        (21_172, CollectionSourceCategory.Achievement)
    ];

    private async Task BuildExchangeCategoriesAsync(CancellationToken cancellationToken)
    {
        using var timeoutCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCancellation.CancelAfter(TimeSpan.FromMinutes(2));
        var buildCancellationToken = timeoutCancellation.Token;
        try
        {
            var sourceState = ItemSourceInfo.QueryExchangeItems(1).State;
            while (sourceState == ItemSourceQueryState.Building)
            {
                await Task.Delay(1_000, buildCancellationToken).ConfigureAwait(false);
                sourceState = ItemSourceInfo.QueryExchangeItems(1).State;
            }

            if (sourceState == ItemSourceQueryState.Failed)
            {
                return;
            }

            var seeds = categorySeeds;
            var shopDeps = wikiShopDependencies;
            var allItemIds = itemIds;
            if (seeds is null || shopDeps is null || allItemIds is null)
            {
                return;
            }

            var categories = CreateCategoryMap(seeds);
            PropagateCategories(categories, shopDeps, buildCancellationToken);
            var dependencies = new Dictionary<uint, HashSet<uint>>();
            var purchasableItems = new HashSet<uint>();
            for (var index = 0; index < allItemIds.Length; index++)
            {
                buildCancellationToken.ThrowIfCancellationRequested();
                var costItemID = allItemIds[index];
                var result = ItemSourceInfo.QueryExchangeItems(costItemID);
                if (result is { State: ItemSourceQueryState.Ready, Data: { } data })
                {
                    for (var itemIndex = 0; itemIndex < data.Items.Count; itemIndex++)
                    {
                        var targetItemID = data.Items[itemIndex].ItemID;
                        AddCategory(categories, targetItemID, CollectionSourceCategory.Shop);
                        var isPurchasable = costItemID == 1 && HasStandaloneGilPrice(targetItemID);
                        if (isPurchasable)
                        {
                            purchasableItems.Add(targetItemID);
                        }

                        if (costItemID != 1 || isPurchasable)
                        {
                            AddDependency(dependencies, targetItemID, costItemID);
                        }
                    }
                }

                if ((index & 255) == 255)
                {
                    await Task.Delay(1, buildCancellationToken).ConfigureAwait(false);
                }
            }

            Volatile.Write(ref purchasableItemIds, purchasableItems.ToFrozenSet());
            Volatile.Write(ref itemCategoryMasks, ResolveCategories(categories, dependencies, buildCancellationToken));
            Volatile.Write(
                ref openingStageRestrictedItemIds,
                ExpandOpeningStageRestrictedItems(
                    Volatile.Read(ref openingStageRestrictedItemIds).ToHashSet(),
                    dependencies));
            Interlocked.Increment(ref revision);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception)
        {
        }
        finally
        {
            categorySeeds        = null;
            wikiShopDependencies = null;
            itemIds              = null;
        }
    }

    private static bool HasStandaloneGilPrice(uint itemID) => ItemSourceInfo.Query(itemID) is { State: ItemSourceQueryState.Ready, Data: { } data } &&
               data.NPCInfos.Any(npc =>
                   npc.CostInfos.Any(cost => cost.ItemID == 1) &&
                   npc.CostInfos.All(cost => cost.ItemID == 1));

    private static Dictionary<uint, uint> CreateCategoryMap(FrozenDictionary<uint, uint> seeds)
    {
        var categories = new Dictionary<uint, uint>(seeds.Count);
        foreach (var (itemId, mask) in seeds)
        {
            categories.Add(itemId, mask);
        }

        return categories;
    }

    private static FrozenSet<CollectionSourceCategory> BuildCategorySet(uint mask)
    {
        var list = new List<CollectionSourceCategory>(System.Numerics.BitOperations.PopCount(mask));
        while (mask != 0)
        {
            var bit = System.Numerics.BitOperations.TrailingZeroCount(mask);
            list.Add((CollectionSourceCategory)bit);
            mask &= mask - 1;
        }
        return list.ToFrozenSet();
    }

    private FrozenDictionary<uint, uint> ResolveCategories
    (
        Dictionary<uint, uint>                   categories,
        IReadOnlyDictionary<uint, HashSet<uint>> dependencies,
        CancellationToken                        cancellationToken = default
    )
    {
        PropagateCategories(categories, dependencies, cancellationToken);
        foreach (var (setItemID, memberItemIDs) in itemSetItemIDs)
        {
            cancellationToken.ThrowIfCancellationRequested();
            foreach (var memberItemID in memberItemIDs)
            {
                if (categories.TryGetValue(memberItemID, out var memberMask) && memberMask != 0)
                {
                    categories[setItemID] = categories.GetValueOrDefault(setItemID) | memberMask;
                }
            }
        }

        return categories
            .Where(static pair => pair.Value != 0)
            .ToFrozenDictionary(static pair => pair.Key, static pair => pair.Value);
    }

    private static void PropagateCategories
    (
        Dictionary<uint, uint>                   categories,
        IReadOnlyDictionary<uint, HashSet<uint>> dependencies,
        CancellationToken                        cancellationToken = default
    )
    {
        const uint NON_PROPAGATED_MASK =
            (1u << (int)CollectionSourceCategory.Shop) |
            (1u << (int)CollectionSourceCategory.Container);

        for (var depth = 0; depth < 10; depth++)
        {
            var changed = false;
            foreach (var (itemId, sourceItemIds) in dependencies)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var currentMask = categories.GetValueOrDefault(itemId);
                var updatedMask = currentMask;
                foreach (var sourceItemID in sourceItemIds)
                {
                    if (categories.TryGetValue(sourceItemID, out var sourceMask))
                    {
                        updatedMask |= sourceMask & ~NON_PROPAGATED_MASK;
                    }
                }

                if (updatedMask != currentMask)
                {
                    categories[itemId] = updatedMask;
                    changed = true;
                }
            }

            if (!changed)
            {
                break;
            }
        }
    }

    private static FrozenDictionary<uint, IReadOnlyList<uint>> BuildExchangeTargetsByCostItemID
    (
        IReadOnlyDictionary<uint, HashSet<uint>> dependencies
    )
    {
        var targetsByCostItemID = new Dictionary<uint, HashSet<uint>>();
        foreach (var (targetItemID, costItemIDs) in dependencies)
        {
            foreach (var costItemID in costItemIDs)
            {
                AddDependency(targetsByCostItemID, costItemID, targetItemID);
            }
        }

        return targetsByCostItemID.ToFrozenDictionary(
            pair => pair.Key,
            pair => (IReadOnlyList<uint>)Array.AsReadOnly(pair.Value.Order().ToArray()));
    }

    internal static bool TryGetWikiShopRequirements
    (
        string     detail,
        out string requirements
    )
    {
        const string REQUIRED_PREFIX = "所需：";
        var startIndex = detail.IndexOf(REQUIRED_PREFIX, StringComparison.Ordinal);
        if (startIndex < 0)
        {
            requirements = string.Empty;
            return false;
        }

        startIndex += REQUIRED_PREFIX.Length;
        var endIndex = detail.IndexOf(" | ", startIndex, StringComparison.Ordinal);
        requirements = detail[
            startIndex..(endIndex < 0 ? detail.Length : endIndex)].Trim();
        return requirements.Length != 0;
    }

    private static (
        Dictionary<uint, uint> Categories,
        Dictionary<uint, HashSet<uint>> ShopDependencies,
        HashSet<uint> RestrictedItems,
        List<uint> GilShopItemIDs) BuildCategorySeeds
    (
        IReadOnlyDictionary<uint, HashSet<CollectionSource>> itemRows,
        IReadOnlyDictionary<uint, Item>                      itemsByID,
        IReadOnlyDictionary<uint, ContentFinderCondition>    contentFinderConditions,
        CancellationToken                                   cancellationToken
    )
    {
        var categories = new Dictionary<uint, uint>(itemRows.Count);
        var dependencies = new Dictionary<uint, HashSet<uint>>();
        var restrictedItems = new HashSet<uint>();
        var gilShopItemIDs = new List<uint>();
        foreach (var (itemId, sources) in itemRows)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var isGilShop = false;
            foreach (var source in sources)
            {
                var category = source.Category;
                if (category == CollectionSourceCategory.Duty &&
                    contentFinderConditions.TryGetValue(source.SourceID, out var condition))
                {
                    category = condition.ContentType.RowId switch
                    {
                        6 => CollectionSourceCategory.PvP,
                        9 => CollectionSourceCategory.TreasureHunts,
                        13 => CollectionSourceCategory.BeastTribes,
                        21 => CollectionSourceCategory.DeepDungeon,
                        _ => CollectionSourceCategory.Duty
                    };
                    if (condition.HighEndDuty && condition.ContentType.RowId == 5)
                        restrictedItems.Add(itemId);
                }
                AddCategory(categories, itemId, category);
                if (source.Category == CollectionSourceCategory.Achievement &&
                    source.SourceID != 0 &&
                    LuminaGetter.TryGetRow<Achievement>(source.SourceID, out var achievement) &&
                    achievement.AchievementCategory.Value.AchievementKind.RowId == 2)
                {
                    AddCategory(categories, itemId, CollectionSourceCategory.PvP);
                }
                if (source.Category == CollectionSourceCategory.Shop)
                {
                    isGilShop |= source.IsGilShop;
                    foreach (var costItemID in source.CostItemIDs)
                        AddDependency(dependencies, itemId, costItemID);
                }
            }
            if (isGilShop && itemsByID.TryGetValue(itemId, out var item) && item.PriceMid != 0)
                gilShopItemIDs.Add(itemId);
        }

        return (categories, dependencies, restrictedItems, gilShopItemIDs);
    }

    private static FrozenSet<uint> ExpandOpeningStageRestrictedItems
    (
        HashSet<uint>                            restrictedItems,
        IReadOnlyDictionary<uint, HashSet<uint>> dependencies
    )
    {
        for (var depth = 0; depth < 10; depth++)
        {
            var changed = false;
            foreach (var (itemID, costItemIDs) in dependencies)
            {
                if (costItemIDs.Any(restrictedItems.Contains))
                {
                    changed |= restrictedItems.Add(itemID);
                }
            }

            if (!changed)
            {
                break;
            }
        }

        return restrictedItems.ToFrozenSet();
    }

    private static void AddCurrencyCategories
    (
        Dictionary<uint, uint> categories,
        IEnumerable<Item>      items
    )
    {
        for (var index = 0; index < FixedCurrencyCategories.Length; index++)
        {
            AddCategory(
                categories,
                FixedCurrencyCategories[index].ItemId,
                FixedCurrencyCategories[index].Category);
        }

        foreach (var row in LuminaGetter.Get<TomestonesItem>())
        {
            if (row.Item.RowId != 0)
            {
                AddCategory(categories, row.Item.RowId, CollectionSourceCategory.Tomestones);
            }
        }

        foreach (var row in LuminaGetter.Get<BeastTribe>())
        {
            if (row.CurrencyItem.RowId != 0)
            {
                AddCategory(categories, row.CurrencyItem.RowId, CollectionSourceCategory.BeastTribes);
            }
        }

        foreach (var item in items)
        {
            switch (item.ItemSortCategory.RowId)
            {
                case 0:
                    if (item.FilterGroup is 55 or 56)
                    {
                        AddCategory(categories, item.RowId, CollectionSourceCategory.RestorationZone);
                    }
                    else if (item.FilterGroup == 47)
                    {
                        AddCategory(categories, item.RowId, CollectionSourceCategory.IslandSanctuary);
                    }

                    break;
                case 41:
                    AddCategory(categories, item.RowId, CollectionSourceCategory.DeepDungeon);
                    break;
                case 44:
                case 48:
                case 86:
                    AddCategory(categories, item.RowId, CollectionSourceCategory.FieldOperations);
                    break;
                case 55:
                    if (item.Unknown4 == 24_000)
                    {
                        AddCategory(categories, item.RowId, CollectionSourceCategory.Fate);
                    }
                    else if (item.Unknown4 is 10_000 or 3_000)
                    {
                        AddCategory(categories, item.RowId, CollectionSourceCategory.Duty);
                    }
                    else if (item.Unknown4 == 17_000)
                    {
                        AddCategory(categories, item.RowId, CollectionSourceCategory.Scrips);
                    }
                    else if ((item.Unknown4 is 0 or 1 or 5) && !item.Lot)
                    {
                        AddCategory(categories, item.RowId, CollectionSourceCategory.RestorationZone);
                    }

                    break;
            }
        }
    }

    private static void AddCategory
    (
        Dictionary<uint, uint>   categories,
        uint                     itemID,
        CollectionSourceCategory category
    )
    {
        categories[itemID] = categories.GetValueOrDefault(itemID) | (1u << (int)category);
    }

    private static void AddDependency
    (
        IDictionary<uint, HashSet<uint>> dependencies,
        uint                             itemID,
        uint                             sourceItemID
    )
    {
        if (itemID == 0 || sourceItemID == 0 || itemID == sourceItemID)
        {
            return;
        }

        if (!dependencies.TryGetValue(itemID, out var sourceItemIds))
        {
            sourceItemIds = [];
            dependencies.Add(itemID, sourceItemIds);
        }

        sourceItemIds.Add(sourceItemID);
    }
}
