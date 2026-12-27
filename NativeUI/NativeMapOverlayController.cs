using AddonToolkit.MapOverlay;
using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Game.Addon.Lifecycle.AddonArgTypes;
using Dalamud.Game.ClientState.Keys;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Component.GUI;
using TreeTools.Lifecycle;
using MapMarkerInfo = AddonToolkit.Classes.MapMarkerInfo;

namespace OmniToolbox.NativeUI;

public sealed unsafe class NativeMapOverlayController : IDisposable
{
    private readonly MapOverlayController controller = new();
    private readonly AddonEventRegistry   addonEvents;
    private readonly IKeyState            keyState;
    private bool                          disposed;
    private bool                          requestedVisible = true;
    private bool?                         lastAppliedVisible;

    public NativeMapOverlayController(IKeyState keyState)
    {
        this.keyState = keyState ?? throw new ArgumentNullException(nameof(keyState));
        addonEvents   = new(DalamudServices.AddonLifecycle);
        foreach (var addonName in MAP_ADDON_NAMES)
            addonEvents.Register(AddonEvent.PreUpdate, addonName, OnMapPreUpdate);
    }

    public VirtualKey? HideKey { get; set; } = VirtualKey.CONTROL;

    public bool IsVisible
    {
        get => requestedVisible;
        set
        {
            requestedVisible = value;
            var effectiveVisible = value && !IsHideKeyPressed();
            if (lastAppliedVisible == effectiveVisible)
                return;
            lastAppliedVisible   = effectiveVisible;
            controller.IsVisible = effectiveVisible;
        }
    }

    public void Enable()
    {
        lastAppliedVisible = null;
        controller.Enable();
    }

    public void Disable()
    {
        lastAppliedVisible = null;
        controller.Disable();
    }

    public void AddMarker(MapMarkerInfo markerInfo) => controller.AddMarker(markerInfo);

    public void AddMarker(MapMarkerNode marker) => controller.AddMarker(marker);

    public void RemoveMarker(MapMarkerNode marker) => controller.RemoveMarker(marker);

    public void Update()
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        var hidden = IsHideKeyPressed();
        var agent = AgentMap.Instance();
        if (agent is not null && HideKey != VirtualKey.CONTROL && agent->IsControlKeyPressed)
            agent->IsControlKeyPressed = false;
        var effectiveVisible = requestedVisible && !hidden;
        if (lastAppliedVisible == effectiveVisible)
            return;

        lastAppliedVisible   = effectiveVisible;
        controller.IsVisible = effectiveVisible;
        if (!hidden)
            return;

        var manager = RaptureAtkUnitManager.Instance();
        var addon = manager is null ? null : manager->GetAddonByName("AreaMap");
        var stage = AtkStage.Instance();
        if (addon is not null && stage is not null)
            stage->TooltipManager.HideTooltip(addon->Id);
    }

    public void Dispose()
    {
        if (disposed)
            return;
        disposed = true;
        try
        {
            controller.Dispose();
        }
        finally
        {
            addonEvents.Dispose();
        }
    }

    private bool IsHideKeyPressed() => HideKey is { } key && keyState[key];

    private void OnMapPreUpdate(AddonEvent _, AddonArgs args)
    {
        if (HideKey == VirtualKey.CONTROL)
            return;

        var agent = AgentMap.Instance();
        if (agent is not null)
            agent->IsControlKeyPressed = false;
    }

    #region 常量

    private static readonly string[] MAP_ADDON_NAMES = ["_NaviMap", "AreaMap", "TeleportTown"];

    #endregion
}
