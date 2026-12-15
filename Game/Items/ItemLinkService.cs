using Dalamud.Utility;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using Lumina.Excel.Sheets;
using OmenTools.Interop.Game.Lumina;

namespace OmniToolbox.Items;

public static unsafe class ItemLinkService
{
    public static bool TryInsert(uint itemID)
    {
        var agent = AgentChatLog.Instance();
        var baseItemID = ItemUtil.GetBaseId(itemID).ItemId;
        if (baseItemID == 0 ||
            agent == null ||
            !LuminaGetter.TryGetRow<Item>(baseItemID, out _))
        {
            return false;
        }

        agent->LinkItem(itemID);
        return true;
    }
}
