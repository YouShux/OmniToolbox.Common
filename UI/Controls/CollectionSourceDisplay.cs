using System.Collections.Frozen;
using Dalamud.Interface;
using Dalamud.Interface.Textures;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using Lumina.Excel.Sheets;
using OmenTools.Extensions;
using OmenTools.Info.Game.Enums;
using OmenTools.Interop.Game.Helpers;
using OmenTools.Interop.Game.Lumina;
using OmniToolbox.Collections;
using OmniToolbox.UI.Theme;
using OmniToolbox.UI.Widgets;

namespace OmniToolbox.UI.Controls;

public static unsafe class CollectionSourceDisplay
{
    private static readonly FrozenDictionary<CollectionSourceCategory, uint> SourceIconIDs = new Dictionary<CollectionSourceCategory, uint>
    {
        [CollectionSourceCategory.Achievement] = 65059,
        [CollectionSourceCategory.Container] = 60913,
        [CollectionSourceCategory.Crafting] = 61816,
        [CollectionSourceCategory.Duty] = 61801,
        [CollectionSourceCategory.Event] = 61766,
        [CollectionSourceCategory.MogStation] = 61393,
        [CollectionSourceCategory.PvP] = 61806,
        [CollectionSourceCategory.Quest] = 71021,
        [CollectionSourceCategory.Submarine] = 61821,
        [CollectionSourceCategory.Shop] = 61758,
        [CollectionSourceCategory.NPCBattle] = 71101,
        [CollectionSourceCategory.Other] = 61834,
        [CollectionSourceCategory.Gil] = 65002,
        [CollectionSourceCategory.Scrips] = 65073,
        [CollectionSourceCategory.Tomestones] = 65023,
        [CollectionSourceCategory.CompanySeals] = 61812,
        [CollectionSourceCategory.MGP] = 65025,
        [CollectionSourceCategory.TheHunt] = 61819,
        [CollectionSourceCategory.Fate] = 61809,
        [CollectionSourceCategory.DeepDungeon] = 61824,
        [CollectionSourceCategory.BeastTribes] = 61814,
        [CollectionSourceCategory.TreasureHunts] = 61808,
        [CollectionSourceCategory.RestorationZone] = 61852,
        [CollectionSourceCategory.FieldOperations] = 61837,
        [CollectionSourceCategory.IslandSanctuary] = 61847,
        [CollectionSourceCategory.MonsterDrop] = 61842,
        [CollectionSourceCategory.Gathering] = 61815,
        [CollectionSourceCategory.Desynthesis] = 120,
        [CollectionSourceCategory.Reduction] = 121,
        [CollectionSourceCategory.RetainerVenture] = 61818,
        [CollectionSourceCategory.Levequest] = 61811,
        [CollectionSourceCategory.Gardening] = 27468,
        [CollectionSourceCategory.WondrousTails] = 61825
    }.ToFrozenDictionary();

    public static uint GetIconID
    (
        CollectionSource source,
        uint             targetItemID = 0
    )
    {
        uint iconID = source.Category switch
        {
            CollectionSourceCategory.Crafting => GetCraftingSourceIconID(source, targetItemID),
            _ when source.SourceID == 0 => 0,
            CollectionSourceCategory.Quest when
                LuminaGetter.TryGetRow<Quest>(source.SourceID, out var quest) &&
                quest.EventIconType.ValueNullable is { MapIconAvailable: > 0 } eventIcons =>
                eventIcons.MapIconAvailable + (eventIcons.IconRange > 1 ? 1U : 0U),
            CollectionSourceCategory.Achievement when
                LuminaGetter.TryGetRow<Achievement>(source.SourceID, out var achievement) => achievement.Icon,
            CollectionSourceCategory.Container when
                LuminaGetter.TryGetRow<Item>(source.SourceID, out var sourceItem) => sourceItem.Icon,
            CollectionSourceCategory.TreasureHunts => GetTreasureSourceIconID(source.SourceID),
            CollectionSourceCategory.Fate when
                LuminaGetter.TryGetRow<Fate>(source.SourceID, out var fate) => fate.Icon,
            CollectionSourceCategory.Duty => GetDutySourceIconID(source),
            _ => 0
        };
        return iconID != 0 ? iconID : SourceIconIDs.GetValueOrDefault(source.Category);
    }

    public static string GetDisplayText(CollectionSource source) =>
        source.Description.Length == 0
            ? GetLabel(source.Category)
            : source.Detail.Length == 0
                ? source.Description
                : string.Format(OmniLoc.Get("Collection.Source.DescriptionDetail"), source.Description, source.Detail);

    public static string GetLabel(CollectionSourceCategory category) => OmniLoc.Get(category switch
    {
        CollectionSourceCategory.Achievement => "Collection.Source.Achievement",
        CollectionSourceCategory.Container => "Collection.Source.Container",
        CollectionSourceCategory.Crafting => "Collection.Source.Crafting",
        CollectionSourceCategory.Duty => "Collection.Source.Duty",
        CollectionSourceCategory.Event => "Collection.Source.Event",
        CollectionSourceCategory.MogStation => "Collection.Source.MogStation",
        CollectionSourceCategory.PvP => "Collection.Source.PvP",
        CollectionSourceCategory.Quest => "Collection.Source.Quest",
        CollectionSourceCategory.Submarine => "Collection.Source.Submarine",
        CollectionSourceCategory.Shop => "Collection.Source.Shop",
        CollectionSourceCategory.NPCBattle => "Collection.Source.NPCBattle",
        CollectionSourceCategory.Other => "Collection.Source.Other",
        CollectionSourceCategory.Gil => "Collection.Source.Gil",
        CollectionSourceCategory.Scrips => "Collection.Source.Scrips",
        CollectionSourceCategory.Tomestones => "Collection.Source.Tomestones",
        CollectionSourceCategory.CompanySeals => "Collection.Source.CompanySeals",
        CollectionSourceCategory.MGP => "Collection.Source.MGP",
        CollectionSourceCategory.TheHunt => "Collection.Source.TheHunt",
        CollectionSourceCategory.Fate => "Collection.Source.Fate",
        CollectionSourceCategory.DeepDungeon => "Collection.Source.DeepDungeon",
        CollectionSourceCategory.BeastTribes => "Collection.Source.BeastTribes",
        CollectionSourceCategory.TreasureHunts => "Collection.Source.TreasureHunts",
        CollectionSourceCategory.RestorationZone => "Collection.Source.RestorationZone",
        CollectionSourceCategory.FieldOperations => "Collection.Source.FieldOperations",
        CollectionSourceCategory.IslandSanctuary => "Collection.Source.IslandSanctuary",
        CollectionSourceCategory.MonsterDrop => "Collection.Source.MonsterDrop",
        CollectionSourceCategory.Gathering => "Collection.Source.Gathering",
        CollectionSourceCategory.Desynthesis => "Collection.Source.Desynthesis",
        CollectionSourceCategory.Reduction => "Collection.Source.Reduction",
        CollectionSourceCategory.RetainerVenture => "Collection.Source.RetainerVenture",
        CollectionSourceCategory.Levequest => "Collection.Source.Levequest",
        CollectionSourceCategory.Gardening => "Collection.Source.Gardening",
        CollectionSourceCategory.WondrousTails => "Collection.Source.WondrousTails",
        _ => throw new ArgumentOutOfRangeException(nameof(category), category, null)
    });

    public static bool CanOpenDirect
    (
        CollectionSource source,
        uint?            targetItemID = null
    ) =>
        source.Location.HasValue ||
        source.MapTerritoryID != 0 ||
        source.SourceID != 0 && source.Category is
            CollectionSourceCategory.Achievement or
            CollectionSourceCategory.Crafting or
            CollectionSourceCategory.Duty or
            CollectionSourceCategory.Quest ||
        source.Category == CollectionSourceCategory.Crafting &&
        (source.TargetItemID != 0 || targetItemID.HasValue);

    public static bool TryOpenDirect
    (
        string                      targetName,
        CollectionSource            source,
        uint?                       targetItemID = null,
        Func<uint, Vector3, bool>?  teleportToNearest = null,
        Func<uint, bool>?           teleportToTerritory = null
    )
    {
        var mapAgent = AgentMap.Instance();
        if (source.Location is { } location &&
            LuminaGetter.TryGetRow<TerritoryType>(location.TerritoryID, out var territory) &&
            LuminaGetter.TryGetRow<Map>(location.MapID != 0 ? location.MapID : territory.Map.RowId, out var map))
        {
            var worldPosition = PositionHelper.MapToWorld(new Vector2(location.X, location.Y), map);
            var position = new Vector3(worldPosition.X, 0f, worldPosition.Y);
            if (teleportToNearest?.Invoke(location.TerritoryID, position) == true)
            {
                return true;
            }

            if (mapAgent != null)
            {
                mapAgent->SetMapFlagAndOpen(map.RowId, position, targetName);
            }

            return true;
        }

        if (source.MapTerritoryID != 0)
        {
            if (teleportToTerritory?.Invoke(source.MapTerritoryID) == true)
            {
                return true;
            }

            if (mapAgent != null)
            {
                mapAgent->SetMapByZoneAndOpen(source.MapTerritoryID, targetName);
            }

            return true;
        }

        switch (source.Category)
        {
            case CollectionSourceCategory.Achievement when source.SourceID != 0:
                var achievementAgent = AgentAchievement.Instance();
                if (achievementAgent != null)
                {
                    achievementAgent->OpenById(source.SourceID);
                }

                return true;
            case CollectionSourceCategory.Crafting:
                var recipeAgent = AgentRecipeNote.Instance();
                if (recipeAgent != null)
                {
                    if (source.SourceID != 0)
                    {
                        recipeAgent->OpenRecipeByRecipeId(source.SourceID);
                    }
                    else if (source.TargetItemID != 0 || targetItemID.HasValue)
                    {
                        recipeAgent->SearchRecipeByItemId(source.TargetItemID != 0
                            ? source.TargetItemID
                            : targetItemID!.Value);
                    }
                }

                return true;
            case CollectionSourceCategory.Duty when source.SourceID != 0:
                var contentsFinderAgent = AgentContentsFinder.Instance();
                if (contentsFinderAgent != null)
                {
                    contentsFinderAgent->OpenRegularDuty(source.SourceID);
                }

                return true;
            case CollectionSourceCategory.Quest when source.SourceID != 0:
                var questJournalAgent = AgentQuestJournal.Instance();
                if (questJournalAgent != null)
                {
                    questJournalAgent->OpenForQuest(source.SourceID, 1);
                }

                return true;
            default:
                return false;
        }
    }

    public static float MeasureCompactListHeight
    (
        IReadOnlyList<CollectionSource> sources,
        float                           availableWidth,
        bool                            showLinkButton,
        int                             maxVisibleCount = DEFAULT_PREVIEW_LIMIT
    )
    {
        if (sources.Count == 0)
        {
            return ImGui.GetTextLineHeight();
        }

        var iconSize = OmniTheme.Scale(DEFAULT_ICON_SIZE);
        var buttonSize = OmniTheme.Scale(new Vector2(DEFAULT_BUTTON_SIZE));
        var innerGap = ImGui.GetStyle().ItemInnerSpacing.X;
        var rowGap = OmniTheme.Scale(4f);
        var textWidth = GetEntryTextWidth(availableWidth, iconSize, innerGap, showLinkButton, buttonSize.X);
        var visibleCount = Math.Min(sources.Count, maxVisibleCount);
        var totalHeight = 0f;

        for (var i = 0; i < visibleCount; i++)
        {
            if (i > 0)
            {
                totalHeight += rowGap;
            }

            var textHeight = OmniTextMeasurements.MeasureWrapped(GetDisplayText(sources[i]), textWidth).Y;
            totalHeight += MathF.Max(showLinkButton ? buttonSize.Y : 0f, MathF.Max(iconSize, textHeight));
        }

        if (sources.Count > visibleCount)
        {
            totalHeight += rowGap + ImGui.GetTextLineHeight();
        }

        return totalHeight;
    }

    public static void DrawCompactList
    (
        string                          id,
        string                          targetName,
        IReadOnlyList<CollectionSource> sources,
        float                           availableWidth,
        bool                            showLinkButton,
        int                             maxVisibleCount = DEFAULT_PREVIEW_LIMIT,
        Func<uint, Vector3, bool>?      teleportToNearest = null,
        Func<uint, bool>?               teleportToTerritory = null
    )
    {
        if (sources.Count == 0)
        {
            ImGui.TextDisabled(OmniLoc.Get("Collection.NoSource"));
            return;
        }

        var iconSize = OmniTheme.Scale(DEFAULT_ICON_SIZE);
        var buttonSize = OmniTheme.Scale(new Vector2(DEFAULT_BUTTON_SIZE));
        var innerGap = ImGui.GetStyle().ItemInnerSpacing.X;
        var rowGap = OmniTheme.Scale(4f);
        var textWidth = GetEntryTextWidth(availableWidth, iconSize, innerGap, showLinkButton, buttonSize.X);
        var visibleCount = Math.Min(sources.Count, maxVisibleCount);
        var drawList = ImGui.GetWindowDrawList();
        var origin = ImGui.GetCursorScreenPos();
        var currentY = origin.Y;

        using var scopeID = ImRaii.PushId(id);
        for (var i = 0; i < visibleCount; i++)
        {
            if (i > 0)
            {
                currentY += rowGap;
            }

            var source = sources[i];
            var text = GetDisplayText(source);
            var textHeight = OmniTextMeasurements.MeasureWrapped(text, textWidth).Y;
            var rowHeight = MathF.Max(showLinkButton ? buttonSize.Y : 0f, MathF.Max(iconSize, textHeight));
            var iconID = GetIconID(source);
            var iconPos = new Vector2(origin.X, currentY + (rowHeight - iconSize) * 0.5f);
            if (iconID != 0 &&
                DalamudServices.TextureProvider
                    .GetFromGameIcon(new GameIconLookup(iconID))
                    .GetWrapOrDefault() is { } texture)
            {
                drawList.AddImage(texture.Handle, iconPos, iconPos + new Vector2(iconSize));
            }

            var textPos = new Vector2(origin.X + iconSize + innerGap, currentY + (rowHeight - textHeight) * 0.5f);
            OmniControls.DrawTextWrapped(text, textPos, textWidth, OmniTheme.Color(OmniTheme.Tokens.Text));

            if (showLinkButton)
            {
                var btnPos = new Vector2(origin.X + availableWidth - buttonSize.X, currentY + (rowHeight - buttonSize.Y) * 0.5f);
                ImGui.SetCursorScreenPos(btnPos);
                using var disabled = ImRaii.Disabled(!CanOpenDirect(source));
                if (OmniControls.IconButton($"##srcLink_{i}", FontAwesomeIcon.Link, false, buttonSize, text))
                {
                    TryOpenDirect(targetName, source, null, teleportToNearest, teleportToTerritory);
                }
            }

            currentY += rowHeight;
        }

        if (sources.Count > visibleCount)
        {
            currentY += rowGap;
            var footer = string.Format(OmniLoc.Get("ItemTooltip.Source.MoreFooter"), sources.Count - visibleCount);
            ImGui.SetCursorScreenPos(new Vector2(origin.X, currentY));
            if (showLinkButton)
            {
                using (ImRaii.PushColor(ImGuiCol.Text, OmniTheme.Tokens.Text with { W = 0.62f }))
                {
                    if (OmniControls.WrappedSelectable($"{footer}##moreSources", false, ImGuiSelectableFlags.None,
                            new Vector2(availableWidth, ImGui.GetTextLineHeight())))
                    {
                        ImGui.OpenPopup("##allSourcesPopup");
                    }
                }

                OmniControls.SetNextAutoResizeWindowSizeConstraints(
                    new Vector2(OmniTheme.Scale(360f), 0f),
                    Vector2.Max(Vector2.One, OmniWindowPlacement.GetWorkArea().Size - OmniTheme.Scale(new Vector2(24f))));
                using var popup = ImRaii.Popup("##allSourcesPopup");
                if (popup)
                {
                    OmniControls.SectionLabel(OmniLoc.Get("Collection.Preview.Sources"));
                    var popupWidth = OmniTheme.Scale(420f);
                    DrawCompactList("##popupSources", targetName, sources, popupWidth, true, int.MaxValue,
                        teleportToNearest, teleportToTerritory);
                }
            }
            else
            {
                ImGui.TextColored(OmniTheme.Tokens.Text with { W = 0.58f }, footer);
            }

            currentY += ImGui.GetTextLineHeight();
        }

        ImGui.SetCursorScreenPos(new Vector2(origin.X, currentY));
        ImGui.Dummy(new Vector2(availableWidth, 0f));
    }

    private static float GetEntryTextWidth
    (
        float availableWidth,
        float iconSize,
        float innerGap,
        bool  showLinkButton,
        float buttonWidth
    ) =>
        MathF.Max(
            ImGui.GetTextLineHeight(),
            availableWidth - iconSize - innerGap - (showLinkButton ? buttonWidth + innerGap : 0f));

    private static uint GetTreasureSourceIconID(uint sourceID)
    {
        var isMap = LuminaGetter.TryGetRow<Item>(sourceID, out var item) && item.FilterGroup == 18;
        var contentType = LuminaGetter.TryGetRow<InstanceContent>(sourceID, out var content)
            ? content.ContentFinderCondition.ValueNullable?.ContentType.ValueNullable
            : null;
        var isVault = contentType?.RowId == 9;
        if (isMap == isVault)
        {
            return 0;
        }

        return isMap ? item.Icon : contentType?.Icon ?? 0;
    }

    private static uint GetCraftingSourceIconID
    (
        CollectionSource source,
        uint             targetItemID
    )
    {
        if (source.SourceID != 0 && LuminaGetter.TryGetRow<Recipe>(source.SourceID, out var recipe))
        {
            return LuminaWrapper.GetJobIcon(recipe.CraftType.RowId + 8, ClassJobIconType.Normal);
        }

        var itemID = source.TargetItemID != 0 ? source.TargetItemID : targetItemID;
        if (itemID == 0 || !LuminaGetter.TryGetRow<RecipeLookup>(itemID, out var lookup))
        {
            return 0;
        }

        ReadOnlySpan<uint> recipes =
        [
            lookup.CRP.RowId,
            lookup.BSM.RowId,
            lookup.ARM.RowId,
            lookup.GSM.RowId,
            lookup.LTW.RowId,
            lookup.WVR.RowId,
            lookup.ALC.RowId,
            lookup.CUL.RowId
        ];
        var craftType = -1;
        for (var index = 0; index < recipes.Length; index++)
        {
            if (recipes[index] == 0)
            {
                continue;
            }

            if (craftType >= 0)
            {
                return 0;
            }

            craftType = index;
        }

        return craftType >= 0
            ? LuminaWrapper.GetJobIcon((uint)craftType + 8, ClassJobIconType.Normal)
            : 0;
    }

    private static uint GetDutySourceIconID(CollectionSource source)
    {
        var conditionID = source.SourceID;
        return conditionID != 0 && LuminaGetter.TryGetRow<ContentFinderCondition>(conditionID, out var condition)
            ? condition.ContentType.ValueNullable?.Icon ?? 0
            : 0;
    }

    #region 常量

    public const int DEFAULT_PREVIEW_LIMIT = 3;

    private const float DEFAULT_ICON_SIZE = 22f;

    private const float DEFAULT_BUTTON_SIZE = 28f;

    #endregion
}
