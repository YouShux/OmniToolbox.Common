using System.Diagnostics;
using System.Globalization;
using Dalamud.Game.Text;
using Dalamud.Interface.Textures;
using Dalamud.Interface.Textures.TextureWraps;
using OmniToolbox.UI.Controls;
using OmniToolbox.UI.Theme;
using OmniToolbox.UI.Widgets;
using TreeTools.UI;
using CharaMakeCustomize = Lumina.Excel.Sheets.CharaMakeCustomize;
using HairMakeType = Lumina.Excel.Sheets.HairMakeType;
using MapSymbol = Lumina.Excel.Sheets.MapSymbol;

namespace OmniToolbox.UI;

public sealed class IconBrowser : IEscapeClosableWindow
{
    private static string?                                                  CustomIconFilePath;
    private static string?                                                  LauncherIconFilePath;
    private static ISharedImmediateTexture?                                 CustomIconTexture;
    private static ISharedImmediateTexture?                                 LauncherIconTexture;
    private static readonly Dictionary<(uint IconID, bool HQ), ISharedImmediateTexture?> GameIconTextures = [];

    internal static string CustomIconPath => CustomIconFilePath ??= System.IO.Path.Combine(
        DalamudServices.PluginInterface.AssemblyLocation.DirectoryName!, "Assets", "CustomIcon.png");

    internal static string LauncherIconPath => LauncherIconFilePath ??= System.IO.Path.Combine(
        DalamudServices.PluginInterface.AssemblyLocation.DirectoryName!, "Assets", "XIVLauncherCN.png");

    internal static void ClearDisplayCaches()
    {
        CustomIconFilePath   = null;
        LauncherIconFilePath = null;
        CustomIconTexture    = null;
        LauncherIconTexture  = null;
        GameIconTextures.Clear();
    }

    internal static string? GetBuiltInIconPath(uint iconID) => iconID switch
    {
        CUSTOM_ICON_ID => CustomIconPath,
        LAUNCHER_ICON_ID => LauncherIconPath,
        _ => null
    };

    internal static IDalamudTextureWrap? GetIconTexture(uint iconID)
    {
        if (iconID == CUSTOM_ICON_ID)
            return (CustomIconTexture ??= DalamudServices.TextureProvider.GetFromFile(CustomIconPath)).GetWrapOrDefault();
        if (iconID == LAUNCHER_ICON_ID)
            return (LauncherIconTexture ??= DalamudServices.TextureProvider.GetFromFile(LauncherIconPath)).GetWrapOrDefault();
        return GetCachedGameIconTexture(iconID, false, false)?.GetWrapOrEmpty();
    }

    internal static IDalamudTextureWrap? GetGameIconWrap(uint iconID, bool itemHQ = false) =>
        GetCachedGameIconTexture(iconID, itemHQ, true)?.GetWrapOrDefault();

    private static ISharedImmediateTexture? GetCachedGameIconTexture(uint iconID, bool itemHQ, bool fallbackLowRes)
    {
        if (iconID == 0)
            return null;
        var key = (iconID, itemHQ);
        if (GameIconTextures.TryGetValue(key, out var cached))
            return cached;
        var provider = DalamudServices.TextureProvider;
        if (!provider.TryGetFromGameIcon(new GameIconLookup(iconID, itemHQ), out var texture) &&
            (!fallbackLowRes || !provider.TryGetFromGameIcon(new GameIconLookup(iconID, itemHQ, hiRes: false), out texture)))
        {
            texture = null;
        }
        if (GameIconTextures.Count >= 512)
            GameIconTextures.Clear();
        GameIconTextures[key] = texture;
        return texture;
    }

    private static readonly IconTabDefinition[] GameIconTabs =
    [
        new("IconBrowser.Tab.Featured",
        [
            new(0, 100),
            new(62_000, 62_600),
            new(62_800, 62_900),
            new(66_000, 66_400),
            new(90_000, 100_000),
            new(114_000, 114_100),
            new(230_850, 231_000),
            new(10_000_000, 10_003_000)
        ]),
        new("IconBrowser.Tab.Misc",
        [
            new(60_000, 61_000),
            new(61_200, 61_250),
            new(61_290, 62_000),
            new(62_600, 62_620),
            new(63_900, 64_000),
            new(64_500, 64_550),
            new(65_000, 65_900),
            new(180_000, 180_060),
            new(230_000, 230_850),
            new(231_000, 240_000)
        ]),
        new("IconBrowser.Tab.Misc2",
        [
            new(62_900, 63_200),
            new(63_875, 63_900),
            new(65_900, 66_000),
            new(66_400, 66_500),
            new(67_000, 68_000),
            new(70_120, 70_200),
            new(70_500, 70_960),
            new(70_960, 71_450),
            new(72_000, 72_500),
            new(72_500, 72_620),
            new(76_000, 76_200),
            new(80_000, 80_200),
            new(80_730, 81_000),
            new(82_000, 82_100),
            new(82_270, 82_325),
            new(83_000, 84_000),
            new(180_060, 180_100),
            new(240_000, 241_000)
        ]),
        new("IconBrowser.Tab.Actions",
        [
            new(100, 4_000),
            new(5_100, 8_000),
            new(8_000, 9_000),
            new(9_000, 10_000),
            new(19_600, 19_800),
            new(19_800, 20_000),
            new(61_250, 61_290),
            new(64_200, 64_325),
            new(64_550, 64_600),
            new(64_600, 64_800),
            new(64_800, 65_000),
            new(70_000, 70_120),
            new(82_200, 82_270),
            new(246_000, 250_000)
        ]),
        new("IconBrowser.Tab.MountsMinions",
        [
            new(4_000, 4_400),
            new(4_400, 5_100),
            new(59_000, 59_400),
            new(59_400, 60_000),
            new(68_000, 68_400),
            new(68_400, 69_000)
        ]),
        new("IconBrowser.Tab.Items",
        [
            new(20_000, 30_000),
            new(50_000, 54_000),
            new(58_000, 59_000)
        ]),
        new("IconBrowser.Tab.Equipment",
        [
            new(30_000, 50_000),
            new(54_000, 54_225),
            new(54_225, 54_400),
            new(54_400, 58_000),
            new(200_000, 210_000)
        ]),
        new("IconBrowser.Tab.Artwork",
        [
            new(130_000, 142_000),
            new(250_000, 251_004),
            new(251_600, 251_602),
            new(251_700, 251_704)
        ]),
        new("IconBrowser.Tab.StatusEffects", [new(210_000, 230_000)], true),
        new("IconBrowser.Tab.Garbage",
        [
            new(61_000, 61_100),
            new(62_620, 62_800),
            new(63_200, 63_875),
            new(66_500, 67_000),
            new(69_000, 70_000),
            new(70_200, 70_500),
            new(71_450, 71_500),
            new(78_000, 80_000),
            new(80_200, 80_730),
            new(81_000, 82_000),
            new(82_100, 82_200),
            new(84_000, 85_000),
            new(85_000, 87_000),
            new(150_000, 170_000),
            new(190_000, 200_000),
            new(241_000, 241_200)
        ]),
        new("IconBrowser.Tab.Spoilers",
        [
            new(87_000, 90_000),
            new(72_620, 76_000),
            new(120_000, 130_000),
            new(142_000, 150_000),
            new(181_000, 181_500)
        ]),
        new("IconBrowser.Tab.Spoilers2",
        [
            new(71_500, 72_000),
            new(100_000, 114_000),
            new(114_100, 120_000)
        ]),
        new("IconBrowser.Tab.MapSymbols", []),
        new("IconBrowser.Tab.Uncategorized",
        [
            new(10_000, 19_600),
            new(61_100, 61_200),
            new(64_000, 64_200),
            new(64_325, 64_500),
            new(76_200, 78_000),
            new(82_325, 83_000),
            new(181_500, 190_000),
            new(241_200, 246_000),
            new(251_004, 251_600),
            new(251_602, 251_700),
            new(251_704, 350_000)
        ])
    ];

    private static readonly long ScanBudgetTicks = Math.Max(1, Stopwatch.Frequency / 1000);

    private readonly IconBrowserConfig                        config;
    private readonly Action                                   saveConfig;
    private readonly Dictionary<int, IconTabCache>            tabCaches           = [];
    private readonly Dictionary<int, ISharedImmediateTexture> gameIconTextures    = [];
    private readonly List<int>                                filteredGameIcons   = [];
    private Dictionary<int, string>?                          mapSymbolIcons;
    private IEnumerator<MapSymbol>?                           mapSymbolScan;
    private bool                                              mapSymbolsComplete;
    private long                                              mapSymbolRevision;
    private long                                              filteredMapSymbolRevision = -1;
    private long                                              filteredLocalization = -1;
    private string?                                           appliedGameIconFilter;
    private List<SeIconEntry>?                                seIconEntries;
    private readonly List<SeIconEntry> filteredSeIcons = [];
    private string? appliedSeIconFilter;
    private (float Width, nint Font, float Size, long Revision, long Language, Vector2 Padding, Vector2 Spacing,
        Vector2 FramePadding, bool Detail, float IconSize)? seIconLayout;
    private OmniTableRowLayout[] seIconHeights = [];
    private Action<uint>?                                     gameIconApplyTarget;
    private Action<string>?                                   seIconApplyTarget;
    private BrowserMode                                       mode;
    private string                                            gameIconFilter      = string.Empty;
    private string                                            seIconFilter        = string.Empty;
    private readonly OmniWindowSize                           expandedWindowSize = new("###OmniIconBrowser");
    private int                                               selectedGameIconTab;
    private bool                                              isCollapsed;
    private bool                                              isFocused;

    public IconBrowser
    (
        IconBrowserConfig config,
        Action            saveConfig
    )
    {
        this.config     = config;
        this.saveConfig = saveConfig;
        config.IconSize = Math.Clamp(config.IconSize, 16f, 128f);
    }

    public bool IsOpen { get; private set; }

    internal static bool IsActionOrItemIcon(uint iconID)
    {
        foreach (var tab in GameIconTabs)
        {
            if (tab.LabelKey is not ("IconBrowser.Tab.Actions" or "IconBrowser.Tab.Items" or "IconBrowser.Tab.Equipment"))
            {
                continue;
            }
            foreach (var range in tab.Ranges)
            {
                if (iconID >= range.Start && iconID < range.End)
                {
                    return true;
                }
            }
        }
        return false;
    }

    public bool IsFocused => IsOpen && isFocused;

    public void Toggle()
    {
        if (IsOpen)
        {
            Close();
            return;
        }

        ClearApplyTargets();
        IsOpen = true;
    }

    public void OpenForSelection
    (
        bool            seIconMode,
        Action<uint>?   gameIconTarget,
        Action<string>? seIconTarget
    )
    {
        gameIconApplyTarget = gameIconTarget;
        seIconApplyTarget   = seIconTarget;
        mode                = seIconMode ? BrowserMode.SeIconChar : BrowserMode.GameIcon;
        IsOpen              = true;
    }

    public void Draw()
    {
        if (!IsOpen)
        {
            isFocused = false;
            return;
        }

        using var font = Fonts.GetUIFont().Push();
        using var style = new OmniStyleScope();
        var iconSize = OmniTheme.Scale(config.IconSize);
        using var placement = new OmniWindowPlacement.WindowScope("###OmniIconBrowser");
        var imguiStyle = ImGui.GetStyle();
        var toolbarMinWidth =
            OmniTheme.Scale(SEARCH_CONTROL_WIDTH + 160f + 180f) +
            OmniControls.CompactButtonSize(OmniLoc.Get("IconBrowser.RebuildCache")).X +
            OmniTextMeasurements.Measure(OmniLoc.Get("IconBrowser.Search")).X +
            OmniTextMeasurements.Measure(OmniLoc.Get("IconBrowser.IconSize")).X +
            OmniTextMeasurements.Measure(OmniLoc.Get("IconBrowser.Mode")).X +
            (imguiStyle.ItemSpacing.X + imguiStyle.ItemInnerSpacing.X) * 3f +
            imguiStyle.WindowPadding.X * 2f;
        expandedWindowSize.ApplyCollapsible(Vector2.Zero, new(320f, 240f), isCollapsed, toolbarMinWidth);

        var flags = ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoCollapse | ImGuiWindowFlags.NoScrollbar |
                    ImGuiWindowFlags.NoBackground | ImGuiWindowFlags.NoMove;

        OmniWindowChrome.SetNextWindowPosition("###OmniIconBrowser");
        using var appearance = OmniWindowAppearance.BeginScope();
        var drawWindow = OmniWindowChrome.Begin("###OmniIconBrowser", flags, isCollapsed);
        isFocused = ImGui.IsWindowFocused(ImGuiFocusedFlags.RootAndChildWindows);
        if (!drawWindow)
        {
            ImGui.End();
            return;
        }

        var windowPosition = ImGui.GetWindowPos();
        var windowSize = ImGui.GetWindowSize();
        expandedWindowSize.SaveAfterResize();

        var (framePosition, frameSize) = OmniWindowChrome.GetFrameBounds(windowPosition, windowSize, isCollapsed);
        var chrome = OmniWindowChrome.Draw(
            framePosition,
            frameSize,
            isCollapsed,
            OmniLoc.Get("IconBrowser.Title"),
            "##collapseIconBrowser",
            "##closeIconBrowser");
        framePosition += ImGui.GetWindowPos() - windowPosition;
        var collapseChanged = chrome.ApplyCollapse(ref isCollapsed);
        if (chrome.CloseClicked)
        {
            Close();
        }

        if (!IsOpen || isCollapsed || collapseChanged)
        {
            ImGui.End();
            return;
        }

        var (contentPosition, contentSize) = OmniWindowChrome.GetContentBounds(framePosition, frameSize);
        ImGui.SetCursorScreenPos(contentPosition);
        OmniControls.DrawPanelBackground(contentPosition, contentSize, OmniTheme.Tokens.Surface);
        using (ImRaii.PushColor(ImGuiCol.ChildBg, Vector4.Zero))
        using (ImRaii.PushStyle(
                   ImGuiStyleVar.WindowPadding,
                   OmniTheme.Scale(OmniTheme.Tokens.WindowPadding)))
        using (var content = ImRaii.Child(
                   "##iconBrowserContent",
                   contentSize,
                   false,
                   ImGuiWindowFlags.AlwaysUseWindowPadding))
        {
            if (content)
            {
                DrawToolbar();
                if (mode == BrowserMode.SeIconChar)
                {
                    DrawSeIconBrowser(iconSize);
                }
                else
                {
                    DrawGameIconBrowser(iconSize);
                }
            }
        }

        OmniWindowChrome.DragBackground();
        ImGui.End();
    }

    private void DrawToolbar()
    {
        if (mode == BrowserMode.GameIcon)
        {
            if (OmniControls.InputText(
                    $"{OmniLoc.Get("IconBrowser.Search")}##iconBrowserGameFilter",
                    ref gameIconFilter,
                    128,
                    OmniTheme.Scale(SEARCH_CONTROL_WIDTH)))
            {
                appliedGameIconFilter = null;
            }
        }
        else
        {
            OmniControls.InputText(
                $"{OmniLoc.Get("IconBrowser.Search")}##iconBrowserSeFilter",
                ref seIconFilter,
                128,
                OmniTheme.Scale(SEARCH_CONTROL_WIDTH));
        }

        OmniControls.SameLineOrWrap(OmniTextMeasurements.Measure(OmniLoc.Get("IconBrowser.IconSize")).X +
                                   ImGui.GetStyle().ItemSpacing.X + OmniTheme.Scale(160f));
        using (ImRaii.Group())
        {
            var iconSize = config.IconSize;
            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted(OmniLoc.Get("IconBrowser.IconSize"));
            OmniControls.SameLineOrWrap(OmniTheme.Scale(160f));
            if (OmniControls.SliderFloat(
                    "##iconBrowserSize",
                    ref iconSize,
                    16f,
                    128f,
                    "%.0f",
                    OmniTheme.Scale(160f)))
            {
                config.IconSize = Math.Clamp(iconSize, 16f, 128f);
            }

            if (ImGui.IsItemDeactivatedAfterEdit())
            {
                saveConfig();
            }
        }

        OmniControls.SameLineOrWrap(OmniTextMeasurements.Measure(OmniLoc.Get("IconBrowser.Mode")).X + ImGui.GetStyle().ItemInnerSpacing.X +
            OmniControls.MeasureCombo(OmniLoc.Get("IconBrowser.Mode.GameIcon"), OmniTheme.Scale(180f)).X);
        DrawModeSelector();
        OmniControls.SameLineOrWrap(OmniControls.CompactButtonSize(OmniLoc.Get("IconBrowser.RebuildCache")).X);
        if (OmniControls.SmallButton(OmniLoc.Get("IconBrowser.RebuildCache"), false))
        {
            foreach (var cache in tabCaches.Values)
                cache.SeedIcons?.Dispose();
            tabCaches.Clear();
            gameIconTextures.Clear();
        }
    }

    private void DrawModeSelector()
    {
        var current = OmniLoc.Get(mode == BrowserMode.GameIcon
            ? "IconBrowser.Mode.GameIcon"
            : "IconBrowser.Mode.SeIconChar");
        if (!OmniControls.BeginCombo(
                $"{OmniLoc.Get("IconBrowser.Mode")}##iconBrowserMode",
                current,
                MathF.Max(OmniControls.MeasureCombo(OmniLoc.Get("IconBrowser.Mode.GameIcon"), OmniTheme.Scale(180f)).X,
                    OmniControls.MeasureCombo(OmniLoc.Get("IconBrowser.Mode.SeIconChar")).X)))
        {
            return;
        }

        if (ImGui.Selectable(
                OmniLoc.Get("IconBrowser.Mode.GameIcon"),
                mode == BrowserMode.GameIcon))
        {
            mode = BrowserMode.GameIcon;
        }

        if (ImGui.Selectable(
                OmniLoc.Get("IconBrowser.Mode.SeIconChar"),
                mode == BrowserMode.SeIconChar))
        {
            mode = BrowserMode.SeIconChar;
        }

        ImGui.EndCombo();
    }

    private void DrawGameIconBrowser(float iconSize)
    {
        if (ImGui.BeginTabBar(
                "##iconBrowserCategories",
                ImGuiTabBarFlags.FittingPolicyScroll))
        {
            for (var i = 0; i < GameIconTabs.Length; i++)
            {
                if (ImGui.BeginTabItem(
                        $"{OmniLoc.Get(GameIconTabs[i].LabelKey)}##iconBrowserCategory{i}"))
                {
                    selectedGameIconTab = i;
                    ImGui.EndTabItem();
                }
            }

            ImGui.EndTabBar();
        }

        var textureRequestBudget = 4;
        var tab = GameIconTabs[selectedGameIconTab];
        if (gameIconFilter.Length > 0)
        {
            RefreshGameIconFilter();
            DrawIconGrid(
                selectedGameIconTab,
                filteredGameIcons,
                iconSize,
                false,
                ref textureRequestBudget);
            return;
        }

        var cache = GetTabCache(selectedGameIconTab);
        ScanTab(tab, cache);
        DrawIconGrid(
            selectedGameIconTab,
            cache.Icons,
            iconSize,
            tab.StatusIcons,
            ref textureRequestBudget);
    }

    private IconTabCache GetTabCache(int tabIndex)
    {
        if (tabCaches.TryGetValue(tabIndex, out var cache))
        {
            return cache;
        }

        var tab = GameIconTabs[tabIndex];
        cache = new IconTabCache(tab.Ranges.Length == 0 ? 0 : tab.Ranges[0].Start);
        if (tab.LabelKey == "IconBrowser.Tab.Featured")
        {
            cache.Add((int)CUSTOM_ICON_ID);
            cache.Add((int)LAUNCHER_ICON_ID);
        }
        if (tab.LabelKey == "IconBrowser.Tab.MapSymbols")
        {
            cache.SeedIcons = EnumerateMapSymbolIcons().GetEnumerator();
        }
        else if (tab.LabelKey == "IconBrowser.Tab.Artwork")
        {
            cache.SeedIcons = EnumerateHairstyleIcons().GetEnumerator();
        }
        tabCaches.Add(tabIndex, cache);
        return cache;
    }

    private IEnumerable<int> EnumerateMapSymbolIcons()
    {
        while (!mapSymbolsComplete)
        {
            GetMapSymbolIcons();
            yield return 0;
        }
        if (mapSymbolIcons is not null)
            foreach (var icon in mapSymbolIcons.Keys)
                yield return icon;
    }

    private static IEnumerable<int> EnumerateHairstyleIcons()
    {
        var hairstyleRowIDs = new HashSet<uint>();
        foreach (var hairMakeType in DalamudServices.DataManager.GetExcelSheet<HairMakeType>())
        {
            foreach (var rowID in hairMakeType.CharaMakeStruct[0].SubMenuParam)
            {
                if (rowID != 0)
                    hairstyleRowIDs.Add(rowID);
                yield return 0;
            }
        }
        var hairstyleUnlocks = new HashSet<uint>();
        foreach (var hairstyle in DalamudServices.DataManager.GetExcelSheet<CharaMakeCustomize>())
        {
            if (hairstyle.IsPurchasable && hairstyle.UnlockLink != 0 &&
                hairstyleRowIDs.Contains(hairstyle.RowId))
                hairstyleUnlocks.Add(hairstyle.UnlockLink);
            yield return 0;
        }
        foreach (var hairstyle in DalamudServices.DataManager.GetExcelSheet<CharaMakeCustomize>())
            yield return hairstyleUnlocks.Contains(hairstyle.UnlockLink)
                ? (int)hairstyle.Icon : 0;
    }

    private void RefreshGameIconFilter()
    {
        var numeric = int.TryParse(gameIconFilter, NumberStyles.None, CultureInfo.InvariantCulture, out var icon);
        if (!numeric && !string.IsNullOrWhiteSpace(gameIconFilter))
            GetMapSymbolIcons();
        if (appliedGameIconFilter == gameIconFilter && filteredMapSymbolRevision == mapSymbolRevision &&
            filteredLocalization == OmniLoc.Revision)
            return;
        appliedGameIconFilter = gameIconFilter;
        filteredMapSymbolRevision = mapSymbolRevision;
        filteredLocalization = OmniLoc.Revision;
        filteredGameIcons.Clear();
        if (numeric && IconExists((uint)icon))
        {
            filteredGameIcons.Add(icon);
            return;
        }
        if (string.IsNullOrWhiteSpace(gameIconFilter))
            return;
        if (OmniLoc.Get("IconBrowser.CustomIcon").Contains(gameIconFilter, StringComparison.OrdinalIgnoreCase) ||
            "CustomIcon".Contains(gameIconFilter, StringComparison.OrdinalIgnoreCase))
            filteredGameIcons.Add((int)CUSTOM_ICON_ID);
        if (OmniLoc.Get("IconBrowser.LauncherIcon").Contains(gameIconFilter, StringComparison.OrdinalIgnoreCase) ||
            "XIVLauncherCN".Contains(gameIconFilter, StringComparison.OrdinalIgnoreCase))
            filteredGameIcons.Add((int)LAUNCHER_ICON_ID);
        if (mapSymbolIcons is not null)
            foreach (var symbol in mapSymbolIcons)
                if (symbol.Value.Contains(gameIconFilter, StringComparison.OrdinalIgnoreCase) && IconExists((uint)symbol.Key))
                    filteredGameIcons.Add(symbol.Key);
    }

    private Dictionary<int, string> GetMapSymbolIcons()
    {
        mapSymbolIcons ??= [];
        if (mapSymbolsComplete)
            return mapSymbolIcons;
        mapSymbolScan ??= DalamudServices.DataManager.GetExcelSheet<MapSymbol>().GetEnumerator();
        var deadline = Stopwatch.GetTimestamp() + ScanBudgetTicks;
        for (var remaining = 64; remaining > 0 && Stopwatch.GetTimestamp() < deadline; remaining--)
        {
            if (!mapSymbolScan.MoveNext())
            {
                mapSymbolScan.Dispose();
                mapSymbolScan = null;
                mapSymbolsComplete = true;
                break;
            }
            var symbol = mapSymbolScan.Current;
            if (symbol.Icon == 0)
            {
                continue;
            }
            var name = symbol.PlaceName.IsValid ? symbol.PlaceName.Value.Name.ToString() : string.Empty;
            var icon = symbol.Icon;
            mapSymbolIcons[icon] = mapSymbolIcons.TryGetValue(icon, out var existing) ? $"{existing} {name}" : name;
            mapSymbolRevision++;
        }
        return mapSymbolIcons;
    }

    private static void ScanTab
    (
        IconTabDefinition tab,
        IconTabCache      cache
    )
    {
        var remaining = 64;
        var deadline = Stopwatch.GetTimestamp() + ScanBudgetTicks;
        while (remaining > 0 && !cache.IsComplete && Stopwatch.GetTimestamp() < deadline)
        {
            if (cache.SeedIcons is { } seeds)
            {
                if (seeds.MoveNext())
                {
                    if (seeds.Current != 0 && IconExists((uint)seeds.Current))
                        cache.Add(seeds.Current);
                    remaining--;
                    continue;
                }
                seeds.Dispose();
                cache.SeedIcons = null;
                if (tab.LabelKey == "IconBrowser.Tab.MapSymbols")
                {
                    cache.Icons.Sort();
                    cache.IsComplete = true;
                    continue;
                }
            }
            var range = tab.Ranges[cache.RangeIndex];
            if (cache.NextIcon >= range.End)
            {
                cache.RangeIndex++;
                if (cache.RangeIndex >= tab.Ranges.Length)
                {
                    cache.IsComplete = true;
                    continue;
                }

                cache.NextIcon = tab.Ranges[cache.RangeIndex].Start;
                continue;
            }

            if (IconExists((uint)cache.NextIcon))
                cache.Add(cache.NextIcon);

            cache.NextIcon++;
            remaining--;
        }
    }

    private static bool IconExists(uint icon)
    {
        if (GetBuiltInIconPath(icon) is { } path)
        {
            return System.IO.File.Exists(path);
        }
        var folder = icon / 1000;
        return DalamudServices.DataManager.FileExists($"ui/icon/{folder:D3}000/{icon:D6}.tex")
            || DalamudServices.DataManager.FileExists($"ui/icon/{folder:D3}000/{icon:D6}_hr1.tex")
            || DalamudServices.DataManager.FileExists($"ui/icon/{folder:D3}000/en/{icon:D6}.tex")
            || DalamudServices.DataManager.FileExists($"ui/icon/{folder:D3}000/en/{icon:D6}_hr1.tex");
    }

    private void DrawIconGrid
    (
        int       tabIndex,
        List<int> icons,
        float     iconSize,
        bool      statusIcons,
        ref int   textureRequestBudget
    )
    {
        using var child = ImRaii.Child($"##iconBrowserGrid{tabIndex}");
        if (!child)
        {
            return;
        }

        var spacing = ImGui.GetStyle().ItemSpacing;
        var contentWidth = ImGui.GetContentRegionAvail().X;
        if (!float.IsFinite(contentWidth) || !float.IsFinite(iconSize) || iconSize <= 0f)
        {
            return;
        }

        iconSize = MathF.Min(iconSize, MathF.Max(1f, contentWidth));
        var columns = Math.Max(1, (int)((contentWidth + spacing.X) / (iconSize + spacing.X)));
        var rows = icons.Count == 0 ? 0 : (icons.Count - 1) / columns + 1;
        var clipper = ImGui.ImGuiListClipper();
        clipper.Begin(rows, iconSize + spacing.Y);
        while (clipper.Step())
        {
            for (var row = Math.Max(0, clipper.DisplayStart); row < Math.Min(rows, clipper.DisplayEnd); row++)
            {
                var startIndex = row * columns;
                var endIndex = Math.Min(startIndex + columns, icons.Count);
                for (var index = startIndex; index < endIndex; index++)
                {
                    DrawGameIcon(icons[index], iconSize, statusIcons, ref textureRequestBudget);
                    if (index < endIndex - 1)
                    {
                        ImGui.SameLine();
                    }
                }
            }
        }

        clipper.End();
        clipper.Destroy();
    }

    private void DrawGameIcon
    (
        int     icon,
        float   iconSize,
        bool    statusIcon,
        ref int textureRequestBudget
    )
    {
        gameIconTextures.TryGetValue(icon, out var sharedTexture);
        if (sharedTexture is null && textureRequestBudget > 0)
        {
            textureRequestBudget--;
            if (GetBuiltInIconPath((uint)icon) is { } path)
            {
                sharedTexture = DalamudServices.TextureProvider.GetFromFile(path);
                gameIconTextures.Add(icon, sharedTexture);
            }
            else if (DalamudServices.TextureProvider.TryGetFromGameIcon(
                    new GameIconLookup((uint)icon),
                    out sharedTexture))
            {
                gameIconTextures.Add(icon, sharedTexture);
            }
        }

        var texture = sharedTexture?.GetWrapOrDefault();
        var itemSize = new Vector2(iconSize);
        if (texture is null)
        {
            ImGui.Dummy(itemSize);
        }
        else if (statusIcon)
        {
            var position = ImGui.GetCursorScreenPos();
            var statusIconSize = OmniTheme.StatusIconSize(iconSize);
            var iconPosition = position + new Vector2((itemSize.X - statusIconSize.X) * 0.5f, 0f);
            ImGui.InvisibleButton($"##statusIcon{icon}", itemSize);
            ImGui.GetWindowDrawList().AddImage(
                texture.Handle,
                iconPosition,
                iconPosition + statusIconSize,
                Vector2.Zero,
                Vector2.One,
                OmniTheme.Color(Vector4.One));
        }
        else
        {
            ImGui.Image(texture.Handle, itemSize);
        }

        if (ImGui.IsItemClicked())
        {
            ImGui.SetClipboardText(icon.ToString(CultureInfo.InvariantCulture));
            gameIconApplyTarget?.Invoke((uint)icon);
        }

        if (!ImGui.IsItemHovered())
        {
            return;
        }

        if (!ImGui.IsMouseDown(ImGuiMouseButton.Right) || texture is null)
        {
            var iconName = ((uint)icon) switch
            {
                CUSTOM_ICON_ID => OmniLoc.Get("IconBrowser.CustomIcon"),
                LAUNCHER_ICON_ID => OmniLoc.Get("IconBrowser.LauncherIcon"),
                _ => null
            };
            OmniControls.HelpTooltip(iconName is not null
                ? $"{iconName}\nID: {icon}"
                : icon.ToString(CultureInfo.InvariantCulture));
            return;
        }

        var viewportSize = ImGuiHelpers.MainViewport.Size;
        var previewSize = MathF.Max(
            iconSize,
            MathF.Min(
                OmniTheme.Scale(700f),
                MathF.Min(viewportSize.X, viewportSize.Y) - OmniTheme.Scale(48f)));
        OmniControls.HelpTooltip(() => ImGui.Image(
            texture.Handle,
            statusIcon
                ? OmniTheme.StatusIconSize(previewSize)
                : OmniTheme.FitImageSize(new Vector2(texture.Width, texture.Height), previewSize)));
    }

    private unsafe void DrawSeIconBrowser(float iconSize)
    {
        EnsureSeIconEntries();
        using var child = ImRaii.Child("##iconBrowserSeIcons", Vector2.Zero, true);
        if (!child)
        {
            return;
        }

        ReadOnlySpan<string> labels = [OmniLoc.Get("IconBrowser.Column.Preview"), OmniLoc.Get("IconBrowser.Column.Name"),
            OmniLoc.Get("IconBrowser.Column.Value"), OmniLoc.Get("IconBrowser.Column.Hex")];
        var numberWidth = OmniTextMeasurements.Measure("65535").X;
        var hexWidth = OmniTextMeasurements.Measure("0xFFFF").X;
        ReadOnlySpan<float> minimum = [iconSize, ImGui.GetFontSize() * 4f, numberWidth, hexWidth];
        ReadOnlySpan<float> desired = [iconSize + OmniTheme.Scale(12f), OmniTheme.Scale(200f),
            MathF.Max(numberWidth, OmniTheme.Scale(72f)), MathF.Max(hexWidth, OmniTheme.Scale(72f))];
        using var cellPadding = ImRaii.PushStyle(
            ImGuiStyleVar.CellPadding,
            OmniControls.SelectableTableCellPadding());
        using var rowDividerColor = ImRaii.PushColor(
            ImGuiCol.TableBorderLight,
            OmniTheme.Tokens.Border with { W = 0.24f });
        using var table = OmniControls.DataTable(
            "##iconBrowserSeIconTable",
            labels, minimum, desired, out var detailLayout,
            ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerH | ImGuiTableFlags.PadOuterX |
            ImGuiTableFlags.NoSavedSettings | ImGuiTableFlags.SizingStretchProp, stretchColumn: 1);
        if (table)
        {
            OmniControls.BeginTableHeaderRow();
            for (var column = 0; column < (detailLayout ? 1 : labels.Length); column++)
                OmniControls.TableHeader(labels[column]);

            var filter = seIconFilter.Trim();
            if (appliedSeIconFilter != filter)
            {
                appliedSeIconFilter = filter;
                filteredSeIcons.Clear();
                foreach (var candidate in seIconEntries!)
                    if (filter.Length == 0 || candidate.SearchText.Contains(filter, StringComparison.OrdinalIgnoreCase))
                        filteredSeIcons.Add(candidate);
                seIconLayout = null;
            }
            var key = (ImGui.GetContentRegionAvail().X, (nint)ImGui.GetFont().Handle, ImGui.GetFontSize(), Fonts.Revision, OmniLoc.Revision,
                ImGui.GetStyle().CellPadding, ImGui.GetStyle().ItemSpacing, ImGui.GetStyle().FramePadding, detailLayout, iconSize);
            var measured = seIconLayout == key && seIconHeights.Length == filteredSeIcons.Count;
            if (!measured)
            {
                seIconLayout = key;
                seIconHeights = new OmniTableRowLayout[filteredSeIcons.Count];
            }
            var interaction = new OmniListInteraction("##seIconRows");
            for (var index = 0; index < filteredSeIcons.Count; index++)
            {
                var entry = filteredSeIcons[index];

                ref var rowLayout = ref seIconHeights[index];
                var rowID = ImGui.GetID(entry.ButtonID);
                if (!rowLayout.BeginRow(0f, detailLayout ? 4 : 1, interaction.ShouldRetain(rowID)))
                {
                    continue;
                }
                ImGui.TableSetColumnIndex(0);

                using var rowScope = interaction.BeginRow(rowID);

                if (detailLayout)
                    ImGui.TextDisabled(labels[0]);
                var previewSize = MathF.Min(iconSize, MathF.Max(1f, ImGui.GetContentRegionAvail().X));
                var rowContentHeight = detailLayout ? 0f : previewSize;
                if (!detailLayout)
                    OmniControls.CenterTableItem(new Vector2(previewSize), rowContentHeight);
                if (OmniControls.SmallButton(entry.ButtonID, false, new Vector2(previewSize)))
                {
                    ApplySeIcon(entry);
                }


                rowLayout.NextField(labels[1], detailLayout);
                if (OmniControls.WrappedSelectable(entry.Name, false, ImGuiSelectableFlags.SpanAllColumns,
                        detailLayout ? default : new Vector2(0f, rowContentHeight)))
                {
                    ApplySeIcon(entry);
                }


                rowLayout.NextField(labels[2], detailLayout);
                OmniControls.TableTextCentered(entry.DecimalValue, rowContentHeight);

                rowLayout.NextField(labels[3], detailLayout);
                OmniControls.TableTextCentered(entry.HexValue, rowContentHeight);

                rowLayout.EndRow();
            }
        }
    }

    private void EnsureSeIconEntries()
    {
        if (seIconEntries is not null)
        {
            return;
        }

        seIconEntries = [];
        foreach (var icon in Enum.GetValues<SeIconChar>())
        {
            var value = (int)icon;
            var name = icon.ToString();
            var decimalValue = value.ToString(CultureInfo.InvariantCulture);
            var hexValue = $"0x{value:X}";
            seIconEntries.Add(new(
                name,
                icon.ToIconString(),
                value,
                decimalValue,
                hexValue,
                $"{name}\n{decimalValue}\n{hexValue}"));
        }
    }

    private void ApplySeIcon(SeIconEntry entry)
    {
        ImGui.SetClipboardText(entry.Name);
        seIconApplyTarget?.Invoke(entry.Name);
    }

    public void Close()
    {
        IsOpen    = false;
        isFocused = false;
        gameIconTextures.Clear();
        filteredSeIcons.Clear();
        appliedSeIconFilter = null;
        seIconLayout = null;
        seIconHeights = [];
        foreach (var (index, cache) in tabCaches.ToArray())
        {
            if (cache.SeedIcons is null)
                continue;
            cache.SeedIcons.Dispose();
            tabCaches.Remove(index);
        }
        if (mapSymbolScan is not null)
        {
            mapSymbolScan.Dispose();
            mapSymbolScan = null;
            mapSymbolIcons = null;
            mapSymbolRevision++;
        }
        ClearApplyTargets();
    }

    internal void CancelSelection(Action<uint> target)
    {
        if (gameIconApplyTarget == target)
        {
            Close();
        }
    }

    private void ClearApplyTargets()
    {
        gameIconApplyTarget = null;
        seIconApplyTarget   = null;
    }

    private enum BrowserMode
    {
        GameIcon,
        SeIconChar
    }

    private readonly record struct IconRange
    (
        int Start,
        int End
    );

    private sealed record IconTabDefinition
    (
        string      LabelKey,
        IconRange[] Ranges,
        bool        StatusIcons = false
    );

    private sealed class IconTabCache(int nextIcon)
    {
        private readonly HashSet<int> iconIDs = [];

        public List<int> Icons { get; } = [];

        public IEnumerator<int>? SeedIcons { get; set; }

        public void Add(int icon)
        {
            if (iconIDs.Add(icon))
                Icons.Add(icon);
        }

        public int RangeIndex { get; set; }

        public int NextIcon { get; set; } = nextIcon;

        public bool IsComplete { get; set; }
    }

    private sealed record SeIconEntry
    (
        string Name,
        string IconText,
        int    Value,
        string DecimalValue,
        string HexValue,
        string SearchText
    )
    {
        internal string ButtonID { get; } = $"{IconText}##seIcon{Value}";
    }

    #region 常量

    private const float SEARCH_CONTROL_WIDTH = 160f;

    // 插件内置图标使用独立标识，不占用游戏图标 ID。
    internal const uint CUSTOM_ICON_ID = int.MaxValue - 1;

    internal const uint LAUNCHER_ICON_ID = int.MaxValue;

    #endregion
}
