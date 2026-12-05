using OmenTools.Interop.Game.Lumina;
using OmniToolbox.Config;
using OmniToolbox.Items;
using OmniToolbox.UI.Theme;

namespace OmniToolbox.UI.Controls;

public sealed class ProtectedItemExclusionEditor
{
    private readonly HashSet<uint>   displayedCustomItems   = [];
    private readonly HashSet<uint>   displayedDisabledItems = [];
    private int                      customItemIDInput;
    private string                   excludedItemSearch     = string.Empty;
    private ItemSelectionTableRow[]  excludedRows           = [];
    private string?                  displayedSearch;
    private long                     localizationRevision   = -1;

    public bool DrawAddControl
    (
        ProtectedItemExclusionConfig config,
        string                       idPrefix
    )
    {
        var changed = false;
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted(OmniLoc.Get("Feature.AutoGCSeal.CustomExcludeId"));
        var inputWidth = OmniControls.MeasureInput("2,147,483,647", OmniTheme.Scale(110f)).X;
        OmniControls.SameLineOrWrap(inputWidth);
        if (OmniControls.InputInt($"##{idPrefix}CustomExclude", ref customItemIDInput, inputWidth) && customItemIDInput < 0)
        {
            customItemIDInput = 0;
        }

        var addLabel = OmniLoc.Get("Feature.AutoGCSeal.Add");
        OmniControls.SameLineOrWrap(OmniControls.CompactButtonSize(addLabel).X);
        if (OmniControls.SmallButton($"{addLabel}##{idPrefix}Add", false) &&
            ProtectedItemExclusions.AddCustomItem(config, (uint)Math.Max(0, customItemIDInput)))
        {
            changed = true;
        }

        return changed;
    }

    public bool DrawTable
    (
        ProtectedItemExclusionConfig config,
        string                       idPrefix
    )
    {
        ImGui.Dummy(new Vector2(0f, OmniTheme.Scale(6f)));
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted(OmniLoc.Get("Feature.AutoGCSeal.ExcludedItems"));
        ImGui.SameLine();
        OmniControls.InputTextWithHint(
            $"##{idPrefix}ExcludedSearch",
            OmniLoc.Get("Feature.AutoGCSeal.SearchExcludedItems"),
            ref excludedItemSearch,
            128,
            MathF.Max(1f, ImGui.GetContentRegionAvail().X));

        if (displayedSearch != excludedItemSearch || localizationRevision != OmniLoc.Revision ||
            !displayedCustomItems.SetEquals(config.CustomExcludedItemIDs) ||
            !displayedDisabledItems.SetEquals(config.DisabledExcludedItemIDs))
        {
            displayedSearch      = excludedItemSearch;
            localizationRevision = OmniLoc.Revision;
            displayedCustomItems.Clear();
            displayedCustomItems.UnionWith(config.CustomExcludedItemIDs);
            displayedDisabledItems.Clear();
            displayedDisabledItems.UnionWith(config.DisabledExcludedItemIDs);

            var customItemIDs = new uint[config.CustomExcludedItemIDs.Count];
            config.CustomExcludedItemIDs.CopyTo(customItemIDs);
            Array.Sort(customItemIDs);
            var defaultItemIDs = ProtectedItemExclusions.DefaultItemIDs;
            var nextRows = new ItemSelectionTableRow[customItemIDs.Length + defaultItemIDs.Count];
            for (var index = 0; index < customItemIDs.Length; index++)
            {
                nextRows[index] = new(
                    customItemIDs[index],
                    !config.DisabledExcludedItemIDs.Contains(customItemIDs[index]),
                    true);
            }

            for (var index = 0; index < defaultItemIDs.Count; index++)
            {
                nextRows[customItemIDs.Length + index] = new(
                    defaultItemIDs[index],
                    !config.DisabledExcludedItemIDs.Contains(defaultItemIDs[index]),
                    false);
            }

            var search = excludedItemSearch.Trim();
            if (search.Length != 0)
            {
                nextRows = Array.FindAll(nextRows, row =>
                    row.ItemID.ToString().Contains(search, StringComparison.OrdinalIgnoreCase) ||
                    LuminaWrapper.GetItemName(row.ItemID).Contains(search, StringComparison.OrdinalIgnoreCase));
            }

            excludedRows = nextRows;
        }

        var rows = excludedRows;
        var change = ItemSelectionTable.Draw($"{idPrefix}ExcludedItems", rows);
        var changed = false;
        switch (change.Action)
        {
            case ItemSelectionTableAction.SetAll:
                foreach (var row in rows)
                {
                    if (change.Enabled)
                    {
                        changed |= config.DisabledExcludedItemIDs.Remove(row.ItemID);
                    }
                    else
                    {
                        changed |= config.DisabledExcludedItemIDs.Add(row.ItemID);
                    }
                }

                break;
            case ItemSelectionTableAction.SetItem:
                changed = change.Enabled
                    ? config.DisabledExcludedItemIDs.Remove(change.ItemID)
                    : config.DisabledExcludedItemIDs.Add(change.ItemID);
                break;
            case ItemSelectionTableAction.Delete:
                config.DisabledExcludedItemIDs.Remove(change.ItemID);
                changed = config.CustomExcludedItemIDs.Remove(change.ItemID);
                break;
        }

        if (changed)
        {
            ProtectedItemExclusions.MarkChanged(config);
        }

        return changed;
    }
}
