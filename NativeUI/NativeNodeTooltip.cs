using AddonToolkit.BaseTypes;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Lumina.Text.ReadOnly;
using OmenTools.Extensions;

namespace OmniToolbox.NativeUI;

public static class NativeNodeTooltip
{
    public static void SetTextTooltip
    (
        this NodeBase    node,
        ReadOnlySeString tooltip
    ) =>
        node.TextTooltip = tooltip;

    public static unsafe void ShowAnchoredTextTooltip
    (
        this NodeBase    node,
        ReadOnlySeString tooltip
    )
    {
        AtkResNode* nativeNode = node;
        if (nativeNode is null || tooltip.IsEmpty)
            return;

        var addon = nativeNode->GetOwnerAddon();
        if (addon is null)
            return;

        AtkStage.Instance()->TooltipManager.ShowTooltip(addon->Id, nativeNode, tooltip);
    }
}
