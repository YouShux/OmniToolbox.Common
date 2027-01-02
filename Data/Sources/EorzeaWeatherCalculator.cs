using System.Collections.Concurrent;
using System.Globalization;
using Lumina.Excel.Sheets;
using OmenTools.Interop.Game.Lumina;

namespace OmniToolbox.Collections;

public readonly record struct FishingWindowCondition
(
    uint     ItemID,
    uint[]   SpotIDs,
    float    StartHour,
    float    EndHour,
    uint[]   WeatherIDs,
    uint[]   PreviousWeatherIDs,
    uint     FolkloreID
)
{
    public bool HasTimeRestriction => StartHour > 0f || EndHour < 24f;

    public bool HasWeatherRestriction => WeatherIDs.Length > 0 || PreviousWeatherIDs.Length > 0;

    public bool HasRestriction => HasTimeRestriction || HasWeatherRestriction;
}

public readonly record struct FishingWindowStatus
(
    bool HasWindow,
    bool IsOpenNow,
    long StartsInSeconds,
    long EndsInSeconds,
    uint SpotID
);

public static class EorzeaWeatherCalculator
{
    public const long EORZEA_HOUR_REAL_SECONDS   = 175;
    public const long EORZEA_PERIOD_REAL_SECONDS = 1400; // 8 Eorzea hours
    public const long EORZEA_DAY_REAL_SECONDS    = 4200; // 24 Eorzea hours

    private static readonly ConcurrentDictionary<uint, (byte Rate, uint WeatherID)[]> WeatherRatesByTerritory = new();
    private static readonly ConcurrentDictionary<uint, uint> SpotTerritoryBySpotID = new();

    public static long GetCurrentUnixSeconds() => DateTimeOffset.UtcNow.ToUnixTimeSeconds();

    public static double GetEorzeaHour(long unixSeconds)
    {
        var dayOffset = unixSeconds % EORZEA_DAY_REAL_SECONDS;
        if (dayOffset < 0)
            dayOffset += EORZEA_DAY_REAL_SECONDS;
        return dayOffset / (double)EORZEA_HOUR_REAL_SECONDS;
    }

    public static int CalculateForecastTarget(long unixSeconds)
    {
        var bell = unixSeconds / EORZEA_HOUR_REAL_SECONDS;
        var increment = (uint)((bell + 8 - (bell % 8)) % 24);
        var totalDays = (uint)(unixSeconds / EORZEA_DAY_REAL_SECONDS);
        var calcBase = totalDays * 100u + increment;
        var step1 = (calcBase << 11) ^ calcBase;
        var step2 = (step1 >> 8) ^ step1;
        return (int)(step2 % 100u);
    }

    public static uint GetWeatherID(uint territoryID, long unixSeconds)
    {
        if (territoryID == 0)
            return 0;

        var table = WeatherRatesByTerritory.GetOrAdd(territoryID, ResolveWeatherRates);
        if (table.Length == 0)
            return 0;

        var target = CalculateForecastTarget(unixSeconds);
        var cumulative = 0;
        for (var index = 0; index < table.Length; index++)
        {
            cumulative += table[index].Rate;
            if (target < cumulative)
                return table[index].WeatherID;
        }

        return table[^1].WeatherID;
    }

    public static uint ResolveSpotTerritoryID(uint spotID) =>
        spotID != 0 ? SpotTerritoryBySpotID.GetOrAdd(spotID, ResolveSpotTerritory) : 0u;

    public static bool TryGetMatchingWindowInPeriod
    (
        uint               territoryID,
        long               periodStart,
        float              startHour,
        float              endHour,
        ReadOnlySpan<uint> weatherIDs,
        ReadOnlySpan<uint> previousWeatherIDs,
        long               minEndUnixSeconds,
        out long           winStart,
        out long           winEnd,
        bool               ignoreTimeRestriction = false
    )
    {
        winStart = 0;
        winEnd   = 0;
        var periodEnd = periodStart + EORZEA_PERIOD_REAL_SECONDS;

        if (weatherIDs.Length > 0)
        {
            if (territoryID == 0 || !Contains(weatherIDs, GetWeatherID(territoryID, periodStart)))
                return false;
        }

        if (previousWeatherIDs.Length > 0)
        {
            if (territoryID == 0 || !Contains(previousWeatherIDs, GetWeatherID(territoryID, periodStart - EORZEA_PERIOD_REAL_SECONDS)))
                return false;
        }

        if (ignoreTimeRestriction || (startHour <= 0f && endHour >= 24f))
        {
            winStart = periodStart;
            winEnd   = periodEnd;
            return winEnd > minEndUnixSeconds;
        }

        return TryIntersectPeriodWithEorzeaHours(periodStart, periodEnd, startHour, endHour, minEndUnixSeconds, out winStart, out winEnd);
    }

    public static FishingWindowStatus EvaluateFishingWindow
    (
        FishingWindowCondition condition,
        long                   nowUnixSeconds,
        int                    maxLookaheadPeriods = 96
    )
    {
        var primarySpot = condition.SpotIDs.Length > 0 ? condition.SpotIDs[0] : 0u;
        if (!condition.HasRestriction)
            return new(true, true, 0, EORZEA_DAY_REAL_SECONDS, primarySpot);

        uint territoryID = 0;
        for (var i = 0; i < condition.SpotIDs.Length; i++)
        {
            var spotID = condition.SpotIDs[i];
            var tid = SpotTerritoryBySpotID.GetOrAdd(spotID, ResolveSpotTerritory);
            if (tid != 0)
            {
                territoryID = tid;
                primarySpot = spotID;
                break;
            }
        }

        if (condition.HasWeatherRestriction && territoryID == 0)
            return new(false, false, 0, 0, primarySpot);

        var currentPeriodStart = (nowUnixSeconds / EORZEA_PERIOD_REAL_SECONDS) * EORZEA_PERIOD_REAL_SECONDS;
        for (var periodOffset = 0; periodOffset <= maxLookaheadPeriods; periodOffset++)
        {
            var periodStart = currentPeriodStart + periodOffset * EORZEA_PERIOD_REAL_SECONDS;
            if (!TryGetMatchingWindowInPeriod(
                    territoryID,
                    periodStart,
                    condition.StartHour,
                    condition.EndHour,
                    condition.WeatherIDs,
                    condition.PreviousWeatherIDs,
                    nowUnixSeconds,
                    out var winStart,
                    out var winEnd))
                continue;

            if (winStart <= nowUnixSeconds)
                return new(true, true, 0, winEnd - nowUnixSeconds, primarySpot);

            return new(true, false, winStart - nowUnixSeconds, winEnd - winStart, primarySpot);
        }

        return new(false, false, 0, 0, primarySpot);
    }

    public static void ExtractTimedNodeWindow
    (
        uint       gatheringPointID,
        out uint   hourMask,
        out string windowText
    )
    {
        hourMask = 0;
        windowText = string.Empty;
        if (!LuminaGetter.TryGetRow<GatheringPointTransient>(gatheringPointID, out var transient))
            return;

        var parts = new List<string>(3);
        if (transient.GatheringRarePopTimeTable.ValueNullable is { RowId: > 0 } popTable)
        {
            var count = Math.Min(popTable.StartTime.Count, popTable.Duration.Count);
            for (var i = 0; i < count; i++)
            {
                var startRaw = popTable.StartTime[i];
                var durRaw = popTable.Duration[i];
                if (startRaw == ushort.MaxValue || startRaw > 2400 || durRaw == 0)
                    continue;

                // 部分旧版未知采集点以 HHMM 格式将 2 小时持续时间编码为 160（1 小时 60 分）。
                var normalizedDur = durRaw == 160 ? 200 : durRaw;
                var startHour = (startRaw / 100) % 24;
                var durMinutes = (normalizedDur / 100) * 60 + (normalizedDur % 100);
                var durHours = Math.Clamp((durMinutes + 59) / 60, 1, 24);
                var endHour = (startHour + durHours) % 24;
                for (var h = 0; h < durHours; h++)
                    hourMask |= 1u << ((startHour + h) % 24);

                parts.Add(string.Create(CultureInfo.InvariantCulture, $"{startHour:00}:00-{endHour:00}:00"));
            }
        }
        else if (transient.EphemeralStartTime != ushort.MaxValue &&
                 transient.EphemeralEndTime != ushort.MaxValue &&
                 transient.EphemeralStartTime <= 2400 &&
                 transient.EphemeralEndTime <= 2400 &&
                 transient.EphemeralStartTime != transient.EphemeralEndTime)
        {
            var startHour = (transient.EphemeralStartTime / 100) % 24;
            var endHour = (transient.EphemeralEndTime / 100) % 24;
            var durHours = endHour > startHour ? endHour - startHour : (24 - startHour + endHour);
            for (var h = 0; h < durHours; h++)
                hourMask |= 1u << ((startHour + h) % 24);

            parts.Add(string.Create(CultureInfo.InvariantCulture, $"{startHour:00}:00-{endHour:00}:00"));
        }

        if (parts.Count > 0)
            windowText = string.Join(" / ", parts);
    }

    public static void EvaluateTimedNodeWindow
    (
        uint     hourMask,
        long     nowUnixSeconds,
        out bool isOpenNow,
        out long startsInSeconds
    )
    {
        if (hourMask == 0)
        {
            isOpenNow = true;
            startsInSeconds = 0;
            return;
        }

        var etHourDouble = GetEorzeaHour(nowUnixSeconds);
        var currentHour = (int)Math.Floor(etHourDouble) % 24;
        if ((hourMask & (1u << currentHour)) != 0)
        {
            isOpenNow = true;
            startsInSeconds = 0;
            return;
        }

        isOpenNow = false;
        for (var offset = 1; offset <= 24; offset++)
        {
            var candidateHour = (currentHour + offset) % 24;
            if ((hourMask & (1u << candidateHour)) == 0)
                continue;

            var deltaEtHours = offset - (etHourDouble - currentHour);
            startsInSeconds = Math.Max(1L, (long)Math.Ceiling(deltaEtHours * EORZEA_HOUR_REAL_SECONDS));
            return;
        }

        startsInSeconds = 0;
    }

    private static bool TryIntersectPeriodWithEorzeaHours
    (
        long     periodStart,
        long     periodEnd,
        float    startHour,
        float    endHour,
        long     minEndUnixSeconds,
        out long winStart,
        out long winEnd
    )
    {
        winStart = periodStart;
        winEnd   = periodEnd;
        if (startHour <= 0f && endHour >= 24f)
            return winEnd > minEndUnixSeconds;

        var dayStart = (periodStart / EORZEA_DAY_REAL_SECONDS) * EORZEA_DAY_REAL_SECONDS;
        if (startHour < endHour)
        {
            var s = dayStart + (long)Math.Round(startHour * EORZEA_HOUR_REAL_SECONDS);
            var e = dayStart + (long)Math.Round(endHour * EORZEA_HOUR_REAL_SECONDS);
            winStart = Math.Max(periodStart, s);
            winEnd   = Math.Min(periodEnd, e);
            return winEnd > winStart && winEnd > minEndUnixSeconds;
        }

        // 跨午夜时段（如 22:00 - 04:00），拆分为当日 [0, endHour) 与 [startHour, 24)
        var earlyEnd = dayStart + (long)Math.Round(endHour * EORZEA_HOUR_REAL_SECONDS);
        if (earlyEnd > periodStart)
        {
            var candidateEnd = Math.Min(periodEnd, earlyEnd);
            if (candidateEnd > periodStart && candidateEnd > minEndUnixSeconds)
            {
                winStart = periodStart;
                winEnd   = candidateEnd;
                return true;
            }
        }

        var lateStart = dayStart + (long)Math.Round(startHour * EORZEA_HOUR_REAL_SECONDS);
        if (lateStart < periodEnd)
        {
            var candidateStart = Math.Max(periodStart, lateStart);
            if (periodEnd > candidateStart && periodEnd > minEndUnixSeconds)
            {
                winStart = candidateStart;
                winEnd   = periodEnd;
                return true;
            }
        }

        return false;
    }

    private static bool Contains(ReadOnlySpan<uint> array, uint value)
    {
        for (var i = 0; i < array.Length; i++)
        {
            if (array[i] == value)
                return true;
        }

        return false;
    }

    private static (byte Rate, uint WeatherID)[] ResolveWeatherRates(uint territoryID)
    {
        if (!LuminaGetter.TryGetRow<TerritoryType>(territoryID, out var territory))
            return [];

        var rateRowID = territory.WeatherRate.RowId;
        if (rateRowID == 0 || !LuminaGetter.TryGetRow<WeatherRate>(rateRowID, out var weatherRate))
            return [];

        var count = Math.Min(weatherRate.Weather.Count, weatherRate.Rate.Count);
        var entries = new List<(byte Rate, uint WeatherID)>(count);
        for (var i = 0; i < count; i++)
        {
            var rate = weatherRate.Rate[i];
            var weatherID = weatherRate.Weather[i].RowId;
            if (rate == 0 || weatherID == 0)
                continue;
            entries.Add((rate, weatherID));
        }

        return entries.ToArray();
    }

    private static uint ResolveSpotTerritory(uint spotID) =>
        spotID != 0 && LuminaGetter.TryGetRow<FishingSpot>(spotID, out var spot)
            ? spot.TerritoryType.RowId
            : 0u;
}
