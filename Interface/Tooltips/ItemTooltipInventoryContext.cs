using Dalamud.Hooking;
using Dalamud.Utility;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using TreeTools.Lifecycle;

namespace OmniToolbox.Tooltips;

public sealed unsafe class ItemTooltipInventoryContext(HookRegistry hookRegistry) : IDisposable
{
    private Hook<AgentItemDetail.Delegates.OnItemHovered>? HoveredItemHook;

    private InventoryItem hoveredItem;
    private int           leaseCount;
    private bool          disposed;

    public IDisposable Acquire()
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (leaseCount == 0)
        {
            HoveredItemHook = hookRegistry.Register<AgentItemDetail.Delegates.OnItemHovered>(
                (nint)AgentItemDetail.MemberFunctionPointers.OnItemHovered,
                OnItemHovered);
        }

        leaseCount++;
        return new Lease(this);
    }

    public bool TryGet
    (
        uint              normalizedItemID,
        out InventoryItem item
    )
    {
        item = hoveredItem;
        return normalizedItemID != 0 && ItemUtil.GetBaseId(item.ItemId).ItemId == normalizedItemID;
    }

    public void Dispose()
    {
        if (disposed)
        {
            return;
        }

        disposed   = true;
        leaseCount = 0;
        ReleaseHook();
    }

    private bool OnItemHovered
    (
        AgentItemDetail* agent,
        InventoryItem**  outItem,
        InventoryType*   container,
        short*           slot,
        uint             itemID,
        uint             rowIDOrIndex,
        InventoryItem*   item
    )
    {
        var result = HoveredItemHook!.Original(agent, outItem, container, slot, itemID, rowIDOrIndex, item);
        hoveredItem = item == null ? default : *item;
        return result;
    }

    private void Release()
    {
        if (leaseCount == 0 || --leaseCount != 0)
        {
            return;
        }

        ReleaseHook();
    }

    private void ReleaseHook()
    {
        hookRegistry.Release(HoveredItemHook);
        HoveredItemHook = null;
        hoveredItem     = default;
    }

    private sealed class Lease(ItemTooltipInventoryContext owner) : IDisposable
    {
        private ItemTooltipInventoryContext? owner = owner;

        public void Dispose()
        {
            owner?.Release();
            owner = null;
        }
    }
}
