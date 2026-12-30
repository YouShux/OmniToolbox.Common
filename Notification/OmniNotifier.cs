using System.IO;
using System.Threading;
using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Game.Addon.Lifecycle.AddonArgTypes;
using Dalamud.Game.Gui.Toast;
using Dalamud.Game.Text;
using Dalamud.Interface.ImGuiNotification;
using Dalamud.Interface.Textures;
using Dalamud.Utility;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Lumina.Text.ReadOnly;
using OmenTools.OmenService;
using OmniToolbox.Config;
using DalamudSeString = Dalamud.Game.Text.SeStringHandling.SeString;
using DalamudSeStringBuilder = Dalamud.Game.Text.SeStringHandling.SeStringBuilder;

namespace OmniToolbox.Notifications;

public static unsafe class OmniNotifier
{
    private const string SCREEN_TEXT_ADDON_NAME          = "_ScreenText";
    private const uint   SCREEN_TEXT_TEMPLATE_NODE_ID    = 2;
    private const uint   SCREEN_TEXT_TEXT_NODE_ID        = 3;
    private const uint   SCREEN_TEXT_ICON_CONTAINER_ID   = 4;
    private const uint   SCREEN_TEXT_ICON_COMPONENT_ID   = 7;
    private const float  SCREEN_TEXT_ICON_GAP            = 6f;
    private const long   ICON_BANNER_LAYOUT_WINDOW_MS    = 30_000;

    private static readonly Lazy<ISharedImmediateTexture?> PluginIcon      = new(LoadPluginIcon);
    private static WindowsPopupNotifier?                   WindowsNotifier;
    private static UIConfig?                               Config;
    private static bool                                    ScreenTextListenerRegistered;
    private static long                                    LastIconBannerTick;

    private static readonly ReadOnlySeString ChatPrefix = new(
        new DalamudSeStringBuilder()
            .AddUiForeground(
                $"{(char)SeIconChar.BoxedLetterO}{(char)SeIconChar.BoxedLetterT}",
                10)
            .Build()
            .Encode());

    internal static void Configure(UIConfig? config)
    {
        Config = config;
        SyncScreenTextLayoutListener(config is not null);
    }

    public static void Chat
    (
        string  title,
        string? details = null
    ) => SendChat(title, details, forcePrefix: false);

    internal static void ChatWithPrefix
    (
        string  title,
        string? details = null
    ) => SendChat(title, details, forcePrefix: true);

    private static void SendChat(string title, string? details, bool forcePrefix)
    {
        if (string.IsNullOrWhiteSpace(title))
        {
            return;
        }

        var builder = new DalamudSeStringBuilder()
            .Append(title);
        if (!string.IsNullOrWhiteSpace(details))
        {
            builder.Append("\n").Append(details);
        }

        SendChat(new XivChatEntry { Message = builder.Build() }, forcePrefix);
    }

    public static void Chat(DalamudSeString message)
        => Chat(new XivChatEntry { Message = message });

    public static void ChatError(string message)
    {
        if (string.IsNullOrWhiteSpace(message))
            return;

        Chat(new XivChatEntry
        {
            Type = XivChatType.ErrorMessage,
            Message = new DalamudSeStringBuilder().Append(message).Build()
        });
    }

    public static void Chat(XivChatEntry entry) => SendChat(entry, forcePrefix: false);

    private static void SendChat(XivChatEntry entry, bool forcePrefix)
    {
        if (entry.Message.Payloads.Count == 0)
        {
            return;
        }

        using var rented = new RentedSeStringBuilder();
        var builder = rented.Builder;
        if (forcePrefix || Config?.ShowOTPrefix != false)
            builder.Append(ChatPrefix).Append(" ");
        builder.Append(new ReadOnlySeString(entry.Message.Encode()));
        entry.Message = builder.ToReadOnlySeString().ToDalamudString();
        NotifyHelper.Chat(entry);
    }

    public static void Banner(string content) => Banner(content, 0);

    public static void Banner(string content, uint iconID)
    {
        if (string.IsNullOrWhiteSpace(content))
        {
            return;
        }

        if (iconID != 0)
        {
            Volatile.Write(ref LastIconBannerTick, Environment.TickCount64);
        }

        NotifyHelper.ToastQuest(content, new QuestToastOptions { IconId = iconID });
    }

    internal static float ComputeScreenTextIconContainerX
    (
        float textParentX,
        float textNodeX,
        float textNodeWidth,
        float renderedTextWidth,
        float iconNodeX,
        float iconNodeWidth,
        float iconNodeScaleX,
        float iconContainerScaleX
    )
    {
        var textLeft = textParentX + textNodeX + (textNodeWidth - renderedTextWidth) * 0.5f;
        var containerScale = iconContainerScaleX > 0f ? iconContainerScaleX : 1f;
        var iconScale = iconNodeScaleX > 0f ? iconNodeScaleX : 1f;
        var iconRightInSlot = (iconNodeX + iconNodeWidth * iconScale) * containerScale;
        return textLeft - iconRightInSlot - SCREEN_TEXT_ICON_GAP;
    }

    private static void SyncScreenTextLayoutListener(bool enabled)
    {
        if (DalamudServices.AddonLifecycle is not { } lifecycle)
        {
            ScreenTextListenerRegistered = false;
            return;
        }

        if (enabled)
        {
            if (ScreenTextListenerRegistered)
            {
                return;
            }

            lifecycle.RegisterListener(AddonEvent.PreDraw, SCREEN_TEXT_ADDON_NAME, OnScreenTextPreDraw);
            ScreenTextListenerRegistered = true;
            return;
        }

        if (!ScreenTextListenerRegistered)
        {
            return;
        }

        lifecycle.UnregisterListener(AddonEvent.PreDraw, SCREEN_TEXT_ADDON_NAME, OnScreenTextPreDraw);
        ScreenTextListenerRegistered = false;
        Volatile.Write(ref LastIconBannerTick, 0);
    }

    // 原生 _ScreenText（Text0）在重排图标位置时将文本宽误除以 sqrt(ScaleX^2 + ScaleY^2)（约 1.414），
    // 导致 100%–125% 缩放下长文本向左扩张超过图标右缘而重叠；此处仅在确有侵占时左移图标容器。
    private static void OnScreenTextPreDraw(AddonEvent type, AddonArgs args)
    {
        var lastTick = Volatile.Read(ref LastIconBannerTick);
        if (lastTick == 0 || Environment.TickCount64 - lastTick > ICON_BANNER_LAYOUT_WINDOW_MS)
        {
            return;
        }

        var addon = (AtkUnitBase*)args.Addon.Address;
        if (addon == null || !addon->IsVisible)
        {
            return;
        }

        var uld = &addon->UldManager;
        for (var index = 0; index < uld->NodeListCount; index++)
        {
            var node = uld->NodeList[index];
            if (node == null || !node->IsVisible() || node->NodeId == SCREEN_TEXT_TEMPLATE_NODE_ID)
            {
                continue;
            }

            var componentNode = node->GetAsAtkComponentNode();
            if (componentNode == null || componentNode->Component == null)
            {
                continue;
            }

            var slotUld = &componentNode->Component->UldManager;
            var textResNode = slotUld->SearchNodeById(SCREEN_TEXT_TEXT_NODE_ID);
            var textNode = textResNode == null ? null : textResNode->GetAsAtkTextNode();
            var iconContainer = slotUld->SearchNodeById(SCREEN_TEXT_ICON_CONTAINER_ID);
            var iconNode = slotUld->SearchNodeById(SCREEN_TEXT_ICON_COMPONENT_ID);
            if (textNode == null || iconContainer == null || iconNode == null ||
                !iconContainer->IsVisible() || !iconNode->IsVisible())
            {
                continue;
            }

            ushort textWidth = 0;
            ushort textHeight = 0;
            textNode->GetTextDrawSize(&textWidth, &textHeight, considerScale: false);
            if (textWidth == 0)
            {
                continue;
            }

            var textParentX = textNode->ParentNode != null ? textNode->ParentNode->X : 0f;
            var desiredIconX = ComputeScreenTextIconContainerX(
                textParentX,
                textNode->X,
                textNode->Width,
                textWidth,
                iconNode->X,
                iconNode->Width,
                iconNode->ScaleX,
                iconContainer->ScaleX);
            if (float.IsFinite(desiredIconX) && iconContainer->X > desiredIconX + 0.5f)
            {
                iconContainer->SetXFloat(desiredIconX);
            }
        }
    }

    public static void Popup
    (
        string           title,
        string           content,
        NotificationType type = NotificationType.Info,
        bool             usePluginIcon = true,
        bool             notifyWhenBackground = true
    )
    {
        if (string.IsNullOrWhiteSpace(content))
        {
            return;
        }

        var resolvedTitle = string.IsNullOrWhiteSpace(title) ? content : title;
        if (notifyWhenBackground && !GameState.IsForeground)
        {
            WindowsNotifier?.Show(resolvedTitle, content);
        }

        DalamudServices.NotificationManager.AddNotification(
            new()
            {
                Title = resolvedTitle,
                Content = content,
                Type = type,
                InitialDuration = TimeSpan.FromSeconds(6),
                Minimized = false,
                IconTexture = usePluginIcon ? PluginIcon.Value : null
            });
    }

    public static void InitializeWindowsNotifications(string iconPath)
    {
        WindowsNotifier?.Dispose();
        WindowsNotifier = new(iconPath);
    }

    public static void DisposeWindowsNotifications()
    {
        WindowsNotifier?.Dispose();
        WindowsNotifier = null;
    }

    private static ISharedImmediateTexture? LoadPluginIcon()
    {
        var path = Path.Combine(
            DalamudServices.PluginInterface.AssemblyLocation.DirectoryName ?? string.Empty,
            "images",
            "icon.png");
        return File.Exists(path) ? DalamudServices.TextureProvider.GetFromFile(path) : null;
    }
}
