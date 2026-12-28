using AddonToolkit.BaseTypes;
using Dalamud.Game.Config;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Lumina.Text.ReadOnly;
using OmenTools.Extensions;

namespace OmniToolbox.NativeUI;

public static class NativeNodeTooltip
{
    private const uint DETAIL_TRACKING_CURSOR = 0;

    // 对应原生「道具及技能的详情随鼠标位置显示」：0 = 跟踪光标，1 = 固定（坐标反转），2 = 固定；
    // Dalamud 的 GameConfig.UiControl 会按 PadMode 自动切换到键鼠或手柄配置表。
    public static bool IsDetailTrackingCursor() =>
        DalamudServices.GameConfig.TryGet(UiControlOption.DetailTrackingType, out uint trackingType) &&
        trackingType == DETAIL_TRACKING_CURSOR;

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
