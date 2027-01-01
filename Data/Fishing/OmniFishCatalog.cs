using System.IO.Compression;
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

public sealed class FishCatalogEntry
{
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
    public float                         BiteWhiskerMinSec  { get; init; }
    public float                         BiteMedianSec      { get; init; }
    public float                         BiteWhiskerMaxSec  { get; init; }
    public float                         BiteMaxSec         { get; init; }
    public Dictionary<uint, uint[]>?     SpotCatchPaths     { get; init; }

    public bool HasBiteTimer => BiteMedianSec > 0f && BiteMaxSec > 0f;

    public bool RequiresMooch => MoochChain.Length > 0;

    public bool IsBigFish => Tier != FishTier.Normal;

    public bool RequiresPredators => Predators.Length > 0;

    public bool HasTimeRestriction => StartHour > 0f || EndHour < 24f;

    public bool HasWeatherRestriction => WeatherIDs.Length > 0 || PreviousWeatherIDs.Length > 0;

    public bool HasWindowRestriction => HasTimeRestriction || HasWeatherRestriction;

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
    int   TotalFishOnBait,
    int   SameTugCompetitors,
    bool  TargetTugIsUnique,
    float EarliestCompetitorMinSec,
    float LatestCompetitorMaxSec,
    bool  HasEmpiricalRates       = false,
    float TargetBiteRate          = 0f,
    float MaxCompetitorBiteRate   = 0f,
    uint  BestSurfaceSlapFishID   = 0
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

    public static bool TryGet(uint fishItemID, out FishCatalogEntry entry) =>
        Catalog.Value.Fish.TryGetValue(fishItemID, out entry!);

    /// <summary>
    ///     使用 <see cref="EorzeaWeatherCalculator" /> 评估目标鱼在指定钓场与时刻的窗口开放状态（时段/天气/前置天气）。
    /// </summary>
    public static FishingWindowStatus EvaluateWindow
    (
        uint fishItemID,
        uint spotID,
        long nowUnixSeconds,
        int  maxLookaheadPeriods = 96
    )
    {
        if (!TryGet(fishItemID, out var entry) || !entry.HasWindowRestriction)
            return new FishingWindowStatus(true, true, 0, 4200, spotID);

        var resolvedSpotID = spotID != 0 ? spotID : ResolveSpotForFish(fishItemID, 0, out _, out _);
        return EvaluateWindow(entry, resolvedSpotID, nowUnixSeconds, maxLookaheadPeriods);
    }

    public static FishingWindowStatus EvaluateWindow
    (
        FishCatalogEntry entry,
        uint             spotID,
        long             nowUnixSeconds,
        int              maxLookaheadPeriods = 96
    )
    {
        if (!entry.HasWindowRestriction)
            return new FishingWindowStatus(true, true, 0, 4200, spotID);

        uint[] spotIDs = spotID != 0 ? [spotID] : [];
        var condition = new FishingWindowCondition(
            entry.ItemID,
            spotIDs,
            entry.StartHour,
            entry.EndHour,
            entry.WeatherIDs,
            entry.PreviousWeatherIDs,
            entry.FolkloreID);
        return EorzeaWeatherCalculator.EvaluateFishingWindow(condition, nowUnixSeconds, maxLookaheadPeriods);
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
    ///     分析同一钓场在使用指定鱼饵时与目标鱼的竞争池及实测咬钩权重，用于求解器计算拍击水面、撒饵与双/三提的期望产率。
    /// </summary>
    public static SpotCompetitionInfo AnalyzeSpotCompetition(uint spotID, uint targetFishID, uint baitID)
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
        uint bestSlapID = 0;
        var hasRates = empiricalByFish is { Count: > 0 };

        if (hasRates && empiricalByFish!.TryGetValue(targetFishID, out var targetPermille))
            targetRate = targetPermille / 1000f;

        var seenFish = new HashSet<uint>();
        void VisitFish(uint otherID)
        {
            if (otherID == 0 || !seenFish.Add(otherID))
                return;

            var inRates = hasRates && empiricalByFish!.TryGetValue(otherID, out var otherPermille);
            var hasEntry = TryGet(otherID, out var other);
            if (!inRates && (!hasEntry || !other.AcceptsBait(baitID, spotID)))
                return;

            totalOnBait++;
            if (otherID == targetFishID)
                return;

            var otherRate = hasRates && empiricalByFish!.TryGetValue(otherID, out var p) ? p / 1000f : 0f;
            if (otherRate > maxCompRate)
            {
                maxCompRate = otherRate;
                bestSlapID  = otherID;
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
            BestSurfaceSlapFishID: bestSlapID);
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
        return Math.Clamp((rawRadius * 0.5f) / scale, 16f, 280f);
    }

    public static uint ResolveSpotForFish(uint fishItemID, uint preferredTerritoryID, out float spotRadius, out uint territoryID)
    {
        spotRadius  = 24f;
        territoryID = preferredTerritoryID;
        uint spotID = 0;
        ushort radiusRaw = 0;
        ushort mapSizeFactor = 100;
        var spotIsHousing = true;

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
            var matchesTerritory = preferredTerritoryID != 0 && spot.TerritoryType.RowId == preferredTerritoryID;
            if (spotID == 0 || matchesTerritory || (spotIsHousing && !isHousing))
            {
                spotID        = spot.RowId;
                radiusRaw     = spot.Radius;
                territoryID   = spot.TerritoryType.RowId;
                mapSizeFactor = spot.TerritoryType.ValueNullable?.Map.ValueNullable?.SizeFactor ?? 100;
                spotIsHousing = isHousing;
                if (matchesTerritory || (preferredTerritoryID == 0 && !isHousing))
                    break;
            }
        }

        if (radiusRaw > 0)
            spotRadius = ComputeSpotWorldRadius(radiusRaw, mapSizeFactor);

        return spotID;
    }

    private static LoadedCatalog LoadCatalog()
    {
        var fish = new Dictionary<uint, FishCatalogEntry>(2048);
        var rates = new Dictionary<uint, Dictionary<uint, Dictionary<uint, ushort>>>(320);
        var ratePairs = 0;

        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(RESOURCE_NAME);
        if (stream is null)
            return new LoadedCatalog(fish, rates, 0);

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
                    BiteWhiskerMinSec  = row.BiteTimers is { Length: >= 1 } ? row.BiteTimers[0] : 0f,
                    BiteMedianSec      = row.BiteTimers is { Length: >= 2 } ? row.BiteTimers[1] : 0f,
                    BiteWhiskerMaxSec  = row.BiteTimers is { Length: >= 3 } ? row.BiteTimers[2] : 0f,
                    BiteMaxSec         = row.BiteTimers is { Length: >= 4 } ? row.BiteTimers[3] : 0f,
                    SpotCatchPaths     = spotOverrides
                };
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

        return new LoadedCatalog(fish, rates, ratePairs);
    }

    private sealed record LoadedCatalog
    (
        Dictionary<uint, FishCatalogEntry>                                  Fish,
        Dictionary<uint, Dictionary<uint, Dictionary<uint, ushort>>>        Rates,
        int                                                                 RatePairCount
    );

    private sealed class FishCatalogDocument
    {
        [JsonPropertyName("fish")]
        public List<FishCatalogRow>? Fish { get; set; }

        [JsonPropertyName("rates")]
        public Dictionary<string, Dictionary<string, Dictionary<string, int>>>? Rates { get; set; }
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

        [JsonPropertyName("bt")]
        public float[]? BiteTimers { get; set; }

        [JsonPropertyName("sb")]
        public Dictionary<string, uint[]>? SpotOverrides { get; set; }
    }
}
