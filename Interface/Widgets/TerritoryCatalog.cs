using System.Globalization;
using Lumina.Excel.Sheets;
using OmenTools.Interop.Game.Lumina;
using TreeTools.Text;

namespace OmniToolbox.UI.Controls;

public readonly record struct TerritoryOption
(
    uint   ID,
    string Name,
    string Region,
    string SearchText
)
{
    public string IDText { get; } = ID.ToString(CultureInfo.InvariantCulture);
}

public static class TerritoryCatalog
{
    private static readonly List<TerritoryOption> Options   = [];
    private static readonly HashSet<uint>         OptionIDs = [];

    private static bool loaded;
    private static long loadedLocalizationRevision = -1;
    private static long cacheRevision;

    public static long CacheRevision => cacheRevision;

    public static int Count
    {
        get
        {
            EnsureLoaded();
            return Options.Count;
        }
    }

    public static IReadOnlyList<TerritoryOption> GetOptions()
    {
        EnsureLoaded();
        return Options;
    }

    public static bool Contains(uint territoryID)
    {
        EnsureLoaded();
        return OptionIDs.Contains(territoryID);
    }

    public static string BuildRegionText
    (
        string regionName,
        string zoneName
    )
    {
        regionName = regionName.Trim();
        zoneName   = zoneName.Trim();
        if (regionName.Length == 0)
            return zoneName;

        return zoneName.Length == 0 || string.Equals(regionName, zoneName, StringComparison.Ordinal)
            ? regionName
            : $"{regionName} / {zoneName}";
    }

    public static void Filter
    (
        string                query,
        List<TerritoryOption> destination
    )
    {
        ArgumentNullException.ThrowIfNull(destination);
        EnsureLoaded();
        destination.Clear();

        var trimmed = query.Trim();
        var exactID = uint.TryParse(trimmed, NumberStyles.None, CultureInfo.InvariantCulture, out var parsedID)
            ? parsedID
            : 0u;
        foreach (var option in Options)
        {
            if (exactID != 0
                ? option.ID != exactID
                : trimmed.Length > 0 && !option.SearchText.Contains(trimmed, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            destination.Add(option);
        }
    }

    public static void GetVisibleTerritories
    (
        string                query,
        IReadOnlySet<uint>    selectedTerritoryIDs,
        List<TerritoryOption> destination
    )
    {
        ArgumentNullException.ThrowIfNull(selectedTerritoryIDs);
        Filter(query, destination);
        destination.Sort((left, right) =>
        {
            var selectedComparison = selectedTerritoryIDs.Contains(right.ID)
                .CompareTo(selectedTerritoryIDs.Contains(left.ID));
            return selectedComparison != 0 ? selectedComparison : left.ID.CompareTo(right.ID);
        });
    }

    public static List<TerritoryOption> GetVisibleTerritories
    (
        string             query,
        IReadOnlySet<uint> selectedTerritoryIDs
    )
    {
        List<TerritoryOption> result = [];
        GetVisibleTerritories(query, selectedTerritoryIDs, result);
        return result;
    }

    public static void GetVisibleTerritories
    (
        string                query,
        IReadOnlyList<uint>   orderedTerritoryIDs,
        List<TerritoryOption> destination
    )
    {
        ArgumentNullException.ThrowIfNull(orderedTerritoryIDs);
        Filter(query, destination);

        var order = new Dictionary<uint, int>(orderedTerritoryIDs.Count);
        for (var index = 0; index < orderedTerritoryIDs.Count; index++)
            order.TryAdd(orderedTerritoryIDs[index], index);

        destination.Sort((left, right) =>
        {
            var leftConfigured = order.TryGetValue(left.ID, out var leftOrder);
            var rightConfigured = order.TryGetValue(right.ID, out var rightOrder);
            if (leftConfigured != rightConfigured)
                return leftConfigured ? -1 : 1;
            return leftConfigured ? leftOrder.CompareTo(rightOrder) : left.ID.CompareTo(right.ID);
        });
    }

    public static List<TerritoryOption> GetVisibleTerritories
    (
        string              query,
        IReadOnlyList<uint> orderedTerritoryIDs
    )
    {
        List<TerritoryOption> result = [];
        GetVisibleTerritories(query, orderedTerritoryIDs, result);
        return result;
    }

    public static void ClearCache()
    {
        Options.Clear();
        OptionIDs.Clear();
        loaded                     = false;
        loadedLocalizationRevision = -1;
        cacheRevision++;
    }

    private static void EnsureLoaded()
    {
        var localizationRevision = OmniLoc.Revision;
        if (loaded && loadedLocalizationRevision == localizationRevision)
            return;

        Options.Clear();
        OptionIDs.Clear();
        loaded                     = true;
        loadedLocalizationRevision = localizationRevision;
        cacheRevision++;

        foreach (var territory in LuminaGetter.Get<TerritoryType>())
        {
            if (territory.RowId == 0)
                continue;

            var name = territory.PlaceName.ValueNullable?.Name.ToString().Trim();
            if (string.IsNullOrWhiteSpace(name))
                name = territory.Name.ToString().Trim();
            if (string.IsNullOrWhiteSpace(name))
                continue;

            var regionName = territory.PlaceNameRegion.ValueNullable?.Name.ToString() ?? string.Empty;
            var zoneName = territory.PlaceNameZone.ValueNullable?.Name.ToString() ?? string.Empty;
            var region = BuildRegionText(regionName, zoneName);
            Options.Add(new(
                territory.RowId,
                name,
                region,
                SearchText.Build(
                    territory.RowId.ToString(CultureInfo.InvariantCulture),
                    name,
                    territory.Name.ToString(),
                    region,
                    regionName,
                    zoneName,
                    territory.ContentFinderCondition.ValueNullable?.Name.ToString() ?? string.Empty)));
            OptionIDs.Add(territory.RowId);
        }

        Options.Sort(static (left, right) => left.ID.CompareTo(right.ID));
    }
}
