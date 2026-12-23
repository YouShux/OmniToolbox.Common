using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Game.Addon.Lifecycle.AddonArgTypes;
using Dalamud.Interface.Textures;
using Dalamud.Interface.Textures.TextureWraps;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using OmenTools.Extensions;
using OmenTools.Interop.Game.Helpers;
using OmniToolbox.Config;
using OmniToolbox.NativeUI;
using OmniToolbox.UI.Controls;
using OmniToolbox.UI.Theme;
using TreeTools.Lifecycle;
using static OmniToolbox.Items.ItemPreviewService;

namespace OmniToolbox.Items;

internal sealed unsafe class ItemDetailImagePreview : IDisposable
{
    private readonly ItemImagePreviewConfig config;
    private readonly ItemPreviewService     itemPreviewService;
    private readonly AddonEventRegistry     addonEvents        = new(DalamudServices.AddonLifecycle);
    private ISharedImmediateTexture[]       previewTextures    = [];
    private IDalamudTextureWrap?[]          resolvedTextures   = new IDalamudTextureWrap?[16];
    private ItemPreviewImage?               preview;
    private uint                            currentItemID;
    private long                            nextRetryTick;
    private bool                            lookupPending;
    private bool                            drawRegistered;
    private bool                            disposed;

    public ItemDetailImagePreview
    (
        ItemImagePreviewConfig config,
        ItemPreviewService     itemPreviewService
    )
    {
        this.config             = config;
        this.itemPreviewService = itemPreviewService;

        try
        {
            addonEvents.Register(AddonEvent.PostUpdate, ADDON_NAME, OnItemDetailUpdate);
            addonEvents.Register(AddonEvent.PreFinalize, ADDON_NAME, OnItemDetailFinalize);
            DalamudServices.PluginInterface.UiBuilder.Draw += Draw;
            drawRegistered = true;
            Refresh();
        }
        catch
        {
            if (drawRegistered)
            {
                DalamudServices.PluginInterface.UiBuilder.Draw -= Draw;
                drawRegistered = false;
            }

            addonEvents.Dispose();
            throw;
        }
    }

    public void Refresh() => UpdateCurrentItem(true);

    public void Dispose()
    {
        if (disposed)
        {
            return;
        }

        disposed = true;
        try
        {
            addonEvents.Dispose();
        }
        finally
        {
            if (drawRegistered)
            {
                DalamudServices.PluginInterface.UiBuilder.Draw -= Draw;
                drawRegistered = false;
            }

            ClearCurrentItem();
        }
    }

    private void OnItemDetailUpdate
    (
        AddonEvent _,
        AddonArgs  args
    ) => UpdateCurrentItem(false);

    private void OnItemDetailFinalize
    (
        AddonEvent _,
        AddonArgs  args
    ) => ClearCurrentItem();

    private void UpdateCurrentItem(bool force)
    {
        try
        {
            var agent = AgentItemDetail.Instance();
            if (agent == null || agent->ItemId == 0)
            {
                ClearCurrentItem();
                return;
            }

            var itemID = agent->ItemId;
            if (!force &&
                itemID == currentItemID &&
                (!lookupPending || Environment.TickCount64 < nextRetryTick))
            {
                return;
            }

            currentItemID = itemID;
            switch (itemPreviewService.ResolveImagePreview(itemID, config, out var image))
            {
                case ItemPreviewImageLookup.Found:
                    preview = image;
                    previewTextures = new ISharedImmediateTexture[image.Layers.Length];
                    for (var i = 0; i < image.Layers.Length; i++)
                    {
                        previewTextures[i] = DalamudServices.TextureProvider.GetFromGame(image.Layers[i].TexturePath);
                    }

                    lookupPending = false;
                    break;
                case ItemPreviewImageLookup.Pending:
                    ClearImage();
                    lookupPending = true;
                    nextRetryTick = Environment.TickCount64 + 500;
                    break;
                default:
                    ClearImage();
                    lookupPending = false;
                    break;
            }
        }
        catch (Exception)
        {
            ClearImage();
            lookupPending = false;
        }
    }

    private void Draw()
    {
        if (lookupPending && Environment.TickCount64 >= nextRetryTick)
        {
            UpdateCurrentItem(true);
        }

        if (preview is not { } image ||
            image.Layers.Length == 0 ||
            previewTextures.Length != image.Layers.Length)
        {
            return;
        }

        var addon = AddonHelper.GetByName(ADDON_NAME);
        if (!NativeAddonExtensions.IsDrawn(addon) ||
            addon->WindowNode == null ||
            !addon->WindowNode->AtkResNode.GetVisibility())
        {
            return;
        }

        if (resolvedTextures.Length < previewTextures.Length)
        {
            resolvedTextures = new IDalamudTextureWrap?[previewTextures.Length];
        }

        for (var i = 0; i < previewTextures.Length; i++)
        {
            if (previewTextures[i].GetWrapOrDefault() is not { } wrap)
            {
                Array.Clear(resolvedTextures, 0, i);
                return;
            }

            resolvedTextures[i] = wrap;
        }

        try
        {
            var scale = Math.Clamp(config.Scale, 0.1f, 3f);
            var nativeScale = addon->WindowNode->AtkResNode.GetScale().X;
            var hasCanvas = image.CanvasSize.X > 0f && image.CanvasSize.Y > 0f;
            var sourceSize = hasCanvas
                ? image.CanvasSize
                : new Vector2(resolvedTextures[0]!.Width, resolvedTextures[0]!.Height);
            var baseMaxSize = image.Kind switch
            {
                ItemPreviewImageKind.PortraitPlate => 340f,
                ItemPreviewImageKind.FacePaint when image.Layers.Length > 1 => 320f,
                ItemPreviewImageKind.Barding or
                ItemPreviewImageKind.Glasses or
                ItemPreviewImageKind.SoulShard => 160f,
                ItemPreviewImageKind.Minion or
                ItemPreviewImageKind.Hairstyle or
                ItemPreviewImageKind.FashionAccessory or
                ItemPreviewImageKind.FacePaint or
                ItemPreviewImageKind.Bestiary => 192f,
                _ => 240f
            };
            var imageSize = OmniTheme.FitImageSize(sourceSize, baseMaxSize * nativeScale * scale);
            var viewport = ImGui.GetMainViewport();
            var displaySize = viewport.Size;
            if (displaySize.X <= 0f || displaySize.Y <= 0f)
            {
                return;
            }

            var gap = 6f * nativeScale * scale;
            var tooltipPosition = addon->WindowNode->AtkResNode.GetPosition();
            var tooltipSize = addon->WindowNode->AtkResNode.GetSize();
            var rightStart = MathF.Max(0f, tooltipPosition.X + tooltipSize.X + gap);
            var leftEnd = MathF.Min(displaySize.X, tooltipPosition.X - gap);
            var rightSpace = MathF.Max(0f, displaySize.X - rightStart);
            var leftSpace = MathF.Max(0f, leftEnd);
            var showOnRight = rightSpace >= imageSize.X ||
                              (leftSpace < imageSize.X && rightSpace >= leftSpace);
            var availableWidth = showOnRight ? rightSpace : leftSpace;
            if (availableWidth <= 0f)
            {
                return;
            }

            imageSize *= MathF.Min(1f, MathF.Min(availableWidth / imageSize.X, displaySize.Y / imageSize.Y));
            var position = viewport.Pos + new Vector2(
                showOnRight ? rightStart : leftEnd - imageSize.X,
                Math.Clamp(
                    tooltipPosition.Y - (image.Kind == ItemPreviewImageKind.Mount ? 22f * nativeScale * scale : 0f),
                    0f,
                    MathF.Max(0f, displaySize.Y - imageSize.Y)));
            var drawList = ImGui.GetForegroundDrawList(viewport);
            if (image.ClipToCanvas)
            {
                drawList.PushClipRect(position, position + imageSize, true);
            }

            if (image.UseIconFrame)
            {
                var layer = image.Layers[0];
                var iconMin = position + imageSize * new Vector2(0.042f, 0.042f);
                var iconMax = position + imageSize - imageSize * new Vector2(0.042f, 0.078f);
                drawList.AddImage(resolvedTextures[0]!.Handle, iconMin, iconMax, layer.UvMin, layer.UvMax);
                FramedGameIcon.DrawFrame(drawList, position, imageSize);
            }
            else if (hasCanvas)
            {
                var layerScale = imageSize / image.CanvasSize;
                for (var i = 0; i < image.Layers.Length; i++)
                {
                    var layer = image.Layers[i];
                    var layerMin = position + layer.Position * layerScale;
                    var layerMax = layerMin + layer.Size * layerScale;
                    drawList.AddImage(resolvedTextures[i]!.Handle, layerMin, layerMax, layer.UvMin, layer.UvMax);
                }
            }
            else
            {
                var layer = image.Layers[0];
                drawList.AddImage(resolvedTextures[0]!.Handle, position, position + imageSize, layer.UvMin, layer.UvMax);
            }

            if (image.ClipToCanvas)
            {
                drawList.PopClipRect();
            }

            var statusSize = MathF.Min(imageSize.X, imageSize.Y) * 0.3f;
            var statusMin = position + imageSize - new Vector2(statusSize);
            FramedGameIcon.DrawCollectionStatus(
                drawList,
                statusMin,
                position + imageSize,
                image.IsUnlocked);
        }
        finally
        {
            Array.Clear(resolvedTextures, 0, previewTextures.Length);
        }
    }

    private void ClearCurrentItem()
    {
        currentItemID = 0;
        lookupPending = false;
        ClearImage();
    }

    private void ClearImage()
    {
        preview         = null;
        previewTextures = [];
    }

    #region 常量

    private const string ADDON_NAME = "ItemDetail";

    #endregion
}
