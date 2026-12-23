using System.Diagnostics.CodeAnalysis;
using Dalamud.Game.Text;
using Dalamud.Game.Text.SeStringHandling;
using Dalamud.Utility;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using Lumina.Text.ReadOnly;
using OmenTools.Dalamud.Services.Game.Object.Abstractions.ObjectKinds;
using OmenTools.Extensions;
using OmenTools.Info.Game.Data;
using OmenTools.Interop.Game.Lumina;
using OmenTools.OmenService;
using OmniToolbox.Config;

namespace OmniToolbox.UI;

internal static class OmniContextMenu
{
    private static readonly ReadOnlySeString DefaultPrefix = CreatePrefix();
    private static UIConfig? Config;

    public static ReadOnlySeString? Prefix => Config?.ShowOTPrefix == false ? (ReadOnlySeString?)null : DefaultPrefix;

    internal static void Configure(UIConfig? config) => Config = config;

    public static unsafe uint GetTargetItemID(ContextMenuOpenedArgs args)
    {
        var targetItemID = args.TargetItem?.ItemID ?? 0;
        if (targetItemID != 0 || args.Addon is null || args.Addon->NameString != "DailyQuestSupply")
            return targetItemID;

        var agent = AgentDailyQuestSupply.Instance();
        return agent == null ? 0 : ItemUtil.GetBaseId(agent->ContextMenuItemId).ItemId;
    }

    public static unsafe bool TryGetTargetPlayer
    (
        ContextMenuOpenedArgs                      args,
        [NotNullWhen(true)] out ContextMenuPlayerTarget? player
    )
    {
        player = null;
        if (args.InventoryAgentContext != null || args.IsTargetItem)
            return false;

        if (args.TargetPlayer is { HomeWorldID: > 0 and <= ushort.MaxValue } resolved)
        {
            var resolvedName = resolved.Name.Trim();
            if (resolvedName.Length > 0 && Worlds.IsPlayableWorld(resolved.HomeWorldID))
            {
                player = resolvedName.Length == resolved.Name.Length
                    ? resolved
                    : resolved with { Name = resolvedName };
                return true;
            }
        }

        // 副本内等原生社交菜单项被屏蔽的场景下，OmenTools 不会填充 TargetPlayer；回退读取 AgentContext 原始目标。
        if (args.TargetObjectID != 0 &&
            DalamudServices.ObjectTable.SearchByID(args.TargetObjectID) is { } targetObject)
        {
            if (targetObject is not IPlayerCharacter scenePlayer)
                return false;

            var sceneName = scenePlayer.Name.Trim();
            var sceneWorldID = scenePlayer.HomeWorld.RowId;
            if (sceneName.Length == 0 || !Worlds.IsPlayableWorld(sceneWorldID))
                return false;

            player = new()
            {
                Name        = sceneName,
                HomeWorldID = sceneWorldID
            };
            return true;
        }

        var context = args.DefaultAgentContext;
        if (context == null)
            return false;

        var name = context->TargetName.ToString().Trim();
        var homeWorldID = context->TargetHomeWorldId;
        if (name.Length == 0 || homeWorldID <= 0 || !Worlds.IsPlayableWorld((uint)homeWorldID))
            return false;

        player = new()
        {
            Name        = name,
            HomeWorldID = (uint)homeWorldID,
            ContentID   = context->TargetContentId,
            AccountID   = context->TargetAccountId
        };
        return true;
    }

    public static unsafe bool TryResolveOtherPlayer
    (
        ContextMenuOpenedArgs args,
        ulong                 ownerContentID,
        out string            playerName,
        out ushort            worldID,
        bool                  includePartyList = false
    )
    {
        playerName = string.Empty;
        worldID    = 0;

        if (args.DefaultAgentContext == null)
            return false;

        var addonName = args.Addon == null ? null : args.Addon->NameString;
        if (!IsSupportedPlayerContextAddon(addonName, includePartyList))
            return false;

        if (IsChatLogAddon(addonName) && IsChatTabMenu(args.DefaultAgentContext))
            return false;

        if (!TryGetTargetPlayer(args, out var targetPlayer) ||
            targetPlayer.IsLocalPlayer ||
            (targetPlayer.ContentID != 0 && targetPlayer.ContentID == ownerContentID))
            return false;

        playerName = targetPlayer.Name;
        worldID    = (ushort)targetPlayer.HomeWorldID;
        if (DalamudServices.ObjectTable.LocalPlayer is { } localPlayer &&
            localPlayer.HomeWorld.RowId == worldID &&
            string.Equals(localPlayer.Name, playerName, StringComparison.Ordinal))
            return false;

        return true;
    }

    public static ReadOnlySeString BuildPlayerLinkSeString
    (
        string playerName,
        ushort worldID
    )
    {
        var worldName = LuminaWrapper.GetWorldName(worldID);
        if (string.IsNullOrWhiteSpace(worldName))
        {
            using var fallback = new RentedSeStringBuilder();
            return fallback.Builder.Append($"{playerName} (#{worldID})").ToReadOnlySeString();
        }

        using var display = new RentedSeStringBuilder();
        display.Builder
            .Append(playerName)
            .AppendIcon((uint)BitmapFontIcon.CrossWorld)
            .Append(worldName);
        return ReadOnlySeString.CreatePlayerLink(playerName, worldID, display.ToReadOnlySeString());
    }

    private static bool IsSupportedPlayerContextAddon
    (
        string? addonName,
        bool    includePartyList
    ) =>
        addonName is null or
            "_TargetInfo" or
            "_TargetInfoMainTarget" or
            "_TargetInfoTargetTarget" or
            "_FocusTargetInfo" or
            "ChatLog" or
            "ChatLogPanel_0" or
            "ChatLogPanel_1" or
            "ChatLogPanel_2" or
            "ChatLogPanel_3" ||
        (includePartyList && addonName == "_PartyList");

    private static bool IsChatLogAddon(string? addonName) =>
        addonName is "ChatLog" or
            "ChatLogPanel_0" or
            "ChatLogPanel_1" or
            "ChatLogPanel_2" or
            "ChatLogPanel_3";

    private static unsafe bool IsChatTabMenu(AgentContext* agentContext)
    {
        var contextMenu = agentContext->CurrentContextMenu;
        if (contextMenu == null || contextMenu->EventParams[0].Int <= 0)
            return false;

        var firstText = contextMenu->EventParams[8].GetValueAsString();
        return firstText.Equals(LuminaWrapper.GetAddonText(ADDON_TEXT_LOG_FILTERS), StringComparison.OrdinalIgnoreCase);
    }

    private static ReadOnlySeString CreatePrefix()
    {
        using var prefix = new RentedSeStringBuilder();
        return prefix.Builder.PushColorType(10)
            .Append($"{(char)SeIconChar.BoxedLetterO}{(char)SeIconChar.BoxedLetterT}")
            .PopColorType().ToReadOnlySeString();
    }

    private const uint ADDON_TEXT_LOG_FILTERS = 370;
}
