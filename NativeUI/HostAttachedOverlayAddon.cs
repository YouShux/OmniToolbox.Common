using AddonToolkit.BaseTypes;
using AddonToolkit.Nodes;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Component.GUI;
using OmenTools.Extensions;
using ExpandedAtkUnitBase = FFXIVClientStructs.Expansion.FFXIV.Component.GUI.AtkUnitBase;

namespace OmniToolbox.NativeUI;

/// <summary>
/// 无边框、空白区点击透传的独立原生浮层界面，不向宿主节点树插入外来节点，
/// 而是与宿主同步深度层级、绘制顺序、显隐、透明度与界面标志位。
/// </summary>
public sealed unsafe class HostAttachedOverlayAddon : NativeAddon
{
    private static readonly Dictionary<nint, nint> ActiveOverlaysByHost = [];

    private readonly string  hostAddonName;
    private readonly ResNode contentNode;

    private bool isReady;
    private bool isDisposing;
    private nint registeredAddonAddress;
    private nint registeredHostAddress;

    protected override bool UsesWindowConfiguration => false;

    protected override bool CloseOnHide => false;

    [System.Diagnostics.CodeAnalysis.SetsRequiredMembers]
    public HostAttachedOverlayAddon
    (
        string  hostAddonName,
        string  internalName,
        ResNode contentNode,
        int     initialDepthLayer = 5
    )
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(hostAddonName);
        ArgumentException.ThrowIfNullOrWhiteSpace(internalName);
        ArgumentNullException.ThrowIfNull((object)contentNode, nameof(contentNode));

        this.hostAddonName = hostAddonName;
        this.contentNode   = contentNode;

        InternalName              = internalName;
        Title                     = internalName;
        DepthLayer                = Math.Clamp(initialDepthLayer, 1, 13);
        HasWindowNode             = false;
        AutoNavigation            = false;
        DisableClose              = true;
        DisableCloseTransition    = true;
        DisableScaleContextOption = true;
        EnableContextMenu         = false;
        EnableCollisionClipping   = false;
        RespectCloseAll           = false;
        DisableInteraction        = true;
        OpenWindowSoundEffectID   = 0;
        ContentPadding            = Vector2.Zero;
    }

    public AtkUnitBase* NativePointer => InternalAddon;

    public bool IsOverlayReady => isReady && InternalAddon is not null;

    public bool SyncWithHost(AtkUnitBase* host)
    {
        if (isDisposing || host is null || !host->IsAddonAndNodesReady())
        {
            HideOverlay();
            return false;
        }

        if (!IsAllocated)
        {
            OpenForHost(host);
            return false;
        }

        var addon = InternalAddon;
        if (addon is null || !isReady || !addon->IsReady)
            return false;

        RegisterOverlay(addon, host);
        ApplyScreenBounds(addon);

        addon->UiFlags             = host->UiFlags;
        addon->IgnoreUIDisplayMode = host->IgnoreUIDisplayMode;

        if (addon->Alpha != host->Alpha)
            addon->SetAlpha(host->Alpha);

        EnsureOrderInFrontOfHost(host, addon);

        var shouldShow = NativeAddonExtensions.IsDrawn(host);
        if (shouldShow)
        {
            if (!addon->IsVisible)
                addon->Show(true, 1);
            return true;
        }

        HideOverlay();
        return false;
    }

    public void HideOverlay()
    {
        if (!isDisposing && InternalAddon is not null && InternalAddon->IsVisible)
            InternalAddon->Hide(true, false, 1);
    }

    public override void Dispose()
    {
        if (isDisposing)
            return;

        isDisposing = true;
        isReady     = false;
        UnregisterOverlay();
        var wasAllocated = InternalAddon is not null;
        base.Dispose();
        if (!wasAllocated && (AtkResNode*)contentNode is not null)
            contentNode.Dispose();
    }

    protected override void OnSetup
    (
        AtkUnitBase*   addon,
        Span<AtkValue> atkValueSpan
    )
    {
        var expandAddon = (ExpandedAtkUnitBase*)addon;

        addon->DisableFocusability         = true;
        addon->DisableFocusOnShow          = true;
        addon->DisableHideTransition       = true;
        addon->DisableShowHideSoundEffects = true;
        addon->DisableUserScaling          = true;
        addon->DisableUnfocusedCloseOnEsc  = true;
        addon->DisableCloseOnLoadScreen    = true;
        expandAddon->IgnoreGlobalUIScale   = true;
        expandAddon->IgnoreSystemHideOrClose = true;

        // 禁用手柄导航并让空白区域点击穿透到下层窗口；带碰撞标志的子节点仍可正常响应交互。
        addon->Flags1A2 |= 0x2;
        addon->Flags1A3 |= 0x40;

        addon->Scale = 1.0f;
        if (addon->RootNode is not null)
            addon->RootNode->SetScale(1.0f, 1.0f);

        ApplyScreenBounds(addon);
    }

    protected override void OnSetupComplete(AtkUnitBase* addon)
    {
        if (isDisposing)
            return;

        isReady = true;
        var nativeContent = (AtkResNode*)contentNode;
        if (nativeContent is not null && nativeContent->ParentNode != (AtkResNode*)RootNode)
            contentNode.AttachNode(this);

        var manager = RaptureAtkUnitManager.Instance();
        var host = manager is null ? null : manager->GetAddonByName(hostAddonName);
        if (host is not null && host->IsAddonAndNodesReady())
            SyncWithHost(host);
        else
            HideOverlay();
    }

    protected override void OnScreenSizeChange
    (
        AtkUnitBase* addon,
        int          width,
        int          height
    )
    {
        if (addon is null)
            return;

        addon->SetSize((ushort)Math.Max(0, width), (ushort)Math.Max(0, height));
        addon->SetPosition(0, 0);
    }

    protected override void OnFinalize(AtkUnitBase* addon)
    {
        isReady = false;
        UnregisterOverlay();

        // 仅在宿主/标题界面意外终结本浮层时分离内容节点；模块主动释放时交由原生树统一销毁。
        if (!isDisposing && (AtkResNode*)contentNode is not null && contentNode.ParentAddon is not null)
            contentNode.DetachNode();
    }

    private void OpenForHost(AtkUnitBase* host)
    {
        if (isDisposing || IsAllocated)
            return;

        var manager = RaptureAtkUnitManager.Instance();
        if (manager is null)
            return;

        AllocateAddon();
        if (InternalAddon is null)
            return;

        InternalAddon->UiFlags             = host->UiFlags;
        InternalAddon->IgnoreUIDisplayMode = host->IgnoreUIDisplayMode;
        InternalAddon->Open(host->DepthLayer);
        RegisterOverlay(InternalAddon, host);
    }

    private void RegisterOverlay
    (
        AtkUnitBase* addon,
        AtkUnitBase* host
    )
    {
        var addonAddress = (nint)addon;
        var hostAddress  = (nint)host;
        if (registeredAddonAddress == addonAddress && registeredHostAddress == hostAddress)
            return;

        if (registeredAddonAddress != 0)
            ActiveOverlaysByHost.Remove(registeredAddonAddress);

        registeredAddonAddress             = addonAddress;
        registeredHostAddress              = hostAddress;
        ActiveOverlaysByHost[addonAddress] = hostAddress;
    }

    private void UnregisterOverlay()
    {
        if (registeredAddonAddress != 0)
        {
            ActiveOverlaysByHost.Remove(registeredAddonAddress);
            registeredAddonAddress = 0;
        }

        registeredHostAddress = 0;
    }

    private static void ApplyScreenBounds(AtkUnitBase* addon)
    {
        var stage = AtkStage.Instance();
        if (stage is null)
            return;

        var width  = (ushort)Math.Max(0, stage->ScreenSize.Width);
        var height = (ushort)Math.Max(0, stage->ScreenSize.Height);
        if (addon->X != 0 || addon->Y != 0)
            addon->SetPosition(0, 0);
        if (addon->RootNode is not null &&
            (addon->RootNode->Width != width || addon->RootNode->Height != height))
            addon->SetSize(width, height);
    }

    private static void EnsureOrderInFrontOfHost
    (
        AtkUnitBase* host,
        AtkUnitBase* overlay
    )
    {
        var manager = RaptureAtkUnitManager.Instance();
        if (manager is null || host == overlay)
            return;

        var hostDepth = host->DepthLayer;
        if (hostDepth >= (uint)manager->DepthLayers.Length)
            return;

        ref var list = ref manager->DepthLayers[(int)hostDepth];
        var hostIndex = -1;
        for (var i = 0; i < list.Count; i++)
        {
            if (list.Entries[i].Value == host)
            {
                hostIndex = i;
                break;
            }
        }

        if (hostIndex < 0)
            return;

        // 跳过挂载在同一宿主上的其他浮层，避免多个浮层同帧互相抢占 hostIndex - 1。
        var hostAddress = (nint)host;
        var alreadyInBlock = false;
        if (overlay->DepthLayer == hostDepth)
        {
            for (var i = hostIndex - 1; i >= 0; i--)
            {
                var candidate = list.Entries[i].Value;
                if (candidate == overlay)
                {
                    alreadyInBlock = true;
                    break;
                }

                if (!ActiveOverlaysByHost.TryGetValue((nint)candidate, out var candidateHost) ||
                    candidateHost != hostAddress)
                    break;
            }
        }

        if (alreadyInBlock)
            return;

        if (hostIndex > 0)
        {
            var previous = list.Entries[hostIndex - 1].Value;
            if (previous is not null && previous != overlay)
                manager->SetAddonOrderAfter(previous, overlay, false);
        }
        else
        {
            // host 位于同层最前（Entries[0]）时，先紧随其后插入再交换，不改变其他窗口相对顺序。
            manager->SetAddonOrderAfter(host, overlay, false);
            manager->SetAddonOrderAfter(overlay, host, false);
        }

        manager->UpdateDrawOrderIndexes();
    }
}
