using Dalamud.Interface;
using OmenTools.OmenService;
using OmniToolbox.UI.Theme;

namespace OmniToolbox.UI.Controls;

public static class ZoneProfilePanel
{
    public static float MeasureLabelWidth(params ReadOnlySpan<string> labels)
    {
        var maxWidth = 0f;
        for (var index = 0; index < labels.Length; index++)
            maxWidth = MathF.Max(maxWidth, ImGui.CalcTextSize(labels[index]).X);
        return maxWidth + ImGui.GetStyle().CellPadding.X * 2f + OmniTheme.Scale(8f);
    }

    public static bool DrawSettingRow
    (
        string     tableID,
        string     label,
        float      labelWidth,
        Func<bool> drawControls,
        string     labelColumnID    = "##label",
        string     controlsColumnID = "##controls"
    )
    {
        using var row = ImRaii.Table(
            tableID,
            2,
            ImGuiTableFlags.SizingStretchProp | ImGuiTableFlags.NoPadOuterX);
        if (!row)
            return false;

        ImGui.TableSetupColumn(labelColumnID, ImGuiTableColumnFlags.WidthFixed, labelWidth);
        ImGui.TableSetupColumn(controlsColumnID, ImGuiTableColumnFlags.WidthStretch);

        ImGui.TableNextRow();
        ImGui.TableNextColumn();
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted(label);
        ImGui.TableNextColumn();
        return drawControls();
    }

    public static string FitComboPreview
    (
        string text,
        float  width
    )
    {
        var preview = text;
        for (var length = text.Length; length > 0 && OmniControls.MeasureCombo(preview).X > width;)
        {
            length--;
            if (length > 0 && char.IsHighSurrogate(text[length - 1]))
                length--;
            preview = length == 0 ? string.Empty : text[..length] + "…";
        }

        return preview;
    }
}

public sealed class ZoneProfilePanel<TProfile>
(
    int                          firstProfileID,
    string                       profileComboID,
    string                       renamePopupID,
    string                       zoneSearchID,
    string                       territoryTableID,
    Func<TProfile, int>          getProfileID,
    Func<TProfile, string>       getRawProfileName,
    Action<TProfile, string>     setProfileName,
    Func<int, string, TProfile>  createProfile
)
{
    private readonly List<TerritoryOption> visibleTerritories = [];
    private readonly List<uint>            visibleZoneOrder   = [];
    private string                         search             = string.Empty;
    private string                         visibleQuery       = string.Empty;
    private string                         profileNameBuffer  = string.Empty;
    private long                           visibleCacheRevision = -1;
    private bool                           visibleCacheValid;

    public bool DrawProfileSelector
    (
        List<TProfile>        profiles,
        Dictionary<uint, int> zoneProfiles,
        ref int               activeProfileID,
        float                 comboWidth,
        string                nameFormat,
        string                renameTitle,
        string                renameLabel,
        string?               defaultProfileName = null,
        bool                  lockDefaultProfile = false
    )
    {
        var selectedProfile = GetProfile(profiles, activeProfileID);
        var actionSize = new Vector2(ImGui.GetFrameHeight());
        var changed = false;

        var selectedName = GetProfileName(selectedProfile, nameFormat, defaultProfileName);
        var selectedPreview = ZoneProfilePanel.FitComboPreview(selectedName, comboWidth);
        using (var combo = OmniControls.Combo(profileComboID, selectedPreview, comboWidth))
        {
            if (combo)
            {
                foreach (var profile in profiles)
                {
                    var profileID = getProfileID(profile);
                    using var id = ImRaii.PushId(profileID);
                    var isSelected = profileID == activeProfileID;
                    if (OmniControls.RoundedSelectable(GetProfileName(profile, nameFormat, defaultProfileName), isSelected) && !isSelected)
                    {
                        activeProfileID = profileID;
                        changed = true;
                    }
                }
            }
        }
        if (selectedPreview != selectedName)
            OmniControls.HelpTooltip(selectedName);

        ImGui.SameLine();
        if (OmniControls.IconButton("##addProfile", FontAwesomeIcon.Plus, false, actionSize, OmniLoc.Get("Common.Add")))
        {
            var nextID = profiles.Max(getProfileID) + 1;
            var profile = createProfile(nextID, NextProfileName(profiles, nameFormat, defaultProfileName));
            profiles.Add(profile);
            activeProfileID = nextID;
            changed = true;
        }

        var isDefaultLocked = lockDefaultProfile && activeProfileID == firstProfileID;
        ImGui.SameLine();
        using (ImRaii.Disabled(isDefaultLocked))
        {
            if (OmniControls.IconButton("##editProfile", FontAwesomeIcon.Edit, false, actionSize, OmniLoc.Get("Common.Edit")) &&
                !isDefaultLocked)
            {
                profileNameBuffer = GetProfileName(selectedProfile, nameFormat, defaultProfileName);
                ImGui.OpenPopup(renamePopupID);
            }
        }

        ImGui.SameLine();
        using (ImRaii.Disabled(activeProfileID == firstProfileID))
        {
            if (OmniControls.IconButton("##deleteProfile", FontAwesomeIcon.TrashAlt, false, actionSize,
                    OmniLoc.Get("Common.Delete")) && activeProfileID != firstProfileID)
            {
                DeleteProfile(profiles, zoneProfiles, activeProfileID);
                activeProfileID = firstProfileID;
                changed = true;
            }
        }

        var currentActiveID = activeProfileID;
        if (OmniControls.NameEditPopup(
                renamePopupID,
                renameTitle,
                renameLabel,
                ref profileNameBuffer,
                64,
                name => !profiles.Any(profile => getProfileID(profile) != currentActiveID &&
                    string.Equals(GetProfileName(profile, nameFormat, defaultProfileName), name, StringComparison.OrdinalIgnoreCase))))
        {
            if (!isDefaultLocked)
            {
                setProfileName(selectedProfile, profileNameBuffer);
                changed = true;
            }
        }

        return changed;
    }

    public bool DrawZones
    (
        IReadOnlyList<TProfile> profiles,
        Dictionary<uint, int>   zoneProfiles,
        List<uint>              zoneOrder,
        int                     activeProfileID,
        string                  nameFormat,
        string                  profileColumnTitle,
        string?                 defaultProfileName = null
    )
    {
        var changed = false;
        if (OmniControls.CollapsingHeader(
                string.Format(OmniLoc.Get("Common.TerritorySelector.Title"), zoneProfiles.Count),
                ImGuiTreeNodeFlags.DefaultOpen | ImGuiTreeNodeFlags.SpanAvailWidth))
        {
            var currentTerritoryID = GameState.IsLoggedIn ? GameState.TerritoryType : 0;
            var addCurrentWidth = OmniControls.CompactButtonSize(
                OmniLoc.Get("Common.TerritorySelector.AddCurrent")).X;
            var searchWidth = MathF.Max(
                1f,
                ImGui.GetContentRegionAvail().X - addCurrentWidth - ImGui.GetStyle().ItemSpacing.X);
            OmniControls.InputTextWithHint(
                zoneSearchID,
                OmniLoc.Get("Common.TerritorySelector.SearchHint"),
                ref search,
                128,
                searchWidth);
            ImGui.SameLine();
            using (ImRaii.Disabled(currentTerritoryID == 0 || zoneProfiles.ContainsKey(currentTerritoryID)))
            {
                if (OmniControls.SmallButton(
                        OmniLoc.Get("Common.TerritorySelector.AddCurrent"),
                        false))
                {
                    AddZone(profiles, zoneProfiles, zoneOrder, currentTerritoryID, activeProfileID);
                    changed = true;
                }
            }

            changed |= DrawTerritorySelection(
                profiles,
                zoneProfiles,
                zoneOrder,
                activeProfileID,
                nameFormat,
                profileColumnTitle,
                defaultProfileName);
        }

        return changed;
    }

    public void AddZone
    (
        IReadOnlyList<TProfile> profiles,
        Dictionary<uint, int>   zoneProfiles,
        List<uint>              zoneOrder,
        uint                    territoryID,
        int                     profileID
    )
    {
        if (territoryID == 0 || zoneProfiles.ContainsKey(territoryID))
            return;

        zoneProfiles[territoryID] = HasProfile(profiles, profileID) ? profileID : firstProfileID;
        zoneOrder.Add(territoryID);
        visibleCacheValid = false;
    }

    public void RemoveZone
    (
        Dictionary<uint, int> zoneProfiles,
        List<uint>            zoneOrder,
        uint                  territoryID
    )
    {
        zoneProfiles.Remove(territoryID);
        zoneOrder.Remove(territoryID);
        visibleCacheValid = false;
    }

    public void DeleteProfile
    (
        List<TProfile>        profiles,
        Dictionary<uint, int> zoneProfiles,
        int                   profileID
    )
    {
        if (profileID == firstProfileID)
            return;

        profiles.RemoveAll(profile => getProfileID(profile) == profileID);
        foreach (var territoryID in zoneProfiles.Keys.ToArray())
            if (zoneProfiles[territoryID] == profileID)
                zoneProfiles[territoryID] = firstProfileID;
    }

    public string NextProfileName
    (
        IReadOnlyList<TProfile> profiles,
        string                  nameFormat,
        string?                 defaultProfileName = null
    )
    {
        for (var number = 1;; number++)
        {
            var name = string.Format(nameFormat, number);
            if (!profiles.Any(profile =>
                    string.Equals(GetProfileName(profile, nameFormat, defaultProfileName), name, StringComparison.OrdinalIgnoreCase)))
                return name;
        }
    }

    public string GetProfileName
    (
        TProfile profile,
        string   nameFormat,
        string?  defaultProfileName = null
    )
    {
        var profileID = getProfileID(profile);
        if (profileID == firstProfileID && !string.IsNullOrEmpty(defaultProfileName))
            return defaultProfileName;

        var rawName = getRawProfileName(profile);
        return rawName.Length == 0
            ? string.Format(nameFormat, profileID)
            : rawName;
    }

    private bool DrawTerritorySelection
    (
        IReadOnlyList<TProfile> profiles,
        Dictionary<uint, int>   zoneProfiles,
        List<uint>              zoneOrder,
        int                     activeProfileID,
        string                  nameFormat,
        string                  profileColumnTitle,
        string?                 defaultProfileName
    )
    {
        var options = GetVisibleTerritories(zoneOrder);
        if (options.Count == 0)
        {
            ImGui.TextDisabled(OmniLoc.Get("Common.TerritorySelector.NoMatches"));
            return false;
        }

        var changed = false;
        var checkWidth = OmniControls.MeasureCheckbox(string.Empty).X;
        var idWidth = OmniControls.MeasureInput("65535", OmniTheme.Scale(74f)).X;
        var profileWidth = OmniTheme.Scale(180f);
        var rowHeight = MathF.Max(ImGui.GetFrameHeight(), checkWidth);
        var headerHeight = MathF.Max(OmniTheme.SmallButtonSize().Y, ImGui.GetFrameHeight());
        var rowStride = rowHeight + ImGui.GetStyle().CellPadding.Y * 2f;
        var headerBlock = headerHeight + ImGui.GetStyle().CellPadding.Y * 2f + OmniTheme.BorderThickness() * 2f;
        var tableHeight = OmniControls.AdaptiveInlineTableHeight(
            headerBlock + rowStride * Math.Max(options.Count, 1),
            headerBlock + rowStride * 4f);
        using var table = ImRaii.Table(
            territoryTableID,
            5,
            ImGuiTableFlags.Borders | ImGuiTableFlags.RowBg | ImGuiTableFlags.ScrollY |
            ImGuiTableFlags.SizingStretchProp,
            new Vector2(0f, tableHeight));
        if (!table)
            return false;

        ImGui.TableSetupColumn("##select", ImGuiTableColumnFlags.WidthFixed, checkWidth);
        ImGui.TableSetupColumn(OmniLoc.Get("Common.TerritorySelector.Column.Map"), ImGuiTableColumnFlags.WidthStretch, 1.3f);
        ImGui.TableSetupColumn(OmniLoc.Get("Common.TerritorySelector.Column.Region"), ImGuiTableColumnFlags.WidthStretch, 1f);
        ImGui.TableSetupColumn(OmniLoc.Get("Common.TerritorySelector.Column.Id"), ImGuiTableColumnFlags.WidthFixed, idWidth);
        ImGui.TableSetupColumn(profileColumnTitle, ImGuiTableColumnFlags.WidthFixed, profileWidth);
        ImGui.TableSetupScrollFreeze(0, 1);
        OmniControls.BeginTableHeaderRow();

        ImGui.TableNextColumn();
        OmniControls.CenterTableItem(new Vector2(checkWidth), OmniTheme.SmallButtonSize().Y);
        var allSelected = options.All(option => zoneProfiles.ContainsKey(option.ID));
        if (OmniControls.Checkbox("##selectAllTerritories", ref allSelected))
        {
            foreach (var option in options)
            {
                if (allSelected)
                    AddZone(profiles, zoneProfiles, zoneOrder, option.ID, activeProfileID);
                else
                    RemoveZone(zoneProfiles, zoneOrder, option.ID);
            }

            changed = true;
        }

        OmniControls.TableHeader(OmniLoc.Get("Common.TerritorySelector.Column.Map"));
        OmniControls.TableHeader(OmniLoc.Get("Common.TerritorySelector.Column.Region"));
        OmniControls.TableHeader(OmniLoc.Get("Common.TerritorySelector.Column.Id"));
        OmniControls.TableHeader(profileColumnTitle);

        var clipper = ImGui.ImGuiListClipper();
        clipper.Begin(options.Count, rowHeight + ImGui.GetStyle().CellPadding.Y * 2f);
        while (clipper.Step())
        {
            for (var index = clipper.DisplayStart; index < clipper.DisplayEnd; index++)
            {
                var option = options[index];
                ImGui.TableNextRow();
                using var idScope = ImRaii.PushId((int)option.ID);

                ImGui.TableNextColumn();
                OmniControls.CenterTableItem(new Vector2(checkWidth), rowHeight);
                var selected = zoneProfiles.ContainsKey(option.ID);
                if (OmniControls.Checkbox("##selected", ref selected))
                {
                    if (selected)
                        AddZone(profiles, zoneProfiles, zoneOrder, option.ID, activeProfileID);
                    else
                        RemoveZone(zoneProfiles, zoneOrder, option.ID);
                    changed = true;
                }

                ImGui.TableNextColumn();
                OmniControls.TableTextCentered(option.Name, rowHeight);
                ImGui.TableNextColumn();
                OmniControls.TableTextCentered(
                    option.Region,
                    rowHeight,
                    ImGui.GetStyle().Colors[(int)ImGuiCol.TextDisabled]);
                ImGui.TableNextColumn();
                OmniControls.TableTextCentered(option.IDText, rowHeight);
                ImGui.TableNextColumn();

                if (!zoneProfiles.TryGetValue(option.ID, out var profileID))
                {
                    OmniControls.TableTextCentered("-", rowHeight, ImGui.GetStyle().Colors[(int)ImGuiCol.TextDisabled]);
                    continue;
                }

                var profile = GetProfile(profiles, profileID);
                var profileName = GetProfileName(profile, nameFormat, defaultProfileName);
                var profilePreview = ZoneProfilePanel.FitComboPreview(profileName, profileWidth);
                using var combo = OmniControls.Combo("##profile", profilePreview, profileWidth);
                if (!combo)
                {
                    if (profilePreview != profileName)
                        OmniControls.HelpTooltip(profileName);
                    continue;
                }

                foreach (var candidate in profiles)
                {
                    var candidateID = getProfileID(candidate);
                    using var profileScope = ImRaii.PushId(candidateID);
                    var isSelected = candidateID == profileID;
                    if (!OmniControls.RoundedSelectable(GetProfileName(candidate, nameFormat, defaultProfileName), isSelected) || isSelected)
                        continue;
                    zoneProfiles[option.ID] = candidateID;
                    changed = true;
                    break;
                }
            }
        }

        clipper.Destroy();
        return changed;
    }

    private IReadOnlyList<TerritoryOption> GetVisibleTerritories(IReadOnlyList<uint> zoneOrder)
    {
        // 读取 Count 先触发语言切换后的目录刷新，再比对 CacheRevision 以避免残留旧语言缓存。
        _ = TerritoryCatalog.Count;
        var trimmedQuery = search.Trim();
        var catalogRevision = TerritoryCatalog.CacheRevision;
        if (visibleCacheValid &&
            visibleCacheRevision == catalogRevision &&
            string.Equals(trimmedQuery, visibleQuery, StringComparison.Ordinal) &&
            visibleZoneOrder.SequenceEqual(zoneOrder))
            return visibleTerritories;

        visibleQuery         = trimmedQuery;
        visibleCacheRevision = catalogRevision;
        visibleZoneOrder.Clear();
        visibleZoneOrder.AddRange(zoneOrder);
        TerritoryCatalog.GetVisibleTerritories(trimmedQuery, zoneOrder, visibleTerritories);
        visibleCacheValid = true;
        return visibleTerritories;
    }

    private TProfile GetProfile
    (
        IReadOnlyList<TProfile> profiles,
        int                     profileID
    )
    {
        TProfile? fallback = default;
        var hasFallback = false;
        for (var index = 0; index < profiles.Count; index++)
        {
            var profile = profiles[index];
            var id = getProfileID(profile);
            if (id == profileID)
                return profile;
            if (id == firstProfileID && !hasFallback)
            {
                fallback    = profile;
                hasFallback = true;
            }
        }

        return hasFallback ? fallback! : profiles[0];
    }

    private bool HasProfile
    (
        IReadOnlyList<TProfile> profiles,
        int                     profileID
    )
    {
        for (var index = 0; index < profiles.Count; index++)
            if (getProfileID(profiles[index]) == profileID)
                return true;
        return false;
    }
}
