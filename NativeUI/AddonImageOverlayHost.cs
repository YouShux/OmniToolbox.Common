using AddonToolkit.Enums;
using AddonToolkit.Nodes;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace OmniToolbox.NativeUI;

public sealed unsafe class AddonImageOverlayHost(bool detachOnAddonMismatch = true) : IDisposable
{
    private readonly Dictionary<nint, OverlayEntry> overlays     = [];
    private readonly List<nint>                     keysToRemove = [];

    public int Count => overlays.Count;

    public bool ApplyOverlay
    (
        AtkResNode*  anchorNode,
        nint         addonAddress,
        string       texturePath,
        Vector2      textureCoordinates,
        Vector2      textureSize,
        Vector2      position,
        Vector2      size,
        bool         visible        = true,
        NodePosition attachPosition = NodePosition.AfterTarget,
        WrapMode     wrapMode       = WrapMode.Stretch
    )
    {
        if (anchorNode == null)
            return false;

        if (!visible)
        {
            HideOverlay(anchorNode);
            return false;
        }

        var stage = AtkStage.Instance();
        if (stage == null || stage->AtkUIColorHolder == null || stage->AtkTextureResourceManager == null)
            return false;

        var key = (nint)anchorNode;
        if (overlays.TryGetValue(key, out var existing) && existing.AddonAddress != addonAddress)
        {
            if (detachOnAddonMismatch)
                NativeNodeDetach.DetachAndDispose(existing.Node);
            overlays.Remove(key);
        }

        var dirty = false;
        if (!overlays.TryGetValue(key, out var entry))
        {
            var node = new ImageNode
            {
                NodeFlags = NodeFlags.Visible | NodeFlags.Enabled,
                WrapMode  = wrapMode
            };
            node.AttachNode(anchorNode, attachPosition);
            entry         = new(node, addonAddress);
            overlays[key] = entry;
            dirty         = true;
        }

        var overlay = entry.Node;
        var desiredFlags = NodeFlags.Visible | NodeFlags.Enabled;
        if (overlay.NodeFlags != desiredFlags)
        {
            overlay.NodeFlags = desiredFlags;
            dirty             = true;
        }

        var textureTheme = stage->AtkUIColorHolder->ActiveColorThemeType;
        var textureScale = stage->AtkTextureResourceManager->DefaultTextureScale;
        if (!string.Equals(entry.TexturePath, texturePath, StringComparison.Ordinal) ||
            entry.TextureTheme != textureTheme ||
            entry.TextureScale != textureScale ||
            !overlay.IsTextureReady)
        {
            overlay.TexturePath = texturePath;
            overlays[key]       = entry with
            {
                TexturePath  = texturePath,
                TextureTheme = textureTheme,
                TextureScale = textureScale
            };
            dirty = true;
        }

        if (overlay.TextureCoordinates != textureCoordinates)
        {
            overlay.TextureCoordinates = textureCoordinates;
            dirty                      = true;
        }

        if (overlay.TextureSize != textureSize)
        {
            overlay.TextureSize = textureSize;
            dirty               = true;
        }

        if (overlay.Size != size)
        {
            overlay.Size = size;
            dirty        = true;
        }

        if (overlay.Position != position)
        {
            overlay.Position = position;
            dirty            = true;
        }

        if (!overlay.IsVisible)
        {
            overlay.IsVisible = true;
            dirty             = true;
        }

        if (dirty)
            overlay.MarkDirty();

        return true;
    }

    // 窗口存活期间仅切换可见性而不拆卸节点，避免触发原生节点列表重建与悬浮窗闪烁消失。
    public void HideOverlay(AtkResNode* anchorNode)
    {
        if (anchorNode != null && overlays.TryGetValue((nint)anchorNode, out var entry) && entry.Node.IsVisible)
        {
            entry.Node.IsVisible = false;
            entry.Node.MarkDirty();
        }
    }

    public void HideInactiveOverlaysForAddon
    (
        nint               addonAddress,
        IReadOnlySet<nint> activeNodes
    )
    {
        foreach (var pair in overlays)
        {
            if (pair.Value.AddonAddress == addonAddress &&
                !activeNodes.Contains(pair.Key) &&
                pair.Value.Node.IsVisible)
            {
                pair.Value.Node.IsVisible = false;
                pair.Value.Node.MarkDirty();
            }
        }
    }

    public void HideAllOverlaysForAddon(nint addonAddress)
    {
        foreach (var pair in overlays)
        {
            if (pair.Value.AddonAddress == addonAddress && pair.Value.Node.IsVisible)
            {
                pair.Value.Node.IsVisible = false;
                pair.Value.Node.MarkDirty();
            }
        }
    }

    public void ClearOverlaysForAddon(nint addonAddress)
    {
        keysToRemove.Clear();
        foreach (var pair in overlays)
        {
            if (pair.Value.AddonAddress == addonAddress)
            {
                NativeNodeDetach.DetachAndDispose(pair.Value.Node);
                keysToRemove.Add(pair.Key);
            }
        }

        for (var index = 0; index < keysToRemove.Count; index++)
            overlays.Remove(keysToRemove[index]);

        keysToRemove.Clear();
    }

    public void ClearAllOverlays(Func<nint, bool>? isAddonLive = null)
    {
        foreach (var entry in overlays.Values)
        {
            if (isAddonLive is null || isAddonLive(entry.AddonAddress))
                NativeNodeDetach.DetachAndDispose(entry.Node);
        }

        overlays.Clear();
    }

    public void Dispose() => ClearAllOverlays();

    private readonly record struct OverlayEntry
    (
        ImageNode Node,
        nint      AddonAddress,
        string?   TexturePath  = null,
        byte      TextureTheme = 0,
        int       TextureScale = 0
    );
}
