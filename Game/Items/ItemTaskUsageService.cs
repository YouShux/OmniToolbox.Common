using System.Collections.Frozen;
using System.IO;
using System.Text.RegularExpressions;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using Lumina.Excel.Sheets;
using OmenTools.Extensions;
using OmenTools.Info.Game.Enums;
using OmenTools.Interop.Game.Lumina;
using OmniToolbox.Data;

namespace OmniToolbox.Items;

public enum ItemTaskUsageKind : byte
{
    GrandCompanySupply,
    Leve,
    ClassQuest,
    TribalDelivery,
    CustomDelivery,
    IshgardRestoration,
    Collectable,
    CompanyCraft,
    OtherQuest,
    MainScenarioQuest,
    ChroniclesQuest,
    SideQuest
}

[Flags]
public enum ItemTaskUsageKindMask : ushort
{
    None               = 0,
    GrandCompanySupply = 1 << ItemTaskUsageKind.GrandCompanySupply,
    Leve               = 1 << ItemTaskUsageKind.Leve,
    ClassQuest         = 1 << ItemTaskUsageKind.ClassQuest,
    TribalDelivery     = 1 << ItemTaskUsageKind.TribalDelivery,
    CustomDelivery     = 1 << ItemTaskUsageKind.CustomDelivery,
    IshgardRestoration = 1 << ItemTaskUsageKind.IshgardRestoration,
    Collectable        = 1 << ItemTaskUsageKind.Collectable,
    CompanyCraft       = 1 << ItemTaskUsageKind.CompanyCraft,
    OtherQuest         = 1 << ItemTaskUsageKind.OtherQuest,
    MainScenarioQuest  = 1 << ItemTaskUsageKind.MainScenarioQuest,
    ChroniclesQuest    = 1 << ItemTaskUsageKind.ChroniclesQuest,
    SideQuest          = 1 << ItemTaskUsageKind.SideQuest,
    All                = GrandCompanySupply |
                         Leve |
                         ClassQuest |
                         TribalDelivery |
                         CustomDelivery |
                         IshgardRestoration |
                         Collectable |
                         CompanyCraft |
                         OtherQuest |
                         MainScenarioQuest |
                         ChroniclesQuest |
                         SideQuest
}

public static class ItemTaskUsageKindExtensions
{
    public static ItemTaskUsageKindMask ToMask(this ItemTaskUsageKind kind) =>
        (ItemTaskUsageKindMask)(1 << (int)kind);

    public static bool Includes
    (
        this ItemTaskUsageKindMask mask,
        ItemTaskUsageKind          kind
    ) => (mask & kind.ToMask()) != 0;
}

public enum ItemTaskUsageStatus : byte
{
    TodaySupply,
    InProgress,
    Available,
    Repeatable,
    Completed
}

public readonly record struct ItemTaskUsage
(
    ItemTaskUsageKind Kind,
    uint              SourceID,
    string            Name,
    string            JobOrCategory,
    uint              JobIconID,
    uint              CategoryIconID,
    ushort            Level,
    int               Quantity,
    byte              TurnInRounds,
    bool              RequiresHQ,
    ushort            MinCollectability,
    string            Detail,
    uint              RelatedQuestID,
    uint              RelatedLeveID,
    uint              RelatedClassJobID,
    bool              IsRepeatable = false,
    bool              IsLargeScale = false
);

/// <summary>
/// 物品任务与交付用途索引服务：合并 TreeTools 预构建任务表（quest-turnins.bin）与运行时本地 EXD 强类型交付表/自动兜底扫描，
/// 并实时结合客户端状态判定今日筹备、进行中、未完成、可重复与已完成。
/// </summary>
public static unsafe partial class ItemTaskUsageService
{
    private static readonly object Sync = new();
    private static FrozenDictionary<uint, ItemTaskUsage[]>? usagesByItem;

    public static IReadOnlyList<ItemTaskUsage> GetUsages(uint itemID)
    {
        if (itemID == 0)
            return Array.Empty<ItemTaskUsage>();

        EnsureBuilt();
        return usagesByItem!.TryGetValue(itemID, out var list) ? list : Array.Empty<ItemTaskUsage>();
    }

    public static ItemTaskUsageStatus GetLiveStatus
    (
        uint                 itemID,
        in ItemTaskUsage     usage
    )
    {
        if (usage.Kind == ItemTaskUsageKind.GrandCompanySupply)
        {
            return IsTodayGrandCompanySupply(itemID, usage.RelatedClassJobID)
                ? ItemTaskUsageStatus.TodaySupply
                : ItemTaskUsageStatus.Repeatable;
        }

        if (usage.Kind == ItemTaskUsageKind.Leve && usage.RelatedLeveID is > 0 and <= ushort.MaxValue)
        {
            var questManager = DalamudServices.ClientState.IsLoggedIn ? QuestManager.Instance() : null;
            if (questManager != null)
            {
                var leveID = (ushort)usage.RelatedLeveID;
                if (questManager->GetLeveQuestById(leveID) != null)
                    return ItemTaskUsageStatus.InProgress;

                if (questManager->IsLevequestComplete(leveID))
                    return ItemTaskUsageStatus.Completed;
            }

            return ItemTaskUsageStatus.Repeatable;
        }

        if (usage.Kind is ItemTaskUsageKind.MainScenarioQuest or
            ItemTaskUsageKind.ChroniclesQuest or
            ItemTaskUsageKind.SideQuest or
            ItemTaskUsageKind.TribalDelivery or
            ItemTaskUsageKind.ClassQuest or
            ItemTaskUsageKind.OtherQuest &&
            usage.RelatedQuestID != 0)
        {
            var questManager = QuestManager.Instance();
            if (questManager != null && questManager->IsQuestAccepted(usage.RelatedQuestID))
                return ItemTaskUsageStatus.InProgress;

            if (usage.IsRepeatable)
                return ItemTaskUsageStatus.Repeatable;

            if (QuestManager.IsQuestComplete(usage.RelatedQuestID))
                return ItemTaskUsageStatus.Completed;

            return ItemTaskUsageStatus.Available;
        }

        return ItemTaskUsageStatus.Repeatable;
    }

    public static int GetDisplayPriority
    (
        in ItemTaskUsage    usage,
        ItemTaskUsageStatus status
    )
    {
        var statusRank = status switch
        {
            ItemTaskUsageStatus.TodaySupply => 0,
            ItemTaskUsageStatus.InProgress  => 1,
            ItemTaskUsageStatus.Available   => 2,
            ItemTaskUsageStatus.Repeatable  => 3,
            ItemTaskUsageStatus.Completed   => 4,
            _                               => 5
        };

        var kindRank = usage.Kind switch
        {
            ItemTaskUsageKind.GrandCompanySupply => 0,
            ItemTaskUsageKind.MainScenarioQuest  => 1,
            ItemTaskUsageKind.ClassQuest         => 2,
            ItemTaskUsageKind.Leve               => 3,
            ItemTaskUsageKind.CustomDelivery     => 4,
            ItemTaskUsageKind.TribalDelivery     => 5,
            ItemTaskUsageKind.ChroniclesQuest    => 6,
            ItemTaskUsageKind.SideQuest          => 7,
            ItemTaskUsageKind.OtherQuest         => 8,
            ItemTaskUsageKind.IshgardRestoration => 9,
            ItemTaskUsageKind.Collectable        => 10,
            ItemTaskUsageKind.CompanyCraft       => 11,
            _                                    => 12
        };

        return statusRank * 20 + kindRank;
    }

    public static bool IsTodayGrandCompanySupply
    (
        uint itemID,
        uint classJobID = 0
    )
    {
        if (itemID == 0)
            return false;

        var agent = AgentGrandCompanySupply.Instance();
        if (agent == null || agent->SupplyProvisioningData == null)
            return false;

        var data = agent->SupplyProvisioningData;
        var supply = data->SupplyData;
        for (var index = 0; index < supply.Length; index++)
        {
            if (supply[index].ItemId != itemID)
                continue;

            var slotClassJobID = 8u + (uint)index;
            if (classJobID == 0 || classJobID == slotClassJobID)
                return true;
        }

        var provisioning = data->ProvisioningData;
        for (var index = 0; index < provisioning.Length; index++)
        {
            if (provisioning[index].ItemId != itemID)
                continue;

            var slotClassJobID = 16u + (uint)index;
            if (classJobID == 0 || classJobID == slotClassJobID)
                return true;
        }

        return false;
    }

    public static uint GetCategoryIconID(ItemTaskUsageKind kind) => kind switch
    {
        ItemTaskUsageKind.MainScenarioQuest  => ICON_MAIN_SCENARIO,
        ItemTaskUsageKind.ChroniclesQuest    => ICON_CHRONICLES,
        ItemTaskUsageKind.SideQuest          => ICON_SIDE_QUEST,
        ItemTaskUsageKind.TribalDelivery     => ICON_TRIBAL,
        ItemTaskUsageKind.ClassQuest         => ICON_CLASS_QUEST,
        ItemTaskUsageKind.OtherQuest         => ICON_OTHER_QUEST,
        ItemTaskUsageKind.Leve               => ICON_LEVE,
        ItemTaskUsageKind.GrandCompanySupply => ICON_GC_SUPPLY,
        ItemTaskUsageKind.CustomDelivery     => ICON_CUSTOM_DELIVERY,
        ItemTaskUsageKind.IshgardRestoration => ICON_ISHGARD,
        ItemTaskUsageKind.Collectable        => ICON_COLLECTABLE,
        ItemTaskUsageKind.CompanyCraft       => ICON_COMPANY_CRAFT,
        _                                    => ICON_OTHER_QUEST
    };

    private static void EnsureBuilt()
    {
        if (usagesByItem is not null)
            return;

        lock (Sync)
        {
            if (usagesByItem is not null)
                return;

            var map = new Dictionary<uint, List<ItemTaskUsage>>(4096);
            var dedup = new HashSet<(uint ItemID, ItemTaskUsageKind Kind, uint SourceID, uint ClassJobID)>();

            CollectCraftLeves(map, dedup);
            CollectGrandCompanySupply(map, dedup);
            CollectCraftWorksDeliveries(map, dedup);
            CollectTribalDeliveries(map, dedup);
            CollectCustomDeliveries(map, dedup);
            CollectIshgardRestoration(map, dedup);
            CollectCollectables(map, dedup);
            CollectCompanyCrafts(map, dedup);
            CollectRelicAndDailyDeliveries(map, dedup);
            CollectQuestsPrebuiltAndLiveExd(map, dedup);

            var frozen = new Dictionary<uint, ItemTaskUsage[]>(map.Count);
            foreach (var (itemID, list) in map)
            {
                list.Sort(static (a, b) =>
                {
                    var kindCompare = a.Kind.CompareTo(b.Kind);
                    if (kindCompare != 0) return kindCompare;
                    var levelCompare = a.Level.CompareTo(b.Level);
                    if (levelCompare != 0) return levelCompare;
                    return string.Compare(a.Name, b.Name, StringComparison.Ordinal);
                });
                frozen.Add(itemID, list.ToArray());
            }

            usagesByItem = frozen.ToFrozenDictionary();
        }
    }

    private static void AddUsage
    (
        Dictionary<uint, List<ItemTaskUsage>>                                   map,
        HashSet<(uint ItemID, ItemTaskUsageKind Kind, uint SourceID, uint Job)> dedup,
        uint                                                                    itemID,
        in ItemTaskUsage                                                        usage
    )
    {
        if (itemID == 0 || !dedup.Add((itemID, usage.Kind, usage.SourceID, usage.RelatedClassJobID)))
            return;

        if (!map.TryGetValue(itemID, out var list))
        {
            list = [];
            map.Add(itemID, list);
        }

        list.Add(usage);
    }

    private static void CollectCraftLeves
    (
        Dictionary<uint, List<ItemTaskUsage>>                                   map,
        HashSet<(uint ItemID, ItemTaskUsageKind Kind, uint SourceID, uint Job)> dedup
    )
    {
        if (!LuminaGetter.TryGet<CraftLeve>(out var sheet))
            return;

        var totalsByItem = new Dictionary<uint, int>(4);
        foreach (var row in sheet)
        {
            if (!row.Leve.IsValid)
                continue;

            var leve = row.Leve.Value;
            var name = leve.Name.ExtractText().Trim();
            if (name.Length == 0)
                continue;

            var (jobID, jobName, jobIcon) = ResolveJobFromCategory(leve.ClassJobCategory.ValueNullable);
            var place = leve.PlaceNameIssued.ValueNullable?.Name.ExtractText().Trim() ?? string.Empty;
            var rounds = (byte)Math.Clamp(row.Repeats + 1, 1, 9);
            var isLargeScale = leve.AllowanceCost > 1;
            var count = Math.Min(row.Item.Count, row.ItemCount.Count);

            totalsByItem.Clear();
            for (var index = 0; index < count; index++)
            {
                var itemID = row.Item[index].RowId;
                var qty = row.ItemCount[index];
                if (itemID == 0 || qty == 0)
                    continue;

                totalsByItem[itemID] = totalsByItem.GetValueOrDefault(itemID) + qty;
            }

            foreach (var (itemID, totalQty) in totalsByItem)
            {
                AddUsage(map, dedup, itemID, new(
                    ItemTaskUsageKind.Leve,
                    leve.RowId,
                    name,
                    jobName,
                    jobIcon,
                    ICON_LEVE,
                    leve.ClassJobLevel,
                    totalQty,
                    rounds,
                    false,
                    0,
                    place,
                    0,
                    leve.RowId,
                    jobID,
                    IsLargeScale: isLargeScale));
            }
        }
    }

    private static void CollectGrandCompanySupply
    (
        Dictionary<uint, List<ItemTaskUsage>>                                   map,
        HashSet<(uint ItemID, ItemTaskUsageKind Kind, uint SourceID, uint Job)> dedup
    )
    {
        if (!LuminaGetter.TryGet<GCSupplyDuty>(out var sheet))
            return;

        // EXD 实测（GCSupplyDuty Row 10/50/100 交叉验证）：
        // SupplyData[0..7] 顺序为 CRP(8), CUL(15), ALC(14), ARM(10), LTW(12), GSM(11), WVR(13), BSM(9)；
        // SupplyData[8..10] 顺序为 MIN(16), BTN(17), FSH(18)。
        ReadOnlySpan<uint> slotToClassJob = [8u, 15u, 14u, 10u, 12u, 11u, 13u, 9u, 16u, 17u, 18u];

        foreach (var row in sheet)
        {
            if (row.RowId == 0)
                continue;

            var level = (ushort)Math.Min(row.RowId, ushort.MaxValue);
            for (var jobIndex = 0; jobIndex < row.SupplyData.Count && jobIndex < slotToClassJob.Length; jobIndex++)
            {
                var classJobID = slotToClassJob[jobIndex];
                var (jobName, jobIcon) = ResolveClassJob(classJobID);
                var data = row.SupplyData[jobIndex];
                var count = Math.Min(data.Item.Count, data.ItemCount.Count);
                for (var slot = 0; slot < count; slot++)
                {
                    var itemID = data.Item[slot].RowId;
                    var qty = data.ItemCount[slot];
                    if (itemID == 0 || qty == 0)
                        continue;

                    AddUsage(map, dedup, itemID, new(
                        ItemTaskUsageKind.GrandCompanySupply,
                        row.RowId,
                        jobName,
                        jobName,
                        jobIcon,
                        ICON_GC_SUPPLY,
                        level,
                        qty,
                        0,
                        false,
                        0,
                        string.Empty,
                        0,
                        0,
                        classJobID));
                }
            }
        }
    }

    private static void CollectCraftWorksDeliveries
    (
        Dictionary<uint, List<ItemTaskUsage>>                                   map,
        HashSet<(uint ItemID, ItemTaskUsageKind Kind, uint SourceID, uint Job)> dedup
    )
    {
        // 5.0 中庸工艺馆
        var crystariumTitle = GetJournalCategoryName(90);
        if (LuminaGetter.TryGet<HugeCraftworksNpc>(out var hugeSheet))
        {
            foreach (var row in hugeSheet)
            {
                var npcName = row.EventNpc.ValueNullable?.Singular.ExtractText().Trim() ?? string.Empty;
                var (jobID, jobName, jobIcon) = ResolveJobFromCategory(row.ClassJobCategory.ValueNullable);
                for (var index = 0; index < row.HugeCraftworksTurnInParam.Count; index++)
                {
                    var param = row.HugeCraftworksTurnInParam[index];
                    var itemID = param.RequestedItem.RowId;
                    if (itemID == 0)
                        continue;

                    AddUsage(map, dedup, itemID, new(
                        ItemTaskUsageKind.ClassQuest,
                        10_000_000u + row.RowId * 16u + (uint)index,
                        crystariumTitle,
                        jobName,
                        jobIcon,
                        ICON_CLASS_QUEST,
                        70,
                        param.RequestedQuantity,
                        0,
                        false,
                        0,
                        npcName,
                        0,
                        0,
                        jobID));
                }
            }
        }

        // 6.0 萨雷安魔法大学
        var studiumTitle = GetJournalCategoryName(91);
        if (LuminaGetter.TryGet<SharlayanCraftWorksSupply>(out var sharlayanSheet))
        {
            LuminaGetter.TryGet<SharlayanCraftWorks>(out var sharlayanMeta);
            foreach (var row in sharlayanSheet)
            {
                var (npcName, jobID, jobName, jobIcon) = ResolveCraftWorksMeta(sharlayanMeta, row.RowId);
                for (var index = 0; index < row.Item.Count; index++)
                {
                    var entry = row.Item[index];
                    var itemID = entry.ItemId.RowId;
                    if (itemID == 0)
                        continue;

                    AddUsage(map, dedup, itemID, new(
                        ItemTaskUsageKind.ClassQuest,
                        20_000_000u + row.RowId * 16u + (uint)index,
                        studiumTitle,
                        jobName,
                        jobIcon,
                        ICON_CLASS_QUEST,
                        entry.Level,
                        0,
                        0,
                        false,
                        entry.CollectabilityMid,
                        npcName,
                        0,
                        0,
                        jobID));
                }
            }
        }

        // 7.0 珠串万货街（瓦丘梅基梅基）
        var wachumeqimeqiTitle = GetJournalCategoryName(92);
        if (LuminaGetter.TryGet<BankaCraftWorksSupply>(out var bankaSheet))
        {
            LuminaGetter.TryGet<BankaCraftWorks>(out var bankaMeta);
            foreach (var row in bankaSheet)
            {
                var (npcName, jobID, jobName, jobIcon) = ResolveBankaCraftWorksMeta(bankaMeta, row.RowId);
                for (var index = 0; index < row.Item.Count; index++)
                {
                    var entry = row.Item[index];
                    var itemID = entry.ItemId.RowId;
                    if (itemID == 0)
                        continue;

                    var minCollect = entry.Collectability.ValueNullable?.CollectabilityLow ?? 0;
                    AddUsage(map, dedup, itemID, new(
                        ItemTaskUsageKind.ClassQuest,
                        30_000_000u + row.RowId * 16u + (uint)index,
                        wachumeqimeqiTitle,
                        jobName,
                        jobIcon,
                        ICON_CLASS_QUEST,
                        entry.Level,
                        0,
                        0,
                        false,
                        minCollect,
                        npcName,
                        0,
                        0,
                        jobID));
                }
            }
        }
    }

    private static (string NPCName, uint JobID, string JobName, uint JobIcon) ResolveCraftWorksMeta
    (
        Lumina.Excel.ExcelSheet<SharlayanCraftWorks>? metaSheet,
        uint                                          rowID
    )
    {
        if (metaSheet is null || !metaSheet.TryGetRow(rowID, out var meta))
            return (string.Empty, 0, string.Empty, 0);

        return ResolveCraftWorksNPCAndCategory(meta.Questgiver.RowId, meta.Unknown2);
    }

    private static (string NPCName, uint JobID, string JobName, uint JobIcon) ResolveBankaCraftWorksMeta
    (
        Lumina.Excel.ExcelSheet<BankaCraftWorks>? metaSheet,
        uint                                      rowID
    )
    {
        if (metaSheet is null || !metaSheet.TryGetRow(rowID, out var meta))
            return (string.Empty, 0, string.Empty, 0);

        return ResolveCraftWorksNPCAndCategory(meta.Questgiver.RowId, meta.Unknown2);
    }

    private static (string NPCName, uint JobID, string JobName, uint JobIcon) ResolveCraftWorksNPCAndCategory
    (
        uint npcID,
        uint classJobCategoryID
    )
    {
        var npcName = npcID != 0 && LuminaGetter.TryGetRow<ENpcResident>(npcID, out var npc)
            ? npc.Singular.ExtractText().Trim()
            : string.Empty;
        var (jobID, jobName, jobIcon) = classJobCategoryID != 0 &&
            LuminaGetter.TryGetRow<ClassJobCategory>(classJobCategoryID, out var category)
                ? ResolveJobFromCategory(category)
                : (0u, string.Empty, 0u);
        return (npcName, jobID, jobName, jobIcon);
    }

    private static void CollectTribalDeliveries
    (
        Dictionary<uint, List<ItemTaskUsage>>                                   map,
        HashSet<(uint ItemID, ItemTaskUsageKind Kind, uint SourceID, uint Job)> dedup
    )
    {
        if (!LuminaGetter.TryGet<Quest>(out var questSheet) ||
            !LuminaGetter.TryGetSub<QuestClassJobSupply>(out var supplySheet))
            return;

        var questBySupplyID = new Dictionary<uint, Quest>();
        foreach (var quest in questSheet)
        {
            var supplyID = quest.QuestClassJobSupply.RowId;
            if (supplyID != 0 && !quest.Name.IsEmpty)
                questBySupplyID.TryAdd(supplyID, quest);
        }

        foreach (var collection in supplySheet)
        {
            questBySupplyID.TryGetValue(collection.RowId, out var quest);
            var questName = quest.RowId != 0 ? StripQuestPrefix(quest.Name.ExtractText()) : string.Empty;
            var questLevel = quest.RowId != 0 && quest.ClassJobLevel.Count > 0 ? quest.ClassJobLevel[0] : (ushort)0;
            var kind = quest.RowId != 0 ? ResolveQuestUsageKind(quest) : ItemTaskUsageKind.TribalDelivery;
            var catIcon = quest.RowId != 0 ? ResolveQuestCategoryIcon(quest, kind) : ICON_TRIBAL;
            var isRepeatable = quest.RowId == 0 || quest.IsRepeatable;

            foreach (var subrow in collection)
            {
                var itemID = subrow.Item.RowId;
                if (itemID == 0)
                    continue;

                var npcName = subrow.ENpcResident.ValueNullable?.Singular.ExtractText().Trim() ?? string.Empty;
                var (jobID, jobName, jobIcon) = ResolveJobFromCategory(subrow.ClassJobCategory.ValueNullable);
                var displayName = questName.Length > 0 ? questName : npcName;
                if (displayName.Length == 0)
                    continue;

                AddUsage(map, dedup, itemID, new(
                    kind,
                    quest.RowId != 0 ? quest.RowId : collection.RowId,
                    displayName,
                    jobName,
                    jobIcon,
                    catIcon,
                    questLevel,
                    subrow.AmountRequired,
                    0,
                    subrow.ItemHQ,
                    0,
                    npcName,
                    quest.RowId,
                    0,
                    jobID,
                    isRepeatable));
            }
        }
    }

    private static void CollectCustomDeliveries
    (
        Dictionary<uint, List<ItemTaskUsage>>                                   map,
        HashSet<(uint ItemID, ItemTaskUsageKind Kind, uint SourceID, uint Job)> dedup
    )
    {
        if (!LuminaGetter.TryGet<SatisfactionNpc>(out var npcSheet))
            return;

        foreach (var npc in npcSheet)
        {
            var npcName = npc.Npc.ValueNullable?.Singular.ExtractText().Trim() ?? string.Empty;
            if (npcName.Length == 0)
                continue;

            var unlockQuestID = npc.QuestRequired.RowId;
            var level = npc.LevelUnlock;

            var dohName = GetClassJobCategoryName(33);
            var minBtnName = GetClassJobCategoryName(154);
            var (fshName, fshIcon) = ResolveClassJob(18);

            // SatisfactionNpcParams.Item 为信赖度升级赠送的魔晶石奖励而非提交物，仅读取 SupplyIndex 指向的 SatisfactionSupply。
            for (var paramIndex = 0; paramIndex < npc.SatisfactionNpcParams.Count; paramIndex++)
            {
                var param = npc.SatisfactionNpcParams[paramIndex];
                if (param.SupplyIndex <= 0 ||
                    !LuminaGetter.TryGetSubRowAll<SatisfactionSupply>((uint)param.SupplyIndex, out var supplies))
                    continue;

                foreach (var supply in supplies)
                {
                    var itemID = supply.Item.RowId;
                    if (itemID == 0)
                        continue;

                    var isFishing = supply.Slot == 3 || supply.FishingSpotId != 0 || supply.SpearFishingSpotId != 0;
                    var jobID = isFishing ? 18u : 0u;
                    var jobName = isFishing
                        ? fshName
                        : supply.Slot == 2 ? minBtnName : dohName;
                    var jobIcon = isFishing ? fshIcon : 0u;

                    AddUsage(map, dedup, itemID, new(
                        ItemTaskUsageKind.CustomDelivery,
                        npc.RowId,
                        npcName,
                        jobName,
                        jobIcon,
                        ICON_CUSTOM_DELIVERY,
                        level,
                        0,
                        0,
                        false,
                        supply.CollectabilityLow,
                        string.Empty,
                        unlockQuestID,
                        0,
                        jobID));
                }
            }
        }
    }

    private static void CollectIshgardRestoration
    (
        Dictionary<uint, List<ItemTaskUsage>>                                   map,
        HashSet<(uint ItemID, ItemTaskUsageKind Kind, uint SourceID, uint Job)> dedup
    )
    {
        if (LuminaGetter.TryGet<HWDCrafterSupply>(out var crafterSheet))
        {
            foreach (var row in crafterSheet)
            {
                if (row.RowId is < 1 or > 8)
                    continue;

                var classJobID = row.RowId + 7u;
                var (jobName, jobIcon) = ResolveClassJob(classJobID);
                for (var index = 0; index < row.HWDCrafterSupplyParams.Count; index++)
                {
                    var param = row.HWDCrafterSupplyParams[index];
                    var itemID = param.ItemTradeIn.RowId;
                    if (itemID == 0)
                        continue;

                    var termName = param.TermName.ValueNullable?.Name.ExtractText().Trim() ?? string.Empty;
                    AddUsage(map, dedup, itemID, new(
                        ItemTaskUsageKind.IshgardRestoration,
                        row.RowId * 64u + (uint)index,
                        termName.Length > 0 ? termName : jobName,
                        jobName,
                        jobIcon,
                        ICON_ISHGARD,
                        param.Level,
                        0,
                        0,
                        false,
                        param.BaseCollectableRating,
                        string.Empty,
                        0,
                        0,
                        classJobID));
                }
            }
        }

        if (LuminaGetter.TryGet<HWDGathererInspection>(out var gathererSheet))
        {
            var minBtnName = GetClassJobCategoryName(154);
            var (fshName, fshIcon) = ResolveClassJob(18);
            foreach (var row in gathererSheet)
            {
                for (var index = 0; index < row.HWDGathererInspectionData.Count; index++)
                {
                    var data = row.HWDGathererInspectionData[index];
                    // RequiredItem 指向 GatheringItem，FishParameter 指向 FishParameter，须解引用到实际 Item RowId。
                    uint itemID = 0;
                    ushort gatherLevel = 0;
                    uint jobID = 0;
                    var jobName = string.Empty;
                    uint jobIcon = 0;

                    if (data.RequiredItem.ValueNullable is { } gatherRow && gatherRow.Item.RowId != 0)
                    {
                        itemID = gatherRow.Item.RowId;
                        gatherLevel = gatherRow.GatheringItemLevel.ValueNullable?.GatheringItemLevel ?? 0;
                        jobName = minBtnName;
                    }
                    else if (data.FishParameter.ValueNullable is { } fishRow && fishRow.Item.RowId != 0)
                    {
                        itemID = fishRow.Item.RowId;
                        gatherLevel = fishRow.GatheringItemLevel.ValueNullable?.GatheringItemLevel ?? 0;
                        jobID = 18;
                        jobName = fshName;
                        jobIcon = fshIcon;
                    }

                    if (itemID == 0)
                        continue;

                    var receivedName = data.ItemReceived.ValueNullable?.Name.ExtractText().Trim() ?? string.Empty;
                    var phaseName = data.Phase.ValueNullable?.Name.ExtractText().Trim() ?? string.Empty;
                    AddUsage(map, dedup, itemID, new(
                        ItemTaskUsageKind.IshgardRestoration,
                        10_000u + row.RowId * 128u + (uint)index,
                        receivedName,
                        jobName,
                        jobIcon,
                        ICON_ISHGARD,
                        gatherLevel,
                        data.AmountRequired,
                        0,
                        false,
                        0,
                        phaseName,
                        0,
                        0,
                        jobID));
                }
            }
        }
    }

    private static void CollectCollectables
    (
        Dictionary<uint, List<ItemTaskUsage>>                                   map,
        HashSet<(uint ItemID, ItemTaskUsageKind Kind, uint SourceID, uint Job)> dedup
    )
    {
        if (!LuminaGetter.TryGet<CollectablesShop>(out var shopSheet))
            return;

        foreach (var shop in shopSheet)
        {
            var rawShopName = shop.Name.ExtractText().Trim();
            // 跳过以 '●' 开头的废弃/内部收藏品商店（如 3866627 ●収集品回収）。
            if (rawShopName.StartsWith('●'))
                continue;

            // 3866626 主收藏品商店在国服等客户端中保留了未翻译日文内部名 "収集品納品"，不将其漏出到界面文本。
            var shopName = string.Equals(rawShopName, "収集品納品", StringComparison.Ordinal)
                ? string.Empty
                : rawShopName;

            for (var tabIndex = 0; tabIndex < shop.ShopItems.Count; tabIndex++)
            {
                var subrowID = shop.ShopItems[tabIndex].RowId;
                if (subrowID == 0 || !LuminaGetter.TryGetSubRowAll<CollectablesShopItem>(subrowID, out var items))
                    continue;

                var classJobID = tabIndex < 11 ? 8u + (uint)tabIndex : 0u;
                var (jobName, jobIcon) = classJobID != 0 ? ResolveClassJob(classJobID) : (string.Empty, 0u);

                foreach (var entry in items)
                {
                    var itemID = entry.Item.RowId;
                    if (itemID == 0)
                        continue;

                    var groupName = entry.CollectablesShopItemGroup.ValueNullable?.Name.ExtractText().Trim() ?? string.Empty;
                    var displayName = groupName.Length > 0 ? groupName : shopName;
                    var minCollect = entry.CollectablesShopRefine.ValueNullable?.LowCollectability ?? 0;

                    AddUsage(map, dedup, itemID, new(
                        ItemTaskUsageKind.Collectable,
                        subrowID,
                        displayName,
                        jobName,
                        jobIcon,
                        ICON_COLLECTABLE,
                        entry.LevelMin,
                        0,
                        0,
                        false,
                        minCollect,
                        shopName.Length > 0 && !string.Equals(shopName, displayName, StringComparison.Ordinal)
                            ? shopName
                            : string.Empty,
                        entry.RequiredQuest.RowId,
                        0,
                        classJobID));
                }
            }
        }
    }

    private static void CollectCompanyCrafts
    (
        Dictionary<uint, List<ItemTaskUsage>>                                   map,
        HashSet<(uint ItemID, ItemTaskUsageKind Kind, uint SourceID, uint Job)> dedup
    )
    {
        if (!LuminaGetter.TryGet<CompanyCraftSequence>(out var seqSheet))
            return;

        var totalsByMaterial = new Dictionary<uint, int>(16);
        foreach (var seq in seqSheet)
        {
            var resultID = seq.ResultItem.RowId;
            if (resultID == 0 || !seq.ResultItem.IsValid)
                continue;

            var resultName = seq.ResultItem.Value.Name.ExtractText().Trim();
            if (resultName.Length == 0)
                continue;

            var craftTypeName = seq.CompanyCraftType.ValueNullable?.Name.ExtractText().Trim() ?? string.Empty;
            totalsByMaterial.Clear();

            for (var partIndex = 0; partIndex < seq.CompanyCraftPart.Count; partIndex++)
            {
                if (!seq.CompanyCraftPart[partIndex].IsValid)
                    continue;

                var part = seq.CompanyCraftPart[partIndex].Value;
                for (var procIndex = 0; procIndex < part.CompanyCraftProcess.Count; procIndex++)
                {
                    if (!part.CompanyCraftProcess[procIndex].IsValid)
                        continue;

                    var proc = part.CompanyCraftProcess[procIndex].Value;
                    var count = Math.Min(proc.SupplyItem.Count, Math.Min(proc.SetQuantity.Count, proc.SetsRequired.Count));
                    for (var idx = 0; idx < count; idx++)
                    {
                        var supplyRef = proc.SupplyItem[idx];
                        if (!supplyRef.IsValid)
                            continue;

                        var matID = supplyRef.Value.Item.RowId;
                        var amount = proc.SetQuantity[idx] * proc.SetsRequired[idx];
                        if (matID == 0 || amount <= 0)
                            continue;

                        totalsByMaterial[matID] = totalsByMaterial.GetValueOrDefault(matID) + amount;
                    }
                }
            }

            foreach (var (matID, totalQty) in totalsByMaterial)
            {
                AddUsage(map, dedup, matID, new(
                    ItemTaskUsageKind.CompanyCraft,
                    resultID,
                    resultName,
                    craftTypeName,
                    0,
                    ICON_COMPANY_CRAFT,
                    0,
                    totalQty,
                    0,
                    false,
                    0,
                    string.Empty,
                    0,
                    0,
                    0));
            }
        }
    }

    private static void CollectRelicAndDailyDeliveries
    (
        Dictionary<uint, List<ItemTaskUsage>>                                   map,
        HashSet<(uint ItemID, ItemTaskUsageKind Kind, uint SourceID, uint Job)> dedup
    )
    {
        if (LuminaGetter.TryGet<AnimaWeapon5TradeItem>(out var animaSheet))
        {
            var animaGenreName = GetJournalGenreName(89);
            foreach (var row in animaSheet)
            {
                var sandName = row.CrystalSand.ValueNullable?.Name.ExtractText().Trim() ?? string.Empty;
                var count = Math.Min(row.Item.Count, row.Quantity.Count);
                for (var index = 0; index < count; index++)
                {
                    var itemID = row.Item[index].RowId;
                    var qty = row.Quantity[index];
                    if (itemID == 0 || qty == 0)
                        continue;

                    var isHQ = index < row.IsHQ.Count && row.IsHQ[index];
                    AddUsage(map, dedup, itemID, new(
                        ItemTaskUsageKind.SideQuest,
                        40_000_000u + row.RowId,
                        sandName,
                        string.Empty,
                        0,
                        ICON_SIDE_QUEST,
                        60,
                        qty,
                        0,
                        isHQ,
                        0,
                        animaGenreName,
                        0,
                        0,
                        0));
                }
            }
        }
    }

    private static void CollectQuestsPrebuiltAndLiveExd
    (
        Dictionary<uint, List<ItemTaskUsage>>                                   map,
        HashSet<(uint ItemID, ItemTaskUsageKind Kind, uint SourceID, uint Job)> dedup
    )
    {
        if (!LuminaGetter.TryGet<Quest>(out var questSheet))
            return;

        // 1. 优先载入 TreeTools 预构建静态任务表（quest-turnins.msgpack），提供精确的数量/HQ（若有）
        var prebuiltPairs = new HashSet<(uint ItemID, uint QuestID)>();
        QuestTurnInData? prebuilt = null;
        try
        {
            prebuilt = EmbeddedData.GetQuestTurnIns();
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException or InvalidOperationException)
        {
            // 若预构建包异常，继续执行下方实时 EXD 兜底扫描保证不缺失数据。
        }

        if (prebuilt is not null)
        {
            for (var index = 0; index < prebuilt.Items.Length; index++)
            {
                var row = prebuilt.Items[index];
                if (row.ItemID == 0 || row.QuestID == 0 || !questSheet.TryGetRow(row.QuestID, out var quest))
                    continue;

                if (AddQuestUsage(map, dedup, row.ItemID, quest, (int)row.Quantity, row.IsHQ != 0))
                    prebuiltPairs.Add((row.ItemID, row.QuestID));
            }
        }

        // 2. 自动读取客户端最新 EXD Quest 表补全静态表尚未收录的新版本任务（免维护自动更新）
        var rewardIDs = new HashSet<uint>(16);
        foreach (var quest in questSheet)
        {
            if (quest.RowId == 0 || quest.Name.IsEmpty || quest.QuestClassJobSupply.RowId != 0)
                continue;

            var categoryID = quest.JournalGenre.ValueNullable?.JournalCategory.RowId ?? 0;
            if (categoryID == SEASONAL_JOURNAL_CATEGORY_ID)
                continue;

            rewardIDs.Clear();
            for (var i = 0; i < quest.Reward.Count; i++)
            {
                if (quest.Reward[i].RowId != 0)
                    rewardIDs.Add(quest.Reward[i].RowId);
            }
            for (var i = 0; i < quest.OptionalItemReward.Count; i++)
            {
                if (quest.OptionalItemReward[i].RowId != 0)
                    rewardIDs.Add(quest.OptionalItemReward[i].RowId);
            }

            for (var i = 0; i < quest.QuestParams.Count; i++)
            {
                var param = quest.QuestParams[i];
                var arg = param.ScriptArg;
                if (arg is < MIN_QUEST_TURNIN_ITEM_ID or >= EVENT_ITEM_MIN_ID || rewardIDs.Contains(arg))
                    continue;

                var inst = param.ScriptInstruction.ExtractText().Trim();
                if (inst.Length == 0 || !QuestTurnInInstructionRegex().IsMatch(inst))
                    continue;

                if (prebuiltPairs.Contains((arg, quest.RowId)))
                    continue;

                if (!LuminaGetter.TryGetRow<Item>(arg, out var itemRow) || itemRow.Name.IsEmpty)
                    continue;

                AddQuestUsage(map, dedup, arg, quest, 0, false);
            }
        }
    }

    private static bool AddQuestUsage
    (
        Dictionary<uint, List<ItemTaskUsage>>                                   map,
        HashSet<(uint ItemID, ItemTaskUsageKind Kind, uint SourceID, uint Job)> dedup,
        uint                                                                    itemID,
        Quest                                                                   quest,
        int                                                                     quantity,
        bool                                                                    requiresHQ
    )
    {
        var questName = StripQuestPrefix(quest.Name.ExtractText());
        if (questName.Length == 0)
            return false;

        var genre = quest.JournalGenre.ValueNullable;
        var genreName = genre?.Name.ExtractText().Trim() ?? string.Empty;
        var kind = ResolveQuestUsageKind(quest);

        var (jobID, jobName, jobIcon) = ResolveJobFromCategory(quest.ClassJobCategory0.ValueNullable);
        if (jobID == 0 && quest.ClassJobRequired.RowId != 0)
            (jobID, jobName, jobIcon) = (quest.ClassJobRequired.RowId, ResolveClassJob(quest.ClassJobRequired.RowId).Name, ResolveClassJob(quest.ClassJobRequired.RowId).IconID);

        var catIcon = ResolveQuestCategoryIcon(quest, kind);
        var level = quest.ClassJobLevel.Count > 0 ? quest.ClassJobLevel[0] : (ushort)0;

        AddUsage(map, dedup, itemID, new(
            kind,
            quest.RowId,
            questName,
            jobName,
            jobIcon,
            catIcon,
            level,
            quantity,
            0,
            requiresHQ,
            0,
            genreName,
            quest.RowId,
            0,
            jobID,
            quest.IsRepeatable));
        return true;
    }

    private static (string Name, uint IconID) ResolveClassJob(uint classJobID)
    {
        if (classJobID == 0)
            return (string.Empty, 0);

        var name = LuminaGetter.TryGetRow<ClassJob>(classJobID, out var row)
            ? row.Name.ExtractText().Trim()
            : string.Empty;
        var iconID = LuminaWrapper.GetJobIcon(classJobID, ClassJobIconType.Normal);
        return (name, iconID);
    }

    private static (uint ClassJobID, string Name, uint IconID) ResolveJobFromCategory(ClassJobCategory? category)
    {
        if (category is not { } cat)
            return (0, string.Empty, 0);

        uint singleJobID = 0;
        var combatCount = 0;
        var dohCount = 0;
        var dolCount = 0;

        if (LuminaGetter.TryGet<ClassJob>(out var jobSheet))
        {
            foreach (var job in jobSheet)
            {
                if (job.RowId == 0 || !cat.IsClassJobIn(job.RowId))
                    continue;

                singleJobID = job.RowId;
                if (job.RowId is >= 8 and <= 15)
                    dohCount++;
                else if (job.RowId is >= 16 and <= 18)
                    dolCount++;
                else
                    combatCount++;
            }
        }

        var totalCount = combatCount + dohCount + dolCount;
        if (totalCount == 1)
        {
            var (name, iconID) = ResolveClassJob(singleJobID);
            return (singleJobID, name, iconID);
        }

        // 将“列出全部 21 个战斗特职”的宽泛分类收敛为 EXD 标准短名，避免表格与提示超宽。
        if (combatCount > 0 && dohCount > 0 && dolCount > 0 &&
            LuminaGetter.TryGetRow<ClassJobCategory>(1, out var allJobsCat))
        {
            return (0, allJobsCat.Name.ExtractText().Trim(), 0);
        }

        if (combatCount == 0 && dohCount >= 8 && dolCount == 0 &&
            LuminaGetter.TryGetRow<ClassJobCategory>(33, out var dohCat))
        {
            return (0, dohCat.Name.ExtractText().Trim(), 0);
        }

        if (combatCount == 0 && dohCount == 0 && dolCount >= 3 &&
            LuminaGetter.TryGetRow<ClassJobCategory>(32, out var dolCat))
        {
            return (0, dolCat.Name.ExtractText().Trim(), 0);
        }

        if (combatCount >= 10 && dohCount == 0 && dolCount == 0 &&
            LuminaGetter.TryGetRow<ClassJobCategory>(34, out var combatCat))
        {
            return (0, combatCat.Name.ExtractText().Trim(), 0);
        }

        var catName = cat.Name.ExtractText().Trim();
        return (0, catName, 0);
    }

    private static ItemTaskUsageKind ResolveQuestUsageKind(Quest quest)
    {
        var sectionID = quest.JournalGenre.ValueNullable?.JournalCategory.ValueNullable?.JournalSection.RowId;
        return sectionID switch
        {
            0 or 1 => ItemTaskUsageKind.MainScenarioQuest,
            2      => ItemTaskUsageKind.ChroniclesQuest,
            3      => ItemTaskUsageKind.SideQuest,
            4 or 5 => ItemTaskUsageKind.TribalDelivery,
            6      => ItemTaskUsageKind.ClassQuest,
            8      => ItemTaskUsageKind.Leve,
            _      => ItemTaskUsageKind.OtherQuest
        };
    }

    private static uint ResolveQuestCategoryIcon
    (
        Quest             quest,
        ItemTaskUsageKind kind
    )
    {
        if (quest.EventIconType.ValueNullable is { MapIconAvailable: > 0 } iconType)
        {
            if (iconType.IconRange > 2 && quest.IsRepeatable)
                return iconType.MapIconAvailable + 2u;

            return iconType.MapIconAvailable + (iconType.IconRange > 1 ? 1u : 0u);
        }

        return GetCategoryIconID(kind);
    }

    private static string GetJournalCategoryName(uint categoryID) =>
        LuminaGetter.TryGetRow<JournalCategory>(categoryID, out var row)
            ? row.Name.ExtractText().Trim()
            : string.Empty;

    private static string GetJournalGenreName(uint genreID) =>
        LuminaGetter.TryGetRow<JournalGenre>(genreID, out var row)
            ? row.Name.ExtractText().Trim()
            : string.Empty;

    private static string GetClassJobCategoryName(uint categoryID) =>
        LuminaGetter.TryGetRow<ClassJobCategory>(categoryID, out var row)
            ? row.Name.ExtractText().Trim()
            : string.Empty;

    private static string StripQuestPrefix(string name)
    {
        var trimmed = name.Trim();
        // 去除任务名前导的 FFXIV 特殊同步/重复标记符号（如 \uE0BE / \uE0BF）
        while (trimmed.Length > 0 && trimmed[0] is >= '\uE000' and <= '\uF8FF')
            trimmed = trimmed[1..].TrimStart();
        return trimmed;
    }

    [GeneratedRegex(@"^(RITEM\d+|COST_ITEM_ATMA_\d+|QUEST_ITEM_\d+)$", RegexOptions.CultureInvariant)]
    private static partial Regex QuestTurnInInstructionRegex();

    #region 常量

    private const uint MIN_QUEST_TURNIN_ITEM_ID = 1600;

    private const uint EVENT_ITEM_MIN_ID = 2_000_000;

    private const uint SEASONAL_JOURNAL_CATEGORY_ID = 97;

    private const uint ICON_MAIN_SCENARIO = 71001;

    private const uint ICON_CHRONICLES = 71141;

    private const uint ICON_SIDE_QUEST = 71021;

    private const uint ICON_TRIBAL = 71022;

    private const uint ICON_CLASS_QUEST = 62522;

    private const uint ICON_OTHER_QUEST = 61435;

    private const uint ICON_LEVE = 71041;

    private const uint ICON_GC_SUPPLY = 61812;

    private const uint ICON_CUSTOM_DELIVERY = 61827;

    private const uint ICON_ISHGARD = 65073;

    private const uint ICON_COLLECTABLE = 65110;

    private const uint ICON_COMPANY_CRAFT = 61821;

    #endregion
}
