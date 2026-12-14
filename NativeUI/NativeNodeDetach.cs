using AddonToolkit.BaseTypes;
using Dalamud.Utility;
using FFXIVClientStructs.FFXIV.Component.GUI;
using OmenTools.Extensions;

namespace OmniToolbox.NativeUI;

public static unsafe class NativeNodeDetach
{
    public static bool DetachAndDispose(NodeBase? node)
    {
        if (node is null)
            return false;

        AtkResNode* nativeNode = node;
        if (nativeNode is null)
        {
            node.Dispose();
            return false;
        }

        ThreadSafety.AssertMainThread();
        node.HideTooltip();
        ClearInteractionState(nativeNode);
        node.Dispose();
        return true;
    }

    public static bool DetachAndDestroy(NodeBase? node) => DetachAndDispose(node);

    public static void DetachAndDestroyComponent(ComponentNode? node) => DetachAndDispose(node);

    public static void UpdateNodeLists(AtkUnitBase* addon)
    {
        if (addon is null)
            return;

        addon->UldManager.UpdateDrawNodeList();
        addon->UpdateCollisionNodeList(false);
    }

    // 清理被卸载子树残留的悬停碰撞与祖先焦点引用，避免同帧或下一帧悬空访问。
    private static void ClearInteractionState(AtkResNode* nativeNode)
    {
        var stage = AtkStage.Instance();
        if (stage is null)
            return;

        var collisionManager = stage->AtkCollisionManager;
        if (collisionManager is not null)
        {
            var hovered = (AtkResNode*)collisionManager->IntersectingCollisionNode;
            while (hovered is not null && hovered != nativeNode)
                hovered = hovered->ParentNode;
            if (hovered is not null)
            {
                collisionManager->IntersectingCollisionNode = null;
                collisionManager->IntersectingAddon         = null;
            }
        }

        if (stage->AtkInputManager is not null)
        {
            var focused = stage->AtkInputManager->FocusedNode;
            var ancestor = focused;
            while (ancestor is not null && ancestor != nativeNode)
                ancestor = ancestor->ParentNode;
            if (ancestor is not null)
                stage->ClearNodeFocus(focused);
        }

        stage->ClearNodeFocus(nativeNode);
    }
}
