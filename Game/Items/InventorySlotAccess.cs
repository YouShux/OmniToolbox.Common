using FFXIVClientStructs.FFXIV.Client.Game;

namespace OmniToolbox.Items;

public static unsafe class InventorySlotAccess
{
    // 返回的原生槽位仅供当前游戏线程调用使用，物品身份和操作条件由调用方校验。
    public static bool TryGet
    (
        InventoryType      inventoryType,
        ushort             slot,
        out InventoryItem* item
    )
    {
        item = null;
        var manager = InventoryManager.Instance();
        if (manager == null)
            return false;

        var container = manager->GetInventoryContainer(inventoryType);
        if (container == null || !container->IsLoaded || slot >= container->Size)
            return false;

        item = container->GetInventorySlot(slot);
        return item != null;
    }

    public static uint GetOwnedCostCount(uint itemID)
    {
        if (itemID == 0)
            return 0;

        var currencyManager = CurrencyManager.Instance();
        if (currencyManager != null && currencyManager->HasItem(itemID))
            return currencyManager->GetItemCount(itemID);

        var inventoryManager = InventoryManager.Instance();
        if (inventoryManager == null)
            return 0;

        var nq = Math.Max(0, inventoryManager->GetInventoryItemCount(itemID));
        var hq = Math.Max(0, inventoryManager->GetInventoryItemCount(itemID, true));
        return (uint)Math.Min(uint.MaxValue, (long)nq + hq);
    }
}
