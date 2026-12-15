using System.Globalization;
using OmniToolbox.Data;

namespace OmniToolbox.Items;

public sealed class ItemPatchMap
{
    private readonly ItemPatchRow[]                ranges;
    private readonly Dictionary<uint, decimal>?    overrides;

    public ItemPatchMap() : this(null) { }

    internal ItemPatchMap(GameDataSnapshot? snapshot)
    {
        var catalog = snapshot?.GetItemCatalog() ?? EmbeddedData.GetItemCatalog();
        var sortedRanges = new ItemPatchRow[catalog.PatchRanges.Length];
        Array.Copy(catalog.PatchRanges, sortedRanges, sortedRanges.Length);
        Array.Sort(sortedRanges, static (left, right) => left.StartItemID.CompareTo(right.StartItemID));
        ranges = sortedRanges;

        var wikiItems = snapshot?.GetWikiItems() ?? EmbeddedData.GetWikiItems();
        Dictionary<uint, decimal>? patchOverrides = null;
        foreach (var row in wikiItems.Patches)
        {
            if (row.Patch <= 0)
            {
                continue;
            }

            if (row.Patch != GetFromRanges(ranges, row.ItemID))
            {
                (patchOverrides ??= [])[row.ItemID] = row.Patch;
            }
            else
            {
                patchOverrides?.Remove(row.ItemID);
            }
        }

        overrides = patchOverrides;
    }

    public static string Format(decimal patch) => patch.ToString("0.0#", CultureInfo.InvariantCulture);

    public decimal Get(uint itemID) =>
        overrides is not null && overrides.TryGetValue(itemID, out var patch)
            ? patch
            : GetFromRanges(ranges, itemID);

    private static decimal GetFromRanges(ItemPatchRow[] ranges, uint itemID)
    {
        var low = 0;
        var high = ranges.Length - 1;
        while (low <= high)
        {
            var mid = low + ((high - low) >> 1);
            var range = ranges[mid];
            if (itemID < range.StartItemID)
            {
                high = mid - 1;
            }
            else if (itemID > range.EndItemID)
            {
                low = mid + 1;
            }
            else
            {
                return range.Patch;
            }
        }

        return 0m;
    }
}
