using System.Diagnostics.CodeAnalysis;
using Dalamud.Game.Text;
using Dalamud.Utility;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using Lumina.Text.ReadOnly;
using OmenTools.Dalamud.Services.Game.Object.Abstractions.ObjectKinds;
using OmenTools.Info.Game.Data;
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

    private static ReadOnlySeString CreatePrefix()
    {
        using var prefix = new RentedSeStringBuilder();
        return prefix.Builder.PushColorType(10)
            .Append($"{(char)SeIconChar.BoxedLetterO}{(char)SeIconChar.BoxedLetterT}")
            .PopColorType().ToReadOnlySeString();
    }
}
