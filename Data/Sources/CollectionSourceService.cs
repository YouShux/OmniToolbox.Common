using System.Collections.Concurrent;
using System.Collections.Frozen;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Lumina.Excel.Sheets;
using Lumina.Text.ReadOnly;
using OmenTools.Interop.Game.Lumina;
using OmniToolbox.Data;
using OmniToolbox.Items;
using TreeTools.Threading;
using Action = System.Action;

namespace OmniToolbox.Collections;

public sealed partial class CollectionSourceService : IAsyncDisposable
{
    private static readonly IReadOnlyList<CollectionSource>     EmptySources    = Array.Empty<CollectionSource>();
    private static readonly FrozenSet<CollectionSourceCategory> EmptyCategories =
        Array.Empty<CollectionSourceCategory>().ToFrozenSet();
    private static readonly FrozenSet<uint>                     EmptyItemIDs    = Array.Empty<uint>().ToFrozenSet();
    private static readonly ConcurrentDictionary<ulong, FrozenSet<CollectionSourceCategory>> CategorySetsByMask = new();

    private readonly FrozenSet<uint>                                         unobtainableItemIds;
    private readonly FrozenSet<uint>                                         mogStationItemIds;
    private readonly CollectionSource[]                                      sourcePool;
    private readonly int[]                                                   itemSourceIndices;
    private readonly FrozenDictionary<uint, ulong>                           itemSourceRanges;
    private readonly FrozenDictionary<uint, uint[]>                          itemSetItemIDs;
    private readonly FrozenDictionary<uint, IReadOnlyList<uint>>             blindBoxDropPools;
    private readonly FrozenDictionary<uint, IReadOnlyList<uint>>             containerDropPools;
    private readonly FrozenDictionary<uint, IReadOnlyList<uint>>             tooltipContainerDropPools;
    private readonly FrozenDictionary<uint, IReadOnlyList<CollectionSource>> blueMageSources;
    private readonly FrozenDictionary<uint, IReadOnlyList<BlueSpellSource>>  blueSpellRows;
    private readonly FrozenDictionary<uint, uint>                            relicAchievementIds;
    private readonly FrozenDictionary<uint, FishingWindowCondition>          fishingConditionsByItemID;
    private FrozenDictionary<uint, uint[]>?                                  desynthOutputsBySourceItemID;
    private FrozenDictionary<uint, uint[]>?                                  reductionOutputsBySourceItemID;
    private FrozenDictionary<uint, (uint ClassJobCategoryID, byte Level)>?   retainerVenturesByItemID;
    private FrozenSet<uint>?                                                 leveRewardItemIDs;
    private readonly object                                                  lazySupplementalLock = new();
    private FrozenDictionary<uint, ulong>?                                   categorySeeds;
    private Dictionary<uint, HashSet<uint>>?                                 wikiShopDependencies;
    private readonly FrozenDictionary<uint, IReadOnlyList<uint>>             exchangeTargetsByCostItemID;
    private FrozenSet<uint>                                                  openingStageRestrictedItemIds;
    private uint[]?                                                          itemIds;
    private readonly CancellationTokenSource                                 categoryBuildCancellation;
    private Task?                                                            exchangeCategoryTask;
    private int                                                              exchangeBuildStarted;
    private FrozenDictionary<uint, ulong>                                    itemCategoryMasks;
    private FrozenSet<uint>                                                  purchasableItemIds            = EmptyItemIDs;
    private long                                                             revision;
    private readonly object                                                  disposalLock                  = new();
    private Task?                                                            disposal;

    public CollectionSourceService()
        : this(null, null, null, null, default)
    {
    }

    private CollectionSourceService
    (
        Dictionary<uint, Item>? preparedItems,
        WikiItemData?           wikiItems,
        JsonDocument?           fishingDocument,
        PreparedSourceText?     preparedText,
        CancellationToken       cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();
        var itemsByID = preparedItems ?? LuminaGetter.Get<Item>()
            .Where(item => item.RowId != 0)
            .ToDictionary(item => item.RowId);
        itemSetItemIDs = preparedText?.ItemSetItemIDs ?? LuminaGetter.Get<MirageStoreSetItem>()
            .Where(set => itemsByID.ContainsKey(set.RowId))
            .ToFrozenDictionary(
                set => set.RowId,
                set => ItemSetCatalog.GetItemSlots(set.RowId).Where(itemID => itemID != 0).ToArray());
        var wikiSources = ReadWikiItemSources(wikiItems, preparedText?.QuestNames, cancellationToken, preparedText?.ItemNames);
        unobtainableItemIds = wikiSources.UnobtainableItemIds;
        blindBoxDropPools   = wikiSources.BlindBoxDropPools.ToFrozenDictionary(
            pair => pair.Key,
            pair => (IReadOnlyList<uint>)Array.AsReadOnly(pair.Value.Order().ToArray()));
        var containerDropPools = wikiSources.ContainerDropPools;
        var itemRows = wikiSources.ItemSources;
        var relicAchievements = new Dictionary<uint, uint>();
        var fishingConditions = new Dictionary<uint, FishingWindowCondition>();
        AddFishingSources(itemRows, fishingConditions, fishingDocument, preparedText, cancellationToken);
        fishingConditionsByItemID = fishingConditions.ToFrozenDictionary();
        AddRelicMaterialSources(itemRows);

        EmbeddedData.ReadRows("RelicItemIdToAchievement.csv", csv =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            var itemID = csv.GetField<uint>("ItemId");
            var achievementID = csv.GetField<uint>("AchievementId");
            if (itemID != 0 && achievementID != 0)
            {
                relicAchievements.TryAdd(itemID, achievementID);
            }
        });

        cancellationToken.ThrowIfCancellationRequested();
        AddCurrentMogStationSources(itemRows);
        AddPromotionalUnlockSources(itemRows);
        AddContainerSources(itemRows, itemsByID, containerDropPools, preparedText?.ItemNames, preparedText?.ContainerSourceRows);
        this.containerDropPools   = BuildContainerDropPools(containerDropPools, itemsByID, itemSetItemIDs);
        tooltipContainerDropPools = BuildTooltipContainerDropPools(containerDropPools, itemsByID);
        cancellationToken.ThrowIfCancellationRequested();
        AddCraftingSources(itemRows);
        cancellationToken.ThrowIfCancellationRequested();
        if (preparedText is null)
        {
            AddPVPSeasonPortraitSources(itemRows);
            foreach (var series in LuminaGetter.Get<PvPSeries>())
                AddPVPSeriesSources(itemRows, series);
            foreach (var toolClass in LuminaGetter.Get<WKSCosmoToolClass>())
                AddCosmicToolSources(itemRows, toolClass);
            AddCosmicToolReplicaSources(itemRows);
            foreach (var stage in LuminaGetter.Get<RelicItem>())
                AddRelicSources(itemRows, stage);
            foreach (var questID in UnfinishedRelicQuestIDs)
                AddUnfinishedRelicSources(itemRows, questID);
            foreach (var questID in DisguiseEquipmentQuestIDs)
                AddDisguiseEquipmentSources(itemRows, questID);
            foreach (var itemID in RetiredArdentEquipmentIDs)
                AddRetiredArdentEquipmentSource(itemRows, itemID);
            foreach (var itemID in EternalBondWristletIDs)
                AddEternalBondWristletSource(itemRows, itemID);
            foreach (var itemID in LegacyGatheringToolIDs)
                AddLegacyGatheringToolSource(itemRows, itemID);
            foreach (var row in ReadHistoricalEquipmentSourceRows(cancellationToken))
                AddHistoricalEquipmentSource(itemRows, row.ItemID, row.ConditionID);
        }
        else
        {
            foreach (var (itemID, sources) in preparedText.SupplementalSources)
                foreach (var source in sources)
                    AddSource(itemRows, itemID, source);
        }
        cancellationToken.ThrowIfCancellationRequested();
        if (preparedText is null)
            AddTripleTriadSources(itemRows, itemsByID);
        else
            foreach (var (itemID, sources) in preparedText.TripleTriadSources)
                foreach (var source in sources)
                    AddSource(itemRows, itemID, source);
        AddItemSetSources(itemRows, itemsByID, preparedText?.ItemNames);

        var contentFinderConditions = new Dictionary<uint, ContentFinderCondition>();
        foreach (var condition in LuminaGetter.Get<ContentFinderCondition>())
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (condition.Content.RowId != 0)
            {
                contentFinderConditions.TryAdd(condition.RowId, condition);
            }
        }
        var (categories, shopDependencies, restrictedItems, gilShopItemIDs) =
            BuildCategorySeeds(itemRows, itemsByID, contentFinderConditions, cancellationToken);
        AddCurrencyCategories(categories, itemsByID.Values);
        foreach (var itemID in gilShopItemIDs)
            AddCategory(categories, itemID, CollectionSourceCategory.Gil);
        wikiShopDependencies          = shopDependencies;
        exchangeTargetsByCostItemID   = BuildExchangeTargetsByCostItemID(wikiShopDependencies);
        openingStageRestrictedItemIds = ExpandOpeningStageRestrictedItems(restrictedItems, wikiShopDependencies);
        categorySeeds                 = categories.ToFrozenDictionary();
        itemCategoryMasks             = ResolveCategories(categories, wikiShopDependencies, cancellationToken);
        itemIds                       = itemsByID.Keys.Order().ToArray();

        var blueSpellDetails = new Dictionary<uint, List<BlueSpellSource>>();
        EmbeddedData.ReadRows("BlueSpells.csv", csv =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            var actionID = csv.GetField<uint>("ActionId");
            if (actionID == 0)
            {
                return;
            }

            var sourceType = csv.GetField<string>("SourceType") ?? string.Empty;
            var mobDescription = csv.GetField<string>("MobDescription") ?? string.Empty;
            var locationDescription = csv.GetField<string>("LocationDescription") ?? string.Empty;
            var x = csv.GetField<float?>("X");
            var y = csv.GetField<float?>("Y");
            var level = csv.GetField<uint?>("Level");
            var note = csv.GetField<string>("Note") ?? string.Empty;
            if (!blueSpellDetails.TryGetValue(actionID, out var details))
            {
                blueSpellDetails[actionID] = details = [];
            }

            details.Add(new(sourceType, mobDescription, locationDescription, x, y, level, note)
            {
                DutyID = csv.GetField<uint>("DutyID"),
                TerritoryID = csv.GetField<uint>("TerritoryID")
            });
        });

        AddSupplementalSourceLocations(itemRows);
        var mogStationItems = new HashSet<uint>();
        foreach (var (itemID, sources) in itemRows)
        {
            foreach (var source in sources)
            {
                if (source.Category == CollectionSourceCategory.MogStation)
                {
                    mogStationItems.Add(itemID);
                    break;
                }
            }
        }
        mogStationItemIds = mogStationItems.ToFrozenSet();
        (sourcePool, itemSourceIndices, itemSourceRanges) = FreezePooled(itemRows);
        blueMageSources     = BuildBlueMageSources(blueSpellDetails);
        blueSpellRows       = blueSpellDetails.ToFrozenDictionary(
            pair => pair.Key,
            pair => (IReadOnlyList<BlueSpellSource>)pair.Value.ToArray());
        relicAchievementIds = relicAchievements.ToFrozenDictionary();
        cancellationToken.ThrowIfCancellationRequested();
        categoryBuildCancellation = new();
    }

    public long Revision => Interlocked.Read(ref revision);

    public static Task<CollectionSourceService> CreateAsync(CancellationToken cancellationToken = default) =>
        CreateAsync(null, cancellationToken);

    internal static Task<CollectionSourceService> CreateAsync
    (
        GameItemSnapshot? itemSnapshot,
        CancellationToken cancellationToken
    ) => CreateAsync(itemSnapshot, null, cancellationToken);

    internal static async Task<CollectionSourceService> CreateAsync
    (
        GameItemSnapshot? itemSnapshot,
        GameDataSnapshot? dataSnapshot,
        CancellationToken cancellationToken
    )
    {
        var wikiItems = await Task.Run(() => dataSnapshot?.GetWikiItems(cancellationToken)
            ?? EmbeddedData.GetWikiItems(cancellationToken), cancellationToken).ConfigureAwait(false);
        using var ownedFishingDocument = dataSnapshot is null
            ? await Task.Run(() => ReadDocument("FishingSources.json"), cancellationToken).ConfigureAwait(false) : null;
        var fishingDocument = dataSnapshot?.GetSelected("FishingSources.json").Document ?? ownedFishingDocument
            ?? throw new InvalidOperationException("Fishing sources are unavailable.");
        itemSnapshot ??= await GameItemSnapshot.CreateAsync(cancellationToken).ConfigureAwait(false);
        var itemsByID = itemSnapshot.ItemsByID;
        var text = new PreparedSourceText { ItemSnapshot = itemSnapshot };
        var prepared = await Task.Run(() =>
        {
            var cards = itemsByID.Values
                .Where(item => item.ItemAction.IsValid && item.ItemAction.Value.Action.RowId == 3_357)
                .ToArray();
            cancellationToken.ThrowIfCancellationRequested();
            var toolClasses = LuminaGetter.Get<WKSCosmoToolClass>().ToArray();
            var pvpSeries = LuminaGetter.Get<PvPSeries>().ToArray();
            var relicStages = LuminaGetter.Get<RelicItem>().ToArray();
            var historicalEquipment = ReadHistoricalEquipmentSourceRows(cancellationToken);
            var sourceTextIDs = GetSourceTextIDs(wikiItems, fishingDocument, itemsByID, text,
                toolClasses, pvpSeries, relicStages, cancellationToken);
            var captures = new List<Action>();
            AddCaptures(captures, sourceTextIDs.QuestIDs, questID =>
            {
                if (LuminaGetter.TryGetRow<Quest>(questID, out var quest))
                    CaptureQuestName(quest, text);
            });
            AddCaptures(captures, sourceTextIDs.PlaceNameIDs, placeNameID =>
                text.PlaceText[placeNameID] = new(LuminaGetter.TryGetRow<PlaceName>(placeNameID, out var place) ? place.Name : default));
            AddCaptures(captures, sourceTextIDs.WeatherIDs, weatherID =>
                text.WeatherText[weatherID] = new(LuminaGetter.TryGetRow<Weather>(weatherID, out var weather) ? weather.Name : default));
            AddCaptures(captures, cards, item => AddTripleTriadSource(text.TripleTriadSources, item, text));
            AddCaptures(captures, toolClasses, toolClass => AddCosmicToolSources(text.SupplementalSources, toolClass, text));
            AddCosmicToolReplicaCaptures(captures, text);
            AddPVPSeasonPortraitCaptures(captures, text);
            AddCaptures(captures, pvpSeries, series => BuildSource(text, () =>
                AddPVPSeriesSources(text.SupplementalSources, series, text, buildImmediately: true)));
            AddCaptures(captures, relicStages, stage => AddRelicSources(text.SupplementalSources, stage, text));
            AddCaptures(captures, UnfinishedRelicQuestIDs, questID => AddUnfinishedRelicSources(text.SupplementalSources, questID, text));
            AddCaptures(captures, DisguiseEquipmentQuestIDs, questID => AddDisguiseEquipmentSources(text.SupplementalSources, questID, text));
            AddCaptures(captures, RetiredArdentEquipmentIDs, itemID => AddRetiredArdentEquipmentSource(text.SupplementalSources, itemID, text));
            AddCaptures(captures, EternalBondWristletIDs, itemID => AddEternalBondWristletSource(text.SupplementalSources, itemID, text));
            AddCaptures(captures, LegacyGatheringToolIDs, itemID => AddLegacyGatheringToolSource(text.SupplementalSources, itemID, text));
            AddCaptures(captures, historicalEquipment, row => AddHistoricalEquipmentSource(text.SupplementalSources, row.ItemID, row.ConditionID, text));
            return (TextIDs: sourceTextIDs, Captures: captures);
        }, cancellationToken).ConfigureAwait(false);
        var textIDs = prepared.TextIDs;
        await itemSnapshot.PrepareNamesAsync(textIDs.ItemIDs, cancellationToken).ConfigureAwait(false);
        await FrameworkWorkScheduler.RunAsync(prepared.Captures, capture => capture(), cancellationToken).ConfigureAwait(false);
        prepared.Captures.Clear();
        return await Task.Run(() =>
        {
            foreach (var itemID in textIDs.ItemIDs)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (itemsByID.TryGetValue(itemID, out var item))
                    text.ItemNames[itemID] = itemSnapshot.GetName(item);
            }
            text.BuildSources(cancellationToken);
            return new CollectionSourceService(itemsByID, wikiItems, fishingDocument, text, cancellationToken);
        }, cancellationToken).ConfigureAwait(false);
    }

    public bool IsExchangeIndexBuilding =>
        Volatile.Read(ref exchangeCategoryTask) is { IsCompleted: false };

    private void EnsureExchangeCategoriesStarted()
    {
        if (Volatile.Read(ref exchangeBuildStarted) != 0)
            return;

        lock (disposalLock)
        {
            if (disposal is not null || exchangeBuildStarted != 0)
                return;

            Volatile.Write(ref exchangeBuildStarted, 1);
            Volatile.Write(
                ref exchangeCategoryTask,
                Task.Run(() => BuildExchangeCategoriesAsync(categoryBuildCancellation.Token)));
        }
    }

    public IReadOnlyList<CollectionSource> GetItemSources(uint itemID)
    {
        if (!itemSourceRanges.TryGetValue(itemID, out var packed))
            return EmptySources;
        var count = (int)(packed & 0xFF_FFFFu);
        if (count == 0)
            return EmptySources;
        var offset = (int)(packed >> 24);
        return new CollectionSourceSlice(sourcePool, itemSourceIndices, offset, count);
    }

    public IReadOnlyDictionary<uint, IReadOnlyList<uint>> BlindBoxDropPools => blindBoxDropPools;

    public IReadOnlyList<uint> GetBlindBoxDropPool(uint blindBoxItemID) =>
        blindBoxDropPools.TryGetValue(blindBoxItemID, out var itemIds)
            ? itemIds
            : Array.Empty<uint>();

    public IReadOnlyDictionary<uint, IReadOnlyList<uint>> ContainerDropPools => containerDropPools;

    public IReadOnlyList<uint> GetContainerDropPool(uint containerItemID) =>
        containerDropPools.TryGetValue(containerItemID, out var itemIds)
            ? itemIds
            : Array.Empty<uint>();

    public IReadOnlyDictionary<uint, IReadOnlyList<uint>> TooltipContainerDropPools => tooltipContainerDropPools;

    public IReadOnlyList<uint> GetTooltipContainerDropPool(uint containerItemID) =>
        tooltipContainerDropPools.TryGetValue(containerItemID, out var itemIds)
            ? itemIds
            : Array.Empty<uint>();

    public IReadOnlyList<uint> GetExchangeTargets(uint costItemID) =>
        exchangeTargetsByCostItemID.TryGetValue(costItemID, out var itemIds)
            ? itemIds
            : Array.Empty<uint>();

    public IReadOnlyList<CollectionSource> GetBlueMageSources(uint actionID) =>
        blueMageSources.GetValueOrDefault(actionID, EmptySources);

    public IReadOnlyList<BlueSpellSource> GetBlueSpellRows(uint actionID) =>
        blueSpellRows.GetValueOrDefault(actionID, []);

    public IReadOnlySet<CollectionSourceCategory> GetItemCategories(uint itemID)
    {
        EnsureExchangeCategoriesStarted();
        return Volatile.Read(ref itemCategoryMasks).TryGetValue(itemID, out var mask) && mask != 0
            ? CategorySetsByMask.GetOrAdd(mask, BuildCategorySet)
            : EmptyCategories;
    }

    public bool IsOpeningStageRestricted(uint itemID)
    {
        EnsureExchangeCategoriesStarted();
        return Volatile.Read(ref openingStageRestrictedItemIds).Contains(itemID);
    }

    public ItemAvailability GetItemAvailability(uint itemID)
    {
        if (unobtainableItemIds.Contains(itemID) || RetiredArdentEquipmentIDs.Contains(itemID))
            return ItemAvailability.Unobtainable;

        EnsureExchangeCategoriesStarted();
        return Volatile.Read(ref purchasableItemIds).Contains(itemID)
            ? ItemAvailability.Purchasable
            : ItemAvailability.Obtainable;
    }

    public bool IsMogStationItem(uint itemID) => mogStationItemIds.Contains(itemID);

    public bool IsMogStationExclusive(uint itemID)
    {
        if (!mogStationItemIds.Contains(itemID))
            return false;
        if (GetItemAvailability(itemID) == ItemAvailability.Purchasable)
            return false;

        var sources = GetItemSources(itemID);
        for (var index = 0; index < sources.Count; index++)
        {
            if (sources[index].Category is not (CollectionSourceCategory.MogStation or
                                                CollectionSourceCategory.Event or
                                                CollectionSourceCategory.NoSource))
            {
                return false;
            }
        }

        return true;
    }

    public bool IsInGameObtainable(uint itemID) =>
        GetItemAvailability(itemID) != ItemAvailability.Unobtainable &&
        !IsMogStationExclusive(itemID);

    public bool TryGetRelicAchievementID
    (
        uint     itemID,
        out uint achievementID
    ) =>
        relicAchievementIds.TryGetValue(itemID, out achievementID);

    public bool TryGetFishingCondition
    (
        uint                       itemID,
        out FishingWindowCondition condition
    ) =>
        fishingConditionsByItemID.TryGetValue(itemID, out condition);

    public bool IsFishAvailableNowOrSoon
    (
        uint itemID,
        long nowUnixSeconds,
        int  soonMinutes = 30
    )
    {
        if (!fishingConditionsByItemID.TryGetValue(itemID, out var condition))
            return false;

        var status = EorzeaWeatherCalculator.EvaluateFishingWindow(condition, nowUnixSeconds);
        return status.HasWindow && (status.IsOpenNow || status.StartsInSeconds <= soonMinutes * 60L);
    }

    public IReadOnlyList<uint> GetDesynthOutputs(uint itemID)
    {
        if (itemID == 0)
            return Array.Empty<uint>();
        EnsureSupplementOutputIndexes();
        return desynthOutputsBySourceItemID!.TryGetValue(itemID, out var outputs)
            ? outputs
            : Array.Empty<uint>();
    }

    public IReadOnlyList<uint> GetReductionOutputs(uint itemID)
    {
        if (itemID == 0)
            return Array.Empty<uint>();
        EnsureSupplementOutputIndexes();
        return reductionOutputsBySourceItemID!.TryGetValue(itemID, out var outputs)
            ? outputs
            : Array.Empty<uint>();
    }

    public bool TryGetRetainerVentureSource
    (
        uint     itemID,
        out uint classJobCategoryID,
        out byte level
    )
    {
        if (itemID == 0)
        {
            classJobCategoryID = 0;
            level = 0;
            return false;
        }

        EnsureExdSupplementalSources();
        if (retainerVenturesByItemID!.TryGetValue(itemID, out var info))
        {
            classJobCategoryID = info.ClassJobCategoryID;
            level = info.Level;
            return true;
        }

        classJobCategoryID = 0;
        level = 0;
        return false;
    }

    public bool HasLeveRewardSource(uint itemID)
    {
        if (itemID == 0)
            return false;

        EnsureExdSupplementalSources();
        return leveRewardItemIDs!.Contains(itemID);
    }

    private void EnsureSupplementOutputIndexes()
    {
        if (Volatile.Read(ref desynthOutputsBySourceItemID) is not null)
            return;

        lock (lazySupplementalLock)
        {
            if (desynthOutputsBySourceItemID is not null)
                return;

            var desynth = new Dictionary<uint, HashSet<uint>>();
            var reduction = new Dictionary<uint, HashSet<uint>>();
            foreach (var row in EmbeddedData.GetItemCatalog().ItemSupplements)
            {
                if (row.ItemID == 0 || row.SourceItemID == 0 || row.ItemID == row.SourceItemID)
                    continue;
                // 跳过基础碎晶/水晶/晶簇（ItemID 2..19），避免分解与精选摘要被碎晶刷屏。
                if (row.ItemID is >= 2 and <= 19)
                    continue;

                Dictionary<uint, HashSet<uint>>? target = row.Source switch
                {
                    1 => desynth,
                    2 => reduction,
                    _ => null
                };
                if (target is null)
                    continue;

                if (!target.TryGetValue(row.SourceItemID, out var outputs))
                {
                    outputs = [];
                    target.Add(row.SourceItemID, outputs);
                }
                outputs.Add(row.ItemID);
            }

            reductionOutputsBySourceItemID = reduction.ToFrozenDictionary(
                static pair => pair.Key,
                static pair => pair.Value.Order().ToArray());
            Volatile.Write(
                ref desynthOutputsBySourceItemID,
                desynth.ToFrozenDictionary(
                    static pair => pair.Key,
                    static pair => pair.Value.Order().ToArray()));
        }
    }

    private void EnsureExdSupplementalSources()
    {
        if (Volatile.Read(ref retainerVenturesByItemID) is not null)
            return;

        lock (lazySupplementalLock)
        {
            if (retainerVenturesByItemID is not null)
                return;

            var ventures = new Dictionary<uint, (uint ClassJobCategoryID, byte Level)>();
            foreach (var task in LuminaGetter.Get<RetainerTask>())
            {
                if (task.RowId == 0 || task.IsRandom || task.Task.RowId == 0)
                    continue;
                if (!LuminaGetter.TryGetRow<RetainerTaskNormal>(task.Task.RowId, out var normal) ||
                    normal.Item.RowId == 0)
                    continue;

                var itemID = normal.Item.RowId;
                var level = task.RetainerLevel;
                if (!ventures.TryGetValue(itemID, out var existing) || level < existing.Level)
                    ventures[itemID] = (task.ClassJobCategory.RowId, level);
            }

            var leves = new HashSet<uint>();
            foreach (var group in LuminaGetter.Get<LeveRewardItemGroup>())
            {
                if (group.RowId == 0)
                    continue;
                for (var i = 0; i < group.Item.Count; i++)
                {
                    var rewardID = group.Item[i].RowId;
                    if (rewardID != 0)
                        leves.Add(rewardID);
                }
            }

            leveRewardItemIDs = leves.ToFrozenSet();
            Volatile.Write(ref retainerVenturesByItemID, ventures.ToFrozenDictionary());
        }
    }

    /// <summary>取消来源分类构建，异步等待实际退出；重复调用等待同一个释放任务。</summary>
    public ValueTask DisposeAsync()
    {
        lock (disposalLock)
            return new(disposal ??= DisposeCoreAsync());
    }

    private async Task DisposeCoreAsync()
    {
        try
        {
            await categoryBuildCancellation.CancelAsync().ConfigureAwait(false);
        }
        finally
        {
            try
            {
                if (Volatile.Read(ref exchangeCategoryTask) is { } runningTask)
                    await runningTask.ConfigureAwait(false);
            }
            finally
            {
                categoryBuildCancellation.Dispose();
            }
        }
    }

    private static FrozenDictionary<uint, IReadOnlyList<uint>> BuildContainerDropPools
    (
        Dictionary<uint, HashSet<uint>> containerDropPools,
        IReadOnlyDictionary<uint, Item> itemsByID,
        FrozenDictionary<uint, uint[]>  itemSetItemIDs
    )
    {
        var result = new Dictionary<uint, IReadOnlyList<uint>>(containerDropPools.Count);
        foreach (var (containerItemID, rawPool) in containerDropPools)
        {
            if (containerItemID == 0 ||
                !itemsByID.ContainsKey(containerItemID) ||
                itemSetItemIDs.ContainsKey(containerItemID))
            {
                continue;
            }

            List<uint>? validItems = null;
            foreach (var dropItemID in rawPool)
            {
                if (dropItemID != 0 && dropItemID != containerItemID && itemsByID.ContainsKey(dropItemID))
                {
                    (validItems ??= []).Add(dropItemID);
                }
            }

            if (validItems is not { Count: > 0 })
            {
                continue;
            }

            validItems.Sort();
            result[containerItemID] = Array.AsReadOnly(validItems.ToArray());
        }

        return result.ToFrozenDictionary();
    }

    private static FrozenDictionary<uint, IReadOnlyList<uint>> BuildTooltipContainerDropPools
    (
        Dictionary<uint, HashSet<uint>> containerDropPools,
        IReadOnlyDictionary<uint, Item> itemsByID
    )
    {
        var result = new Dictionary<uint, IReadOnlyList<uint>>();
        foreach (var (containerItemID, rawPool) in containerDropPools)
        {
            if (containerItemID == 0 || !itemsByID.ContainsKey(containerItemID))
            {
                continue;
            }

            List<uint>? unlockables = null;
            foreach (var dropItemID in rawPool)
            {
                if (itemsByID.TryGetValue(dropItemID, out var dropItem) &&
                    CollectibleItemActions.IsItemUnlockable(dropItem))
                {
                    (unlockables ??= []).Add(dropItemID);
                }
            }

            if (unlockables is not { Count: > 0 })
            {
                continue;
            }

            unlockables.Sort();
            result[containerItemID] = Array.AsReadOnly(unlockables.ToArray());
        }

        return result.ToFrozenDictionary();
    }

    private static JsonDocument ReadDocument(string resourceName)
    {
        using var stream = EmbeddedData.Open(resourceName);
        return JsonDocument.Parse(stream);
    }

    private static (uint[] ItemIDs, uint[] QuestIDs, uint[] PlaceNameIDs, uint[] WeatherIDs) GetSourceTextIDs
    (
        WikiItemData                    wikiItems,
        JsonDocument                    fishingDocument,
        IReadOnlyDictionary<uint, Item> itemsByID,
        PreparedSourceText              preparedText,
        IReadOnlyList<WKSCosmoToolClass> toolClasses,
        IReadOnlyList<PvPSeries>         pvpSeries,
        IReadOnlyList<RelicItem>         relicStages,
        CancellationToken               cancellationToken
    )
    {
        var itemIDs = new HashSet<uint>();
        try
        {
            var containerRows = ReadContainerSourceRows();
            preparedText.ContainerSourceRows = containerRows;
            foreach (var row in containerRows)
                itemIDs.Add(row.SourceItemID);
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException or InvalidOperationException)
        {
        }

        preparedText.ItemSetItemIDs = LuminaGetter.Get<MirageStoreSetItem>()
            .Where(set =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                return itemsByID.ContainsKey(set.RowId);
            })
            .ToFrozenDictionary(
                set => set.RowId,
                set => ItemSetCatalog.GetItemSlots(set.RowId).Where(itemID => itemID != 0).ToArray());
        foreach (var memberItemIDs in preparedText.ItemSetItemIDs.Values)
        {
            cancellationToken.ThrowIfCancellationRequested();
            foreach (var itemID in memberItemIDs)
                itemIDs.Add(itemID);
        }
        itemIDs.UnionWith(BlindBoxCatalog.SupplementalDropPools.Keys);
        itemIDs.UnionWith(PVPSeason21PortraitItemIDs);
        itemIDs.UnionWith(EternalBondWristletIDs.Select(GetEternalBondPlanItemID));
        itemIDs.Add(31);
        foreach (var toolClass in toolClasses)
        {
            cancellationToken.ThrowIfCancellationRequested();
            foreach (var stage in toolClass.Stages)
                itemIDs.Add(stage.Item.RowId);
        }
        foreach (var series in pvpSeries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            foreach (var rewards in series.LevelRewards)
                foreach (var item in rewards.LevelRewardItem)
                    itemIDs.Add(item.RowId);
        }
        foreach (var stage in relicStages)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (stage.RowId is >= 2 and <= 7 && LuminaGetter.TryGetRow<RelicItem>(stage.RowId - 1, out var previous))
                itemIDs.UnionWith(GetRelicItemIDs(previous));
        }

        var questIDs = new HashSet<uint>();
        foreach (var source in wikiItems.Sources)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var questID = source.SourceID;
            if (source.Category == (int)CollectionSourceCategory.Quest && questID != 0)
                questIDs.Add(questID);
            if (source.RequiredQuestIDs is { } requiredQuests)
                questIDs.UnionWith(requiredQuests);
        }

        var placeNameIDs = fishingDocument.RootElement.GetProperty("spots").EnumerateArray()
            .Select(spot => spot.GetProperty("p").GetUInt32()).Distinct().ToArray();
        var weatherIDs = new HashSet<uint>();
        foreach (var item in fishingDocument.RootElement.GetProperty("items").EnumerateArray())
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (item.TryGetProperty("w", out var weather))
                foreach (var row in weather.EnumerateArray())
                    weatherIDs.Add(row.GetUInt32());
            if (item.TryGetProperty("v", out var previousWeather))
                foreach (var row in previousWeather.EnumerateArray())
                    weatherIDs.Add(row.GetUInt32());
        }

        return (itemIDs.ToArray(), questIDs.ToArray(), placeNameIDs, weatherIDs.ToArray());
    }

    private sealed class PreparedSourceText
    {
        public GameItemSnapshot? ItemSnapshot { get; init; }

        public List<Action> SourceBuilds { get; } = [];

        public Dictionary<(uint AddonTextID, uint AcquisitionID, uint LocationID), CapturedSourceText> TripleTriadText { get; } = [];

        public Dictionary<uint, CapturedSourceText> QuestText { get; } = [];

        public Dictionary<uint, CapturedSourceText> NPCText { get; } = [];

        public Dictionary<uint, CapturedSourceText> DutyText { get; } = [];

        public Dictionary<uint, CapturedSourceText> PlaceText { get; } = [];

        public Dictionary<uint, CapturedSourceText> WeatherText { get; } = [];

        public IReadOnlyList<(uint ItemID, uint SourceItemID, uint SourceType)>? ContainerSourceRows { get; set; }

        public FrozenDictionary<uint, uint[]> ItemSetItemIDs { get; set; } = FrozenDictionary<uint, uint[]>.Empty;

        public Dictionary<uint, string> ItemNames { get; } = [];

        public Dictionary<uint, string> QuestNames { get; } = [];

        public Dictionary<uint, string> PlaceNames { get; } = [];

        public Dictionary<uint, string> WeatherNames { get; } = [];

        public Dictionary<uint, HashSet<CollectionSource>> TripleTriadSources { get; } = [];

        public Dictionary<uint, HashSet<CollectionSource>> SupplementalSources { get; } = [];

        public void BuildSources(CancellationToken cancellationToken)
        {
            foreach (var (id, value) in QuestText)
            {
                cancellationToken.ThrowIfCancellationRequested();
                QuestNames[id] = value.Text;
            }
            foreach (var (id, value) in PlaceText)
            {
                cancellationToken.ThrowIfCancellationRequested();
                PlaceNames[id] = value.Text;
            }
            foreach (var (id, value) in WeatherText)
            {
                cancellationToken.ThrowIfCancellationRequested();
                WeatherNames[id] = value.Text;
            }
            foreach (var build in SourceBuilds)
            {
                cancellationToken.ThrowIfCancellationRequested();
                build();
            }
            SourceBuilds.Clear();
        }
    }

    private sealed class CapturedSourceText(ReadOnlySeString value)
    {
        private string? text;

        public CapturedSourceText(string text) : this(default(ReadOnlySeString)) => this.text = text;

        public string Text => text ??= value.ToString();
    }

    private static void BuildSource(PreparedSourceText? preparedText, Action build)
    {
        if (preparedText is null)
            build();
        else
            preparedText.SourceBuilds.Add(build);
    }

    private static void AddCaptures<T>(List<Action> captures, IReadOnlyList<T> rows, Action<T> capture)
    {
        foreach (var row in rows)
            captures.Add(() => capture(row));
    }

    private static CapturedSourceText CaptureQuestName(Quest quest, PreparedSourceText? preparedText)
    {
        if (preparedText is not null && preparedText.QuestText.TryGetValue(quest.RowId, out var name))
            return name;
        name = new(quest.Name);
        preparedText?.QuestText.Add(quest.RowId, name);
        return name;
    }

    private static CapturedSourceText CaptureNPCName(ENpcResident npc, PreparedSourceText? preparedText)
    {
        if (preparedText is not null && preparedText.NPCText.TryGetValue(npc.RowId, out var name))
            return name;
        name = new(npc.Singular);
        preparedText?.NPCText.Add(npc.RowId, name);
        return name;
    }

    private static CapturedSourceText CaptureItemName(Item item, PreparedSourceText? preparedText) =>
        preparedText?.ItemSnapshot is { } snapshot && item.RowId != 0
            ? new(snapshot.GetName(item))
            : new(item.Name);
}
