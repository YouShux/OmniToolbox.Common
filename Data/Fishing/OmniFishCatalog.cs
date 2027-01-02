using System.IO.Compression;
using System.Numerics;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using FFXIVClientStructs.FFXIV.Client.Game;
using Lumina.Excel.Sheets;
using OmenTools.Interop.Game.Lumina;
using OmniToolbox.Collections;

namespace OmniToolbox.Common.Fishing;

public enum FishTug : byte
{
    Unknown   = 0,
    Weak      = 1,
    Strong    = 2,
    Legendary = 3
}

public enum FishHookset : byte
{
    Normal    = 0,
    Precision = 1,
    Powerful  = 2
}

public enum FishLureType : byte
{
    None      = 0,
    Ambitious = 1,
    Modest    = 2
}

public enum FishTier : byte
{
    Normal       = 0,
    BigFish      = 1,
    LivingLegend = 2
}

public readonly record struct FishPredatorRequirement
(
    uint FishItemID,
    int  RequiredCount
);

public readonly record struct SpotShoreAnchor
(
    Vector3 Position,
    float   Rotation
);

public sealed class FishCatalogEntry
{
    private int  chainMinGathering;
    private int  chainMinPerception;
    private bool chainHasTimeRestriction;
    private bool chainHasWeatherRestriction;

    public uint                          ItemID             { get; init; }
    public uint                          PreferredBaitID    { get; init; }
    public uint[]                        AllBaitIDs         { get; init; } = [];
    public uint[]                        MoochChain         { get; init; } = [];
    public FishTug                       Tug                { get; init; }
    public FishHookset                   Hookset            { get; init; }
    public FishTier                      Tier               { get; init; }
    public FishPredatorRequirement[]     Predators          { get; init; } = [];
    public int                           IntuitionLengthSec { get; init; }
    public int                           MinGathering       { get; init; }
    public int                           MinPerception      { get; init; }
    public byte                          MainVersion        { get; init; }
    public uint                          FolkloreID         { get; init; }
    public float                         StartHour          { get; init; }
    public float                         EndHour            { get; init; } = 24f;
    public uint[]                        WeatherIDs         { get; init; } = [];
    public uint[]                        PreviousWeatherIDs { get; init; } = [];
    public bool                          VersatileLureOk    { get; init; }
    public bool                          RequiresSnagging   { get; init; }
    public FishLureType                  LureType           { get; init; }
    public byte                          LureStack          { get; init; }
    public bool                          IsCollectable      { get; init; }
    public bool                          IsBitingSelf       { get; init; }
    public float                         BiteWhiskerMinSec  { get; init; }
    public float                         BiteMedianSec      { get; init; }
    public float                         BiteWhiskerMaxSec  { get; init; }
    public float                         BiteMaxSec         { get; init; }
    public Dictionary<uint, uint[]>?     SpotCatchPaths     { get; init; }

    public int EffectiveMinGathering => Math.Max(MinGathering, chainMinGathering);

    public int EffectiveMinPerception => Math.Max(MinPerception, chainMinPerception);

    public bool HasBiteTimer => BiteMedianSec > 0f && BiteMaxSec > 0f;

    public bool RequiresMooch => MoochChain.Length > 0;

    public bool IsBigFish => Tier != FishTier.Normal;

    public bool RequiresPredators => Predators.Length > 0;

    public bool HasTimeRestriction => StartHour > 0f || EndHour < 24f;

    public bool HasWeatherRestriction => WeatherIDs.Length > 0 || PreviousWeatherIDs.Length > 0;

    public bool HasWindowRestriction => HasTimeRestriction || HasWeatherRestriction;

    public bool HasEffectiveTimeRestriction => HasTimeRestriction || chainHasTimeRestriction;

    public bool HasEffectiveWeatherRestriction => HasWeatherRestriction || chainHasWeatherRestriction;

    public bool HasEffectiveWindowRestriction => HasEffectiveTimeRestriction || HasEffectiveWeatherRestriction;

    public bool CanBypassTimeWithFishEyes =>
        HasTimeRestriction &&
        (Tier == FishTier.Normal || (Tier == FishTier.BigFish && MainVersion is > 0 and <= 5));

    internal void ApplyChainRequirements(int minGathering, int minPerception, bool hasTime, bool hasWeather)
    {
        chainMinGathering          = minGathering;
        chainMinPerception         = minPerception;
        chainHasTimeRestriction    = hasTime;
        chainHasWeatherRestriction = hasWeather;
    }

    public uint GetPreferredBaitForSpot(uint spotID)
    {
        if (spotID != 0 &&
            SpotCatchPaths is not null &&
            SpotCatchPaths.TryGetValue(spotID, out var path) &&
            path.Length > 0 &&
            path[0] != 0)
            return path[0];

        return PreferredBaitID;
    }

    public ReadOnlySpan<uint> GetMoochChainForSpot(uint spotID)
    {
        if (spotID != 0 &&
            SpotCatchPaths is not null &&
            SpotCatchPaths.TryGetValue(spotID, out var path) &&
            path.Length > 1)
            return path.AsSpan(1);

        return MoochChain;
    }

    public bool AcceptsBait(uint baitID, uint spotID = 0)
    {
        if (baitID == 0)
            return false;

        if (baitID == OmniFishCatalog.VERSATILE_LURE_ID && VersatileLureOk && !RequiresMooch)
            return true;

        if (GetPreferredBaitForSpot(spotID) == baitID || PreferredBaitID == baitID)
            return true;

        for (var i = 0; i < AllBaitIDs.Length; i++)
        {
            if (AllBaitIDs[i] == baitID)
                return true;
        }

        return false;
    }
}

public readonly record struct SpotCompetitionInfo
(
    int     TotalFishOnBait,
    int     SameTugCompetitors,
    bool    TargetTugIsUnique,
    float   EarliestCompetitorMinSec,
    float   LatestCompetitorMaxSec,
    bool    HasEmpiricalRates        = false,
    float   TargetBiteRate           = 0f,
    float   MaxCompetitorBiteRate    = 0f,
    uint    BestSurfaceSlapFishID    = 0,
    FishTug BestSurfaceSlapFishTug   = FishTug.Unknown,
    float   OppositeHooksetBiteRate  = 0f
);

/// <summary>
///     离线精简鱼类图鉴：融合 ffmomola 钓饵/以小钓大/直感前置鱼/按饵实测咬钩率与 AutoHook 咬钩统计，
///     供内置 AutoFish 求解器与工坊采购共用。
/// </summary>
public static class OmniFishCatalog
{
    public const uint VERSATILE_LURE_ID = 29717;

    private const string RESOURCE_NAME = "OmniToolbox.Data.Fishing.FishCatalog.json.gz";

    private static readonly Lazy<LoadedCatalog> Catalog = new(LoadCatalog, LazyThreadSafetyMode.ExecutionAndPublication);

    public static int Count => Catalog.Value.Fish.Count;

    public static int EmpiricalRatePairCount => Catalog.Value.RatePairCount;

    public static int AnchoredSpotCount => Catalog.Value.Spots.Count;

    public static bool TryGet(uint fishItemID, out FishCatalogEntry entry) =>
        Catalog.Value.Fish.TryGetValue(fishItemID, out entry!);

    public static bool TryGetSpotShoreAnchors(uint spotID, out SpotShoreAnchor[] anchors) =>
        Catalog.Value.Spots.TryGetValue(spotID, out anchors!);

    /// <summary>
    ///     使用 <see cref="EorzeaWeatherCalculator" /> 评估目标鱼在指定钓场与时刻的综合有效窗口
    ///     （同时校验本体、以小钓大前置链与直感前置鱼的天气/时段可达性）。
    /// </summary>
    public static FishingWindowStatus EvaluateWindow
    (
        uint fishItemID,
        uint spotID,
        long nowUnixSeconds,
        int  maxLookaheadPeriods = 96
    )
    {
        if (!TryGet(fishItemID, out var entry) || !entry.HasEffectiveWindowRestriction)
            return new FishingWindowStatus(true, true, 0, EorzeaWeatherCalculator.EORZEA_DAY_REAL_SECONDS, spotID);

        var resolvedSpotID = spotID != 0 ? spotID : ResolveSpotForFish(fishItemID, 0, out _, out _);
        return EvaluateWindow(entry, resolvedSpotID, nowUnixSeconds, maxLookaheadPeriods);
    }

    public static FishingWindowStatus EvaluateWindow
    (
        FishCatalogEntry entry,
        uint             spotID,
        long             nowUnixSeconds,
        int              maxLookaheadPeriods = 96,
        bool             hasActiveIntuition  = false,
        uint             territoryIDOverride = 0
    )
    {
        if (!entry.HasEffectiveWindowRestriction)
            return new FishingWindowStatus(true, true, 0, EorzeaWeatherCalculator.EORZEA_DAY_REAL_SECONDS, spotID);

        var hasRestrictedMooch = HasRestrictedMoochStep(entry, spotID);
        if (hasActiveIntuition && !entry.HasWindowRestriction && !hasRestrictedMooch)
            return new FishingWindowStatus(true, true, 0, EorzeaWeatherCalculator.EORZEA_DAY_REAL_SECONDS, spotID);

        var territoryID = territoryIDOverride != 0
            ? territoryIDOverride
            : EorzeaWeatherCalculator.ResolveSpotTerritoryID(spotID);

        if (entry.HasEffectiveWeatherRestriction && territoryID == 0)
            return new FishingWindowStatus(false, false, 0, 0, spotID);

        var currentPeriodStart = (nowUnixSeconds / EorzeaWeatherCalculator.EORZEA_PERIOD_REAL_SECONDS) *
                                 EorzeaWeatherCalculator.EORZEA_PERIOD_REAL_SECONDS;

        for (var periodOffset = 0; periodOffset <= maxLookaheadPeriods; periodOffset++)
        {
            var periodStart = currentPeriodStart + periodOffset * EorzeaWeatherCalculator.EORZEA_PERIOD_REAL_SECONDS;
            if (!TryGetDirectAndMoochWindowInPeriod(entry, spotID, territoryID, periodStart, nowUnixSeconds, out var winStart, out var winEnd))
                continue;

            if (entry.RequiresPredators && !hasActiveIntuition)
            {
                var targetHasOwnWindow = entry.HasWindowRestriction || hasRestrictedMooch;
                var canUseFishEyesForMultiPredator = entry.Predators.Length > 1 && (entry.MainVersion >= 4 || entry.FolkloreID != 0);
                var allPredatorsFeasible = true;

                for (var pIdx = 0; pIdx < entry.Predators.Length; pIdx++)
                {
                    var predID = entry.Predators[pIdx].FishItemID;
                    if (!TryGet(predID, out var pred) || !pred.HasEffectiveWindowRestriction)
                        continue;

                    if (!targetHasOwnWindow)
                    {
                        if (!TryGetDirectAndMoochWindowInPeriod(
                                pred,
                                spotID,
                                territoryID,
                                periodStart,
                                nowUnixSeconds,
                                out var pStart,
                                out var pEnd,
                                ignoreTimeRestriction: canUseFishEyesForMultiPredator && !pred.HasWeatherRestriction))
                        {
                            allPredatorsFeasible = false;
                            break;
                        }

                        var extendedEnd = Math.Min(winEnd, pEnd + Math.Max(0, entry.IntuitionLengthSec));
                        winStart = Math.Max(winStart, pStart);
                        winEnd   = Math.Min(winEnd, Math.Max(pEnd, extendedEnd));
                        if (winEnd <= winStart || winEnd <= nowUnixSeconds)
                        {
                            allPredatorsFeasible = false;
                            break;
                        }

                        continue;
                    }

                    var carryoverSec = Math.Max(
                        (long)entry.IntuitionLengthSec,
                        pred.IsCollectable ? EorzeaWeatherCalculator.EORZEA_PERIOD_REAL_SECONDS : 0L);

                    var prevPeriodStart = periodStart - EorzeaWeatherCalculator.EORZEA_PERIOD_REAL_SECONDS;
                    var hasPrevCarryover =
                        TryGetDirectAndMoochWindowInPeriod(pred, spotID, territoryID, prevPeriodStart, nowUnixSeconds, out var prevPStart, out var prevPEnd) &&
                        prevPStart < winEnd &&
                        prevPEnd + carryoverSec > winStart;

                    var hasCurOverlap =
                        TryGetDirectAndMoochWindowInPeriod(pred, spotID, territoryID, periodStart, nowUnixSeconds, out var curPStart, out var curPEnd) &&
                        curPStart < winEnd &&
                        curPEnd + carryoverSec > winStart;

                    if (!hasPrevCarryover && !hasCurOverlap)
                    {
                        allPredatorsFeasible = false;
                        break;
                    }

                    if (!hasPrevCarryover && hasCurOverlap)
                    {
                        winStart = Math.Max(winStart, curPStart);
                        winEnd   = Math.Min(winEnd, curPEnd + Math.Max(60L, entry.IntuitionLengthSec));
                        if (winEnd <= winStart || winEnd <= nowUnixSeconds)
                        {
                            allPredatorsFeasible = false;
                            break;
                        }
                    }
                }

                if (!allPredatorsFeasible)
                    continue;
            }

            if (winEnd <= nowUnixSeconds)
                continue;

            if (winStart <= nowUnixSeconds)
                return new FishingWindowStatus(true, true, 0, winEnd - nowUnixSeconds, spotID);

            return new FishingWindowStatus(true, false, winStart - nowUnixSeconds, winEnd - winStart, spotID);
        }

        return new FishingWindowStatus(false, false, 0, 0, spotID);
    }

    /// <summary>
    ///     判断单条鱼（及其以小钓大链）在当前时刻是否可直接钓获；<paramref name="hasFishEyes" /> 为 true 时忽略可被鱼眼绕过的时间条件。
    /// </summary>
    public static bool IsFishWindowOpenNow
    (
        FishCatalogEntry fish,
        uint             spotID,
        long             nowUnixSeconds,
        bool             hasFishEyes         = false,
        uint             territoryIDOverride = 0
    )
    {
        if (!fish.HasWindowRestriction && !HasRestrictedMoochStep(fish, spotID))
            return true;

        var territoryID = territoryIDOverride != 0
            ? territoryIDOverride
            : EorzeaWeatherCalculator.ResolveSpotTerritoryID(spotID);

        var periodStart = (nowUnixSeconds / EorzeaWeatherCalculator.EORZEA_PERIOD_REAL_SECONDS) *
                          EorzeaWeatherCalculator.EORZEA_PERIOD_REAL_SECONDS;

        return TryGetDirectAndMoochWindowInPeriod(
                   fish,
                   spotID,
                   territoryID,
                   periodStart,
                   nowUnixSeconds,
                   out var winStart,
                   out var winEnd,
                   ignoreTimeRestriction: hasFishEyes) &&
               winStart <= nowUnixSeconds &&
               winEnd > nowUnixSeconds;
    }

    public static bool IsSingleStepWindowOpenNow
    (
        FishCatalogEntry stepFish,
        uint             spotID,
        long             nowUnixSeconds,
        bool             hasFishEyes         = false,
        uint             territoryIDOverride = 0
    )
    {
        if (!stepFish.HasWindowRestriction)
            return true;

        var territoryID = territoryIDOverride != 0
            ? territoryIDOverride
            : EorzeaWeatherCalculator.ResolveSpotTerritoryID(spotID);

        var periodStart = (nowUnixSeconds / EorzeaWeatherCalculator.EORZEA_PERIOD_REAL_SECONDS) *
                          EorzeaWeatherCalculator.EORZEA_PERIOD_REAL_SECONDS;

        return EorzeaWeatherCalculator.TryGetMatchingWindowInPeriod(
                   territoryID,
                   periodStart,
                   stepFish.StartHour,
                   stepFish.EndHour,
                   stepFish.WeatherIDs,
                   stepFish.PreviousWeatherIDs,
                   nowUnixSeconds,
                   out var winStart,
                   out var winEnd,
                   ignoreTimeRestriction: hasFishEyes && stepFish.CanBypassTimeWithFishEyes) &&
               winStart <= nowUnixSeconds &&
               winEnd > nowUnixSeconds;
    }

    private static bool HasRestrictedMoochStep(FishCatalogEntry entry, uint spotID)
    {
        var chain = entry.GetMoochChainForSpot(spotID);
        for (var i = 0; i < chain.Length; i++)
        {
            if (TryGet(chain[i], out var mooch) && mooch.HasWindowRestriction)
                return true;
        }

        return false;
    }

    private static bool TryGetDirectAndMoochWindowInPeriod
    (
        FishCatalogEntry fish,
        uint             spotID,
        uint             territoryID,
        long             periodStart,
        long             minEndUnixSeconds,
        out long         winStart,
        out long         winEnd,
        bool             ignoreTimeRestriction = false
    )
    {
        if (!EorzeaWeatherCalculator.TryGetMatchingWindowInPeriod(
                territoryID,
                periodStart,
                fish.StartHour,
                fish.EndHour,
                fish.WeatherIDs,
                fish.PreviousWeatherIDs,
                minEndUnixSeconds,
                out winStart,
                out winEnd,
                ignoreTimeRestriction: ignoreTimeRestriction && fish.CanBypassTimeWithFishEyes))
        {
            return false;
        }

        var moochChain = fish.GetMoochChainForSpot(spotID);
        for (var i = 0; i < moochChain.Length; i++)
        {
            if (!TryGet(moochChain[i], out var mooch) || !mooch.HasWindowRestriction)
                continue;

            if (!EorzeaWeatherCalculator.TryGetMatchingWindowInPeriod(
                    territoryID,
                    periodStart,
                    mooch.StartHour,
                    mooch.EndHour,
                    mooch.WeatherIDs,
                    mooch.PreviousWeatherIDs,
                    minEndUnixSeconds,
                    out var mStart,
                    out var mEnd,
                    ignoreTimeRestriction: ignoreTimeRestriction && mooch.CanBypassTimeWithFishEyes))
            {
                return false;
            }

            winStart = Math.Max(winStart, mStart);
            winEnd   = Math.Min(winEnd, mEnd);
            if (winEnd <= winStart || winEnd <= minEndUnixSeconds)
                return false;
        }

        return true;
    }

    /// <summary>
    ///     查询指定钓场、指定鱼饵下某条鱼的实测咬钩率（0..1）；无实测数据时返回 false。
    /// </summary>
    public static bool TryGetEmpiricalBiteRate(uint spotID, uint baitID, uint fishItemID, out float rate)
    {
        rate = 0f;
        if (spotID == 0 || baitID == 0 || fishItemID == 0)
            return false;

        if (!Catalog.Value.Rates.TryGetValue(spotID, out var byBait) ||
            !byBait.TryGetValue(baitID, out var byFish) ||
            !byFish.TryGetValue(fishItemID, out var permille))
            return false;

        rate = permille / 1000f;
        return true;
    }

    /// <summary>
    ///     获取目标鱼在指定钓场的首选与全部可用直钓饵（已包含首发以小钓大链的起点饵，并按推荐优先级/实测咬钩率排序去重）。
    /// </summary>
    public static List<uint> GetOrderedCandidateBaits(uint fishItemID, uint spotID = 0)
    {
        var result = new List<uint>(8);
        if (!TryGet(fishItemID, out var entry))
            return result;

        var preferred = entry.GetPreferredBaitForSpot(spotID);
        if (preferred != 0)
            result.Add(preferred);

        // 若需以小钓大，进一步把第一条垫刀鱼的可用饵也纳入候选（以防起始鱼有更易购的直钓饵）。
        var moochChain = entry.GetMoochChainForSpot(spotID);
        if (moochChain.Length > 0 && TryGet(moochChain[0], out var starterFish))
        {
            var starterPref = starterFish.GetPreferredBaitForSpot(spotID);
            if (starterPref != 0 && !result.Contains(starterPref))
                result.Add(starterPref);

            for (var i = 0; i < starterFish.AllBaitIDs.Length; i++)
            {
                var id = starterFish.AllBaitIDs[i];
                if (id != 0 && !result.Contains(id))
                    result.Add(id);
            }

            if (starterFish.VersatileLureOk && !result.Contains(VERSATILE_LURE_ID))
                result.Add(VERSATILE_LURE_ID);

            return result;
        }

        for (var i = 0; i < entry.AllBaitIDs.Length; i++)
        {
            var id = entry.AllBaitIDs[i];
            if (id != 0 && !result.Contains(id))
                result.Add(id);
        }

        if (entry.VersatileLureOk && !result.Contains(VERSATILE_LURE_ID))
            result.Add(VERSATILE_LURE_ID);

        return result;
    }

    /// <summary>
    ///     判断万能拟饵 (29717) 是否可直接用于该鱼（含以小钓大首发鱼允许万能拟饵的情况）。
    /// </summary>
    public static bool CanUseVersatileLure(uint fishItemID, uint spotID = 0)
    {
        if (!TryGet(fishItemID, out var entry))
            return IsSpotVersatileCompatible(spotID);

        var moochChain = entry.GetMoochChainForSpot(spotID);
        if (moochChain.Length > 0)
            return TryGet(moochChain[0], out var starter) && starter.VersatileLureOk;

        return entry.VersatileLureOk;
    }

    /// <summary>
    ///     从玩家当前背包选择对该鱼和钓场最优的已有鱼饵：
    ///     有实测咬钩率数据时按实测命中率择优；无实测数据时优先首选专饵，其次其他可用专饵，最后万能拟饵。
    /// </summary>
    public static unsafe uint PickBestOwnedBait(uint fishItemID, uint spotID = 0)
    {
        var manager = InventoryManager.Instance();
        if (manager == null)
            return 0;

        var candidates = GetOrderedCandidateBaits(fishItemID, spotID);
        var rateTargetID = fishItemID;
        if (TryGet(fishItemID, out var entry))
        {
            var moochChain = entry.GetMoochChainForSpot(spotID);
            if (moochChain.Length > 0)
                rateTargetID = moochChain[0];
        }

        uint bestRatedBait = 0;
        var bestRate = -1f;
        uint firstOwnedNonVersatile = 0;
        uint versatileFallback = 0;

        for (var i = 0; i < candidates.Count; i++)
        {
            var baitID = candidates[i];
            if (baitID == 0 || manager->GetInventoryItemCount(baitID) <= 0)
                continue;

            if (TryGetEmpiricalBiteRate(spotID, baitID, rateTargetID, out var rate) && rate > bestRate)
            {
                bestRate      = rate;
                bestRatedBait = baitID;
            }

            if (baitID == VERSATILE_LURE_ID)
            {
                versatileFallback = VERSATILE_LURE_ID;
            }
            else if (firstOwnedNonVersatile == 0)
            {
                firstOwnedNonVersatile = baitID;
            }
        }

        if (bestRatedBait != 0)
            return bestRatedBait;

        if (firstOwnedNonVersatile != 0)
            return firstOwnedNonVersatile;

        if (versatileFallback != 0)
            return versatileFallback;

        if (!TryGet(fishItemID, out _) &&
            IsSpotVersatileCompatible(spotID) &&
            manager->GetInventoryItemCount(VERSATILE_LURE_ID) > 0)
            return VERSATILE_LURE_ID;

        return 0;
    }

    /// <summary>
    ///     分析同一钓场在使用指定鱼饵（或以小钓大饵鱼）时与目标鱼的竞争池及实测咬钩权重，
    ///     自动过滤未触发直感或当前未开窗的竞争鱼，并避开以小钓大垫刀鱼作为拍击目标。
    /// </summary>
    public static SpotCompetitionInfo AnalyzeSpotCompetition
    (
        uint spotID,
        uint targetFishID,
        uint baitID,
        bool hasFishersIntuition = false,
        long nowUnixSeconds      = 0,
        uint territoryIDOverride = 0
    )
    {
        if (spotID == 0 || baitID == 0 || !TryGet(targetFishID, out var target))
            return new SpotCompetitionInfo(0, 0, false, 0f, 0f);

        var hasSpot = LuminaGetter.TryGetRow<FishingSpot>(spotID, out var spot);
        Dictionary<uint, ushort>? empiricalByFish = null;
        if (Catalog.Value.Rates.TryGetValue(spotID, out var byBait))
            byBait.TryGetValue(baitID, out empiricalByFish);

        var totalOnBait = 0;
        var sameTugCompetitors = 0;
        var earliestCompMin = float.PositiveInfinity;
        var latestCompMax = 0f;
        var targetRate = 0f;
        var maxCompRate = 0f;
        var oppositeHooksetRate = 0f;
        uint bestSlapID = 0;
        var bestSlapTug = FishTug.Unknown;
        var hasRates = empiricalByFish is { Count: > 0 };

        if (hasRates && empiricalByFish!.TryGetValue(targetFishID, out var targetPermille))
            targetRate = targetPermille / 1000f;

        var moochChainSpan = target.GetMoochChainForSpot(spotID);
        var moochChainIDs = moochChainSpan.Length > 0 ? moochChainSpan.ToArray() : [];

        var seenFish = new HashSet<uint>();
        void VisitFish(uint otherID)
        {
            if (otherID == 0 || !seenFish.Add(otherID))
                return;

            var inRates = hasRates && empiricalByFish!.TryGetValue(otherID, out _);
            var hasEntry = TryGet(otherID, out var other);
            if (otherID != targetFishID && hasEntry)
            {
                if (other.RequiresPredators && !hasFishersIntuition)
                    return;

                if (nowUnixSeconds > 0 &&
                    other.HasEffectiveWindowRestriction &&
                    !IsFishWindowOpenNow(other, spotID, nowUnixSeconds, hasFishEyes: false, territoryIDOverride))
                    return;
            }

            if (!inRates)
            {
                if (!hasEntry)
                    return;

                var accepts = other.AcceptsBait(baitID, spotID);
                if (!accepts)
                {
                    var otherChain = other.GetMoochChainForSpot(spotID);
                    accepts = otherChain.Length > 0 && otherChain[^1] == baitID;
                }

                if (!accepts)
                    return;
            }

            totalOnBait++;
            if (otherID == targetFishID)
                return;

            var otherRate = hasRates && empiricalByFish!.TryGetValue(otherID, out var p) ? p / 1000f : 0f;
            if (Array.IndexOf(moochChainIDs, otherID) < 0 && otherRate > maxCompRate)
            {
                maxCompRate = otherRate;
                bestSlapID  = otherID;
                bestSlapTug = hasEntry ? other.Tug : FishTug.Unknown;
            }

            if (hasEntry &&
                target.Hookset != FishHookset.Normal &&
                other.Hookset != FishHookset.Normal &&
                other.Hookset != target.Hookset)
            {
                oppositeHooksetRate += otherRate;
            }

            if (hasEntry && target.Tug != FishTug.Unknown && other.Tug == target.Tug)
            {
                sameTugCompetitors++;
                if (other.HasBiteTimer)
                {
                    if (other.BiteWhiskerMinSec < earliestCompMin)
                        earliestCompMin = other.BiteWhiskerMinSec;
                    if (other.BiteWhiskerMaxSec > latestCompMax)
                        latestCompMax = other.BiteWhiskerMaxSec;
                }
            }
        }

        if (hasSpot)
        {
            foreach (var itemRef in spot.Item)
                VisitFish(itemRef.RowId);
        }

        if (hasRates)
        {
            foreach (var fid in empiricalByFish!.Keys)
                VisitFish(fid);
        }

        if (float.IsPositiveInfinity(earliestCompMin))
            earliestCompMin = 0f;

        var unique = totalOnBait > 0 && target.Tug != FishTug.Unknown && sameTugCompetitors == 0;
        return new SpotCompetitionInfo(
            totalOnBait,
            sameTugCompetitors,
            unique,
            earliestCompMin,
            latestCompMax,
            HasEmpiricalRates: hasRates,
            TargetBiteRate: targetRate,
            MaxCompetitorBiteRate: maxCompRate,
            BestSurfaceSlapFishID: bestSlapID,
            BestSurfaceSlapFishTug: bestSlapTug,
            OppositeHooksetBiteRate: Math.Clamp(oppositeHooksetRate, 0f, 1f));
    }

    public static bool IsSpotVersatileCompatible(uint spotID)
    {
        if (spotID == 0 || !LuminaGetter.TryGetRow<FishingSpot>(spotID, out var spot))
            return false;

        // FishingSpotCategory: 0 = 海岸/海洋, 1 = 淡水；沙海/云海/魔泉/熔岩不可使用万能拟饵。
        return spot.FishingSpotCategory is 0 or 1;
    }

    public static float ComputeSpotWorldRadius(ushort rawRadius, ushort mapSizeFactor)
    {
        if (rawRadius == 0)
            return 24f;

        var scale = mapSizeFactor > 0 ? mapSizeFactor / 100f : 1f;
        // FishingSpot.Radius 按地图比例折算世界有效半径，兼顾小池塘与 400m+ 大湖（如洛克湖）
        return Math.Clamp((rawRadius / 5f) / scale, 20f, 560f);
    }

    public static uint ResolveSpotForFish(uint fishItemID, uint preferredTerritoryID, out float spotRadius, out uint territoryID)
    {
        spotRadius  = 24f;
        territoryID = preferredTerritoryID;
        uint bestSpotID = 0;
        ushort bestRadiusRaw = 0;
        ushort bestMapSizeFactor = 100;
        var bestScore = int.MinValue;
        TryGet(fishItemID, out var entry);

        foreach (var spot in LuminaGetter.Get<FishingSpot>())
        {
            if (spot.RowId == 0 || spot.TerritoryType.RowId <= 1)
                continue;

            var contains = false;
            foreach (var itemRef in spot.Item)
            {
                if (itemRef.RowId == fishItemID)
                {
                    contains = true;
                    break;
                }
            }

            if (!contains)
                continue;

            var isHousing = spot.TerritoryType.ValueNullable is { } terr && terr.TerritoryIntendedUse.RowId == 13;
            var score = isHousing ? -20_000 : 0;

            if (preferredTerritoryID != 0 && spot.TerritoryType.RowId == preferredTerritoryID)
                score += 50_000;

            if (Catalog.Value.Spots.ContainsKey(spot.RowId))
                score += 1_500;

            if (entry?.SpotCatchPaths is not null && entry.SpotCatchPaths.ContainsKey(spot.RowId))
                score += 800;

            var bestPermille = GetBestSpotPermilleForFish(spot.RowId, fishItemID, entry);
            score += bestPermille;

            // 偏好等级要求较低且行号靠前的常规岸边钓场；渡轮孤岛钓场（#107/#108）若有陆路替代钓场则自动退居次选。
            if (spot.RowId is 107 or 108)
                score -= 900;

            score -= spot.GatheringLevel * 2;

            if (bestSpotID == 0 || score > bestScore)
            {
                bestScore         = score;
                bestSpotID        = spot.RowId;
                bestRadiusRaw     = spot.Radius;
                territoryID       = spot.TerritoryType.RowId;
                bestMapSizeFactor = spot.TerritoryType.ValueNullable?.Map.ValueNullable?.SizeFactor ?? 100;
            }
        }

        if (bestRadiusRaw > 0)
            spotRadius = ComputeSpotWorldRadius(bestRadiusRaw, bestMapSizeFactor);

        return bestSpotID;
    }

    private static int GetBestSpotPermilleForFish(uint spotID, uint fishItemID, FishCatalogEntry? entry)
    {
        if (!Catalog.Value.Rates.TryGetValue(spotID, out var byBait))
            return 0;

        var targetCheckID = fishItemID;
        if (entry is not null)
        {
            var chain = entry.GetMoochChainForSpot(spotID);
            if (chain.Length > 0)
                targetCheckID = chain[^1];
        }

        var best = 0;
        foreach (var (_, byFish) in byBait)
        {
            if (byFish.TryGetValue(fishItemID, out var direct) && direct > best)
                best = direct;
            else if (targetCheckID != fishItemID && byFish.TryGetValue(targetCheckID, out var viaMooch) && viaMooch / 2 > best)
                best = viaMooch / 2;
        }

        return best;
    }

    private static LoadedCatalog LoadCatalog()
    {
        var fish = new Dictionary<uint, FishCatalogEntry>(2048);
        var rates = new Dictionary<uint, Dictionary<uint, Dictionary<uint, ushort>>>(320);
        var spots = new Dictionary<uint, SpotShoreAnchor[]>(460);
        var ratePairs = 0;

        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(RESOURCE_NAME);
        if (stream is null)
            return new LoadedCatalog(fish, rates, spots, 0);

        using var gzip = new GZipStream(stream, CompressionMode.Decompress);
        var doc = JsonSerializer.Deserialize<FishCatalogDocument>(gzip);
        if (doc?.Fish is not null)
        {
            foreach (var row in doc.Fish)
            {
                if (row.ItemID == 0)
                    continue;

                Dictionary<uint, uint[]>? spotOverrides = null;
                if (row.SpotOverrides is { Count: > 0 })
                {
                    spotOverrides = new Dictionary<uint, uint[]>(row.SpotOverrides.Count);
                    foreach (var (k, v) in row.SpotOverrides)
                    {
                        if (uint.TryParse(k, out var sid) && sid != 0 && v is { Length: > 0 })
                            spotOverrides[sid] = v;
                    }
                }

                FishPredatorRequirement[] predators = [];
                if (row.Predators is { Length: > 0 })
                {
                    var list = new List<FishPredatorRequirement>(row.Predators.Length);
                    for (var i = 0; i < row.Predators.Length; i++)
                    {
                        var p = row.Predators[i];
                        if (p is { Length: >= 2 } && p[0] > 0 && p[1] > 0)
                            list.Add(new FishPredatorRequirement((uint)p[0], p[1]));
                    }
                    predators = list.ToArray();
                }

                var allBaits = row.AllBaits is { Length: > 0 }
                    ? row.AllBaits
                    : (row.PreferredBait != 0 ? [row.PreferredBait] : []);

                fish[row.ItemID] = new FishCatalogEntry
                {
                    ItemID             = row.ItemID,
                    PreferredBaitID    = row.PreferredBait,
                    AllBaitIDs         = allBaits,
                    MoochChain         = row.MoochChain ?? [],
                    Tug                = (FishTug)row.Tug,
                    Hookset            = (FishHookset)row.Hookset,
                    Tier               = (FishTier)row.BigFishTier,
                    Predators          = predators,
                    IntuitionLengthSec = row.IntuitionLength,
                    MinGathering       = row.MinGathering,
                    MinPerception      = row.MinPerception,
                    MainVersion        = row.MainVersion,
                    FolkloreID         = row.FolkloreID,
                    StartHour          = row.StartHour ?? 0f,
                    EndHour            = row.EndHour ?? 24f,
                    WeatherIDs         = row.WeatherIDs ?? [],
                    PreviousWeatherIDs = row.PreviousWeatherIDs ?? [],
                    VersatileLureOk    = row.VersatileLure == 1,
                    RequiresSnagging   = row.Snagging == 1,
                    LureType           = (FishLureType)row.LureType,
                    LureStack          = row.LureStack,
                    IsCollectable      = row.Collectable == 1,
                    IsBitingSelf       = row.BitingSelf == 1,
                    BiteWhiskerMinSec  = row.BiteTimers is { Length: >= 1 } ? row.BiteTimers[0] : 0f,
                    BiteMedianSec      = row.BiteTimers is { Length: >= 2 } ? row.BiteTimers[1] : 0f,
                    BiteWhiskerMaxSec  = row.BiteTimers is { Length: >= 3 } ? row.BiteTimers[2] : 0f,
                    BiteMaxSec         = row.BiteTimers is { Length: >= 4 } ? row.BiteTimers[3] : 0f,
                    SpotCatchPaths     = spotOverrides
                };
            }

            foreach (var entry in fish.Values)
            {
                var maxGa = entry.MinGathering;
                var maxPe = entry.MinPerception;
                var hasTime = entry.HasTimeRestriction;
                var hasWeather = entry.HasWeatherRestriction;

                void AccumulateSubFish(uint subID)
                {
                    if (!fish.TryGetValue(subID, out var sub))
                        return;
                    if (sub.MinGathering > maxGa) maxGa = sub.MinGathering;
                    if (sub.MinPerception > maxPe) maxPe = sub.MinPerception;
                    hasTime    |= sub.HasTimeRestriction;
                    hasWeather |= sub.HasWeatherRestriction;
                    for (var m = 0; m < sub.MoochChain.Length; m++)
                    {
                        if (!fish.TryGetValue(sub.MoochChain[m], out var mEntry))
                            continue;
                        if (mEntry.MinGathering > maxGa) maxGa = mEntry.MinGathering;
                        if (mEntry.MinPerception > maxPe) maxPe = mEntry.MinPerception;
                        hasTime    |= mEntry.HasTimeRestriction;
                        hasWeather |= mEntry.HasWeatherRestriction;
                    }
                }

                for (var i = 0; i < entry.MoochChain.Length; i++)
                    AccumulateSubFish(entry.MoochChain[i]);

                for (var i = 0; i < entry.Predators.Length; i++)
                    AccumulateSubFish(entry.Predators[i].FishItemID);

                entry.ApplyChainRequirements(maxGa, maxPe, hasTime, hasWeather);
            }
        }

        if (doc?.Rates is { Count: > 0 })
        {
            foreach (var (spotKey, baitDict) in doc.Rates)
            {
                if (!uint.TryParse(spotKey, out var spotID) || spotID == 0 || baitDict is null)
                    continue;

                var byBait = new Dictionary<uint, Dictionary<uint, ushort>>(baitDict.Count);
                foreach (var (baitKey, fishDict) in baitDict)
                {
                    if (!uint.TryParse(baitKey, out var baitID) || baitID == 0 || fishDict is null)
                        continue;

                    var byFish = new Dictionary<uint, ushort>(fishDict.Count);
                    foreach (var (fishKey, permille) in fishDict)
                    {
                        if (uint.TryParse(fishKey, out var fishID) && fishID != 0 && permille > 0)
                            byFish[fishID] = (ushort)Math.Clamp(permille, 1, 1000);
                    }

                    if (byFish.Count > 0)
                    {
                        byBait[baitID] = byFish;
                        ratePairs++;
                    }
                }

                if (byBait.Count > 0)
                    rates[spotID] = byBait;
            }
        }

        if (doc?.Spots is { Count: > 0 })
        {
            foreach (var (spotKey, rawPts) in doc.Spots)
            {
                if (!uint.TryParse(spotKey, out var spotID) || spotID == 0 || rawPts is not { Length: > 0 })
                    continue;

                var list = new List<SpotShoreAnchor>(rawPts.Length);
                for (var i = 0; i < rawPts.Length; i++)
                {
                    var pt = rawPts[i];
                    if (pt is not { Length: >= 3 })
                        continue;
                    if (!float.IsFinite(pt[0]) || !float.IsFinite(pt[1]) || !float.IsFinite(pt[2]))
                        continue;
                    var rot = pt.Length >= 4 && float.IsFinite(pt[3]) ? pt[3] : 0f;
                    list.Add(new SpotShoreAnchor(new Vector3(pt[0], pt[1], pt[2]), rot));
                }

                if (list.Count > 0)
                    spots[spotID] = list.ToArray();
            }
        }

        return new LoadedCatalog(fish, rates, spots, ratePairs);
    }

    private sealed record LoadedCatalog
    (
        Dictionary<uint, FishCatalogEntry>                           Fish,
        Dictionary<uint, Dictionary<uint, Dictionary<uint, ushort>>> Rates,
        Dictionary<uint, SpotShoreAnchor[]>                          Spots,
        int                                                          RatePairCount
    );

    private sealed class FishCatalogDocument
    {
        [JsonPropertyName("fish")]
        public List<FishCatalogRow>? Fish { get; set; }

        [JsonPropertyName("rates")]
        public Dictionary<string, Dictionary<string, Dictionary<string, int>>>? Rates { get; set; }

        [JsonPropertyName("spots")]
        public Dictionary<string, float[][]>? Spots { get; set; }
    }

    private sealed class FishCatalogRow
    {
        [JsonPropertyName("i")]
        public uint ItemID { get; set; }

        [JsonPropertyName("b")]
        public uint PreferredBait { get; set; }

        [JsonPropertyName("ba")]
        public uint[]? AllBaits { get; set; }

        [JsonPropertyName("m")]
        public uint[]? MoochChain { get; set; }

        [JsonPropertyName("t")]
        public byte Tug { get; set; }

        [JsonPropertyName("h")]
        public byte Hookset { get; set; }

        [JsonPropertyName("bf")]
        public byte BigFishTier { get; set; }

        [JsonPropertyName("pr")]
        public int[][]? Predators { get; set; }

        [JsonPropertyName("il")]
        public int IntuitionLength { get; set; }

        [JsonPropertyName("ga")]
        public int MinGathering { get; set; }

        [JsonPropertyName("pe")]
        public int MinPerception { get; set; }

        [JsonPropertyName("mv")]
        public byte MainVersion { get; set; }

        [JsonPropertyName("fl")]
        public uint FolkloreID { get; set; }

        [JsonPropertyName("sh")]
        public float? StartHour { get; set; }

        [JsonPropertyName("eh")]
        public float? EndHour { get; set; }

        [JsonPropertyName("w")]
        public uint[]? WeatherIDs { get; set; }

        [JsonPropertyName("pw")]
        public uint[]? PreviousWeatherIDs { get; set; }

        [JsonPropertyName("v")]
        public byte VersatileLure { get; set; }

        [JsonPropertyName("sn")]
        public byte Snagging { get; set; }

        [JsonPropertyName("lt")]
        public byte LureType { get; set; }

        [JsonPropertyName("ls")]
        public byte LureStack { get; set; }

        [JsonPropertyName("col")]
        public byte Collectable { get; set; }

        [JsonPropertyName("bs")]
        public byte BitingSelf { get; set; }

        [JsonPropertyName("bt")]
        public float[]? BiteTimers { get; set; }

        [JsonPropertyName("sb")]
        public Dictionary<string, uint[]>? SpotOverrides { get; set; }
    }
}
