using Dalamud.Game.Text;
using Dalamud.Utility;
using FFXIVClientStructs.FFXIV.Client.System.Framework;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using Lumina.Excel.Sheets;
using OmenTools.Interop.Game.Lumina;
using OmenTools.OmenService;
using OmniToolbox.Host;

namespace OmniToolbox.Items;

public static unsafe class ItemLinkService
{
    private const uint   ITEM_LINK_TEXT_PARAM_ROW_ID = 1096;
    private const string DEFAULT_ITEM_LINK_TOKEN     = "<item>";

    private static uint lastDispatchedFrame  = uint.MaxValue;
    private static uint lastDispatchedItemID;

    internal static bool IsSendingItemLink { get; private set; }

    public static bool TryInsert(uint itemID)
    {
        var agent = AgentChatLog.Instance();
        var uiModule = UIModule.Instance();
        var baseItem = ItemUtil.GetBaseId(itemID);
        if (baseItem.ItemId == 0 ||
            baseItem.Kind == ItemKind.EventItem ||
            agent == null ||
            uiModule == null ||
            DalamudServices.IsUnloading ||
            DalamudServices.Framework is null ||
            !LuminaGetter.TryGetRow<Item>(baseItem.ItemId, out var itemRow))
        {
            return false;
        }

        var nativeFramework = Framework.Instance();
        var currentFrame = nativeFramework is not null ? nativeFramework->FrameCounter : uint.MaxValue;
        if (ShouldSkipDuplicateDispatch(currentFrame, itemID, lastDispatchedFrame, lastDispatchedItemID))
        {
            return false;
        }

        lastDispatchedFrame  = currentFrame;
        lastDispatchedItemID = itemID;

        var baseName = DalamudServices.SeStringEvaluator is { } evaluator
            ? evaluator.Evaluate(itemRow.Name).ToString()
            : itemRow.Name.ExtractText();
        var linkedName = FormatLinkedItemName(baseName, baseItem.Kind);
        var linkedQuality = ResolveLinkedItemQuality(itemRow.Rarity);
        var placeholder = ResolveItemLinkPlaceholder();

        // 统一派发至主游戏帧提交，避免在 ImGui Draw 或原生菜单回调内重入聊天发送流程。
        _ = DalamudServices.Framework.RunOnTick(() => SendLinkedItem(itemID, linkedName, linkedQuality, placeholder));
        return true;
    }

    internal static bool ShouldSkipDuplicateDispatch
    (
        uint currentFrame,
        uint itemID,
        uint previousFrame,
        uint previousItemID
    ) => currentFrame != uint.MaxValue && currentFrame == previousFrame && itemID == previousItemID;

    internal static string FormatLinkedItemName
    (
        string   baseName,
        ItemKind kind
    ) => kind switch
    {
        ItemKind.Hq          => $"{baseName}{(char)SeIconChar.HighQuality}",
        ItemKind.Collectible => $"{baseName}{(char)SeIconChar.Collectible}",
        _                    => baseName
    };

    // 对齐原生 AgentChatLog::LinkItem（0x140EE2500）：Rarity 落于 1..8 时沿用，否则回落 1。
    internal static byte ResolveLinkedItemQuality(byte rarity) => (byte)(rarity - 1) <= 7 ? rarity : (byte)1;

    private static string ResolveItemLinkPlaceholder()
    {
        if (LuminaGetter.TryGetRow<TextCommandParam>(ITEM_LINK_TEXT_PARAM_ROW_ID, out var param))
        {
            var token = param.Param.ExtractText();
            if (!string.IsNullOrWhiteSpace(token))
            {
                return token;
            }
        }

        return DEFAULT_ITEM_LINK_TOKEN;
    }

    private static void SendLinkedItem
    (
        uint   itemID,
        string linkedName,
        byte   linkedQuality,
        string placeholder
    )
    {
        if (DalamudServices.IsUnloading || DalamudServices.ClientState is not { IsLoggedIn: true })
        {
            return;
        }

        var agent = AgentChatLog.Instance();
        if (agent == null || UIModule.Instance() == null || string.IsNullOrEmpty(linkedName))
        {
            return;
        }

        // 原生 <item> 展开（RaptureTextModule case 0x448）仅读取 AgentChatLog 的 LinkedItem/Quality/Name；
        // 暂存并还原旧值可避免干扰聊天输入框文本、焦点状态或背包预先展示的未发送物品。
        var previousItem = agent->LinkedItem;
        var previousName = agent->LinkedItemName.AsSpan().ToArray();

        IsSendingItemLink = true;
        try
        {
            agent->LinkedItem.Clear();
            agent->LinkedItem.SetItemId(itemID, true);
            agent->LinkedItem.LinkedItemQuality = linkedQuality;
            agent->LinkedItemName.SetString(linkedName);

            ChatManager.Instance().SendMessage(placeholder, saveToHistory: false);
        }
        finally
        {
            IsSendingItemLink = false;
            agent->LinkedItem = previousItem;
            if (previousName.Length == 0)
            {
                agent->LinkedItemName.Clear();
            }
            else
            {
                byte[] restoredName = [.. previousName, 0];
                agent->LinkedItemName.SetString(restoredName);
            }
        }
    }
}
