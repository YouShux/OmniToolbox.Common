using Dalamud.Utility;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using FFXIVClientStructs.FFXIV.Component.Exd;
using Lumina.Excel.Sheets;
using OmenTools.Info.Game.ItemSource;
using OmenTools.Info.Game.ItemSource.Enums;
using OmenTools.Interop.Game.Lumina;
using OmniToolbox.Collections;
using OmniToolbox.Config;
using Character = FFXIVClientStructs.FFXIV.Client.Game.Character.Character;

namespace OmniToolbox.Items;

public sealed unsafe partial class ItemPreviewService
{
    private readonly Dictionary<(uint HairstyleID, uint ItemID), uint>       hairstyleIconCache       = [];
    private (byte Tribe, byte Sex)?                                          hairstyleIconCachePlayer;
    private Dictionary<(byte UnlockType, uint Criteria), PortraitPreview>?   portraitPreviewCache;

    public uint ResolveCollectionIcon(CollectionEntry item)
    {
        if (item.Type != CollectionType.Hairstyle || item.ItemID is not { } itemID)
        {
            return item.IconID;
        }

        var character = GetLocalCharacter();
        if (character == null)
        {
            return item.IconID;
        }

        var player = (character->DrawData.CustomizeData.Tribe, character->DrawData.CustomizeData.Sex);
        if (hairstyleIconCachePlayer != player)
        {
            hairstyleIconCachePlayer = player;
            hairstyleIconCache.Clear();
        }

        var key = (item.ID, itemID);
        if (hairstyleIconCache.TryGetValue(key, out var iconID))
        {
            return iconID;
        }

        iconID                  = ResolveHairstyleForIcon(item.ID, character)?.Icon ?? item.IconID;
        hairstyleIconCache[key] = iconID;
        return iconID;
    }

    internal ItemPreviewImageLookup ResolveImagePreview
    (
        CollectionEntry        entry,
        ItemImagePreviewConfig config,
        out ItemPreviewImage   preview
    )
    {
        if (entry.ItemID is { } itemID)
        {
            var result = ResolveImagePreview(itemID, config, out preview);
            if (result != ItemPreviewImageLookup.NotFound)
            {
                return result;
            }
        }

        preview = default;
        switch (entry.Type)
        {
            case CollectionType.Mount when config.ShowMounts &&
                                           LuminaGetter.TryGetRow<Mount>(entry.ID, out var mount) &&
                                           mount.Icon != 0:
                preview = ItemPreviewImage.Single(
                    BuildImageTexturePath(mount.Icon + 64_000U, true),
                    ItemPreviewImageKind.Mount,
                    entry.IsUnlocked);
                return ItemPreviewImageLookup.Found;
            case CollectionType.Minion when config.ShowMinions &&
                                            LuminaGetter.TryGetRow<Lumina.Excel.Sheets.Companion>(entry.ID, out var minion) &&
                                            minion.Icon != 0:
                preview = ItemPreviewImage.Single(
                    BuildImageTexturePath(minion.Icon + 64_000U, true),
                    ItemPreviewImageKind.Minion,
                    entry.IsUnlocked);
                return ItemPreviewImageLookup.Found;
            case CollectionType.Hairstyle when config.ShowHairstyles:
                var character = GetLocalCharacter();
                if (character == null ||
                    ResolveHairstyleForIcon(entry.ID, character) is not { } hairstyle)
                {
                    return ItemPreviewImageLookup.NotFound;
                }

                preview = ItemPreviewImage.Single(
                    BuildImageTexturePath(hairstyle.Icon, true),
                    ItemPreviewImageKind.Hairstyle,
                    entry.IsUnlocked);
                return ItemPreviewImageLookup.Found;
            case CollectionType.FashionAccessory when config.ShowFashionAccessories &&
                                                      LuminaGetter.TryGetRow<Ornament>(entry.ID, out var ornament) &&
                                                      ornament.Icon != 0:
                preview = ItemPreviewImage.Single(
                    BuildImageTexturePath(ornament.Icon + 59_000U, true),
                    ItemPreviewImageKind.FashionAccessory,
                    entry.IsUnlocked);
                return ItemPreviewImageLookup.Found;
            case CollectionType.TripleTriadCard when config.ShowTripleTriadCards &&
                                                     entry.ID != 0 &&
                                                     LuminaGetter.TryGetRow<TripleTriadCard>(entry.ID, out _):
                preview = ItemPreviewImage.Single(
                    BuildImageTexturePath(TRIPLE_TRIAD_CARD_ICON_BASE + entry.ID, true),
                    ItemPreviewImageKind.TripleTriadCard,
                    entry.IsUnlocked);
                return ItemPreviewImageLookup.Found;
            default:
                return ItemPreviewImageLookup.NotFound;
        }
    }

    internal ItemPreviewImageLookup ResolveImagePreview
    (
        uint                   itemID,
        ItemImagePreviewConfig config,
        out ItemPreviewImage   preview
    )
    {
        preview = default;
        itemID  = ItemUtil.GetBaseId(itemID).ItemId;
        if (itemID == 0)
        {
            return ItemPreviewImageLookup.NotFound;
        }

        if (TryResolveDirectImage(itemID, config, out preview))
        {
            return ItemPreviewImageLookup.Found;
        }

        if (!config.ShowExchangeRewards)
        {
            return ItemPreviewImageLookup.NotFound;
        }

        var exchangeItems = ItemSourceInfo.QueryExchangeItems(itemID);
        if (exchangeItems.State == ItemSourceQueryState.Building)
        {
            return ItemPreviewImageLookup.Pending;
        }

        if (exchangeItems.State != ItemSourceQueryState.Ready || exchangeItems.Data is null)
        {
            return ItemPreviewImageLookup.NotFound;
        }

        foreach (var exchangeItem in exchangeItems.Data.Items)
        {
            if (TryResolveDirectImage(exchangeItem.ItemID, config, out preview))
            {
                return ItemPreviewImageLookup.Found;
            }
        }

        return ItemPreviewImageLookup.NotFound;
    }

    private bool TryResolveDirectImage
    (
        uint                   itemID,
        ItemImagePreviewConfig config,
        out ItemPreviewImage   preview
    )
    {
        preview = default;
        var hasItem = LuminaGetter.TryGetRow<Item>(itemID, out var item);
        if (config.ShowPaintings &&
            hasItem &&
            item.ItemUICategory.RowId == 95 &&
            LuminaGetter.TryGetRow<Picture>(item.AdditionalData.RowId, out var picture) &&
            picture.Image > 0)
        {
            preview = ItemPreviewImage.Single(
                BuildImageTexturePath((uint)picture.Image, false),
                ItemPreviewImageKind.Painting,
                false);
            return true;
        }

        if (config.ShowTripleTriadCards &&
            hasItem &&
            item.ItemAction.IsValid &&
            item.ItemAction.Value.Action.RowId == (uint)ItemActionKind.TripleTriadCard)
        {
            var cardID = (uint)item.ItemAction.Value.Data[0];
            if (cardID != 0 && LuminaGetter.TryGetRow<TripleTriadCard>(cardID, out var card))
            {
                preview = ItemPreviewImage.Single(
                    BuildImageTexturePath(TRIPLE_TRIAD_CARD_ICON_BASE + cardID, true),
                    ItemPreviewImageKind.TripleTriadCard,
                    DalamudServices.UnlockState.IsTripleTriadCardUnlocked(card));
                return true;
            }
        }

        if (config.ShowPortraits &&
            hasItem &&
            TryResolvePortraitImage(item, out preview))
        {
            return true;
        }

        if (config.ShowFacePaints &&
            hasItem &&
            TryResolveFacePaintImage(item, out preview))
        {
            return true;
        }

        if (!itemPreviewTargets.TryGetValue(itemID, out var target))
        {
            return false;
        }

        switch (target.Type)
        {
            case CollectionType.Mount when config.ShowMounts &&
                                                LuminaGetter.TryGetRow<Mount>(target.ID, out var mount) &&
                                                mount.Icon != 0:
                var playerState = PlayerState.Instance();
                preview = ItemPreviewImage.Single(
                    BuildImageTexturePath(mount.Icon + 64_000U, true),
                    ItemPreviewImageKind.Mount,
                    playerState != null && playerState->IsMountUnlocked(target.ID));
                return true;
            case CollectionType.Minion when config.ShowMinions &&
                                                LuminaGetter.TryGetRow<Lumina.Excel.Sheets.Companion>(target.ID, out var minion) &&
                                                minion.Icon != 0:
                var uiState = UIState.Instance();
                preview = ItemPreviewImage.Single(
                    BuildImageTexturePath(minion.Icon + 64_000U, true),
                    ItemPreviewImageKind.Minion,
                    uiState != null && uiState->IsCompanionUnlocked(target.ID));
                return true;
            case CollectionType.Hairstyle when config.ShowHairstyles:
                var character = GetLocalCharacter();
                if (character == null ||
                    ResolveHairstyleForIcon(target.ID, character) is not { } hairstyle)
                {
                    return false;
                }

                var exdItem = ExdModule.GetItemRowById(itemID);
                var hairstyleUIState = UIState.Instance();
                preview = ItemPreviewImage.Single(
                    BuildImageTexturePath(hairstyle.Icon, true),
                    ItemPreviewImageKind.Hairstyle,
                    exdItem != null &&
                    hairstyleUIState != null &&
                    hairstyleUIState->IsItemActionUnlocked(exdItem) == 1);
                return true;
            case CollectionType.FashionAccessory when config.ShowFashionAccessories &&
                                                          LuminaGetter.TryGetRow<Ornament>(target.ID, out var ornament) &&
                                                          ornament.Icon != 0:
                var ornamentPlayerState = PlayerState.Instance();
                preview = ItemPreviewImage.Single(
                    BuildImageTexturePath(ornament.Icon + 59_000U, true),
                    ItemPreviewImageKind.FashionAccessory,
                    ornamentPlayerState != null && ornamentPlayerState->IsOrnamentUnlocked(target.ID));
                return true;
            default:
                return false;
        }
    }

    private bool TryResolvePortraitImage
    (
        Item                 item,
        out ItemPreviewImage preview
    )
    {
        preview = default;
        if (!item.ItemAction.IsValid)
        {
            return false;
        }

        var action = item.ItemAction.Value;
        (byte UnlockType, uint Criteria) key;
        if (action.Action.RowId == (uint)ItemActionKind.FramersKit)
        {
            key = (BANNER_CONDITION_FRAMERS_KIT, item.AdditionalData.RowId);
        }
        else if (action.Action.RowId == (uint)ItemActionKind.UnlockLink &&
                 action.Data[1] == PORTRAIT_UNLOCK_LINK_GROUP &&
                 action.Data[0] != 0)
        {
            key = (BANNER_CONDITION_UNLOCK_LINK, action.Data[0]);
        }
        else
        {
            return false;
        }

        portraitPreviewCache ??= BuildPortraitPreviewCache();
        if (!portraitPreviewCache.TryGetValue(key, out var portrait))
        {
            return false;
        }

        preview = new(
            portrait.Layers,
            portrait.CanvasSize,
            portrait.IsPlate ? ItemPreviewImageKind.PortraitPlate : ItemPreviewImageKind.Portrait,
            DalamudServices.UnlockState.IsItemUnlocked(item),
            portrait.IsPlate);
        return true;
    }

    private static bool TryResolveFacePaintImage
    (
        Item                 item,
        out ItemPreviewImage preview
    )
    {
        preview = default;
        if (!item.ItemAction.IsValid)
        {
            return false;
        }

        var action = item.ItemAction.Value;
        if (action.Action.RowId != (uint)ItemActionKind.UnlockLink ||
            action.Data[1] != FACE_PAINT_UNLOCK_LINK_GROUP ||
            action.Data[0] == 0)
        {
            return false;
        }

        var icons = ResolveFacePaintIcons(action.Data[0], GetLocalCharacter());
        if (icons.Count == 0)
        {
            return false;
        }

        var isUnlocked = DalamudServices.UnlockState.IsItemUnlocked(item);
        if (icons.Count == 1)
        {
            preview = ItemPreviewImage.Single(
                BuildImageTexturePath(icons[0], true),
                ItemPreviewImageKind.FacePaint,
                isUnlocked);
            return true;
        }

        const float tileSize = 192f;
        const float tileGap = 8f;
        var layers = new ItemPreviewLayer[icons.Count];
        for (var i = 0; i < icons.Count; i++)
        {
            layers[i] = new(
                BuildImageTexturePath(icons[i], true),
                new Vector2(i * (tileSize + tileGap), 0f),
                new Vector2(tileSize));
        }

        preview = new(
            layers,
            new Vector2(icons.Count * tileSize + (icons.Count - 1) * tileGap, tileSize),
            ItemPreviewImageKind.FacePaint,
            isUnlocked);
        return true;
    }

    private static List<uint> ResolveFacePaintIcons
    (
        uint       unlockLink,
        Character* character
    )
    {
        var icons = new List<uint>(2);
        if (character != null)
        {
            var customize = character->DrawData.CustomizeData;
            foreach (var row in LuminaGetter.Get<HairMakeType>())
            {
                if (row.Tribe.RowId == customize.Tribe && row.Gender == customize.Sex)
                {
                    CollectFacePaintIcons(row, unlockLink, icons);
                    if (icons.Count != 0)
                    {
                        return icons;
                    }

                    break;
                }
            }
        }

        if (LuminaGetter.TryGetRow<HairMakeType>(0, out var fallback))
        {
            CollectFacePaintIcons(fallback, unlockLink, icons);
        }

        return icons;
    }

    private static void CollectFacePaintIcons
    (
        HairMakeType hairMakeType,
        uint         unlockLink,
        List<uint>   icons
    )
    {
        foreach (var rowID in hairMakeType.CharaMakeStruct[FACE_PAINT_MENU_INDEX].SubMenuParam)
        {
            if (rowID == 0 ||
                !LuminaGetter.TryGetRow<CharaMakeCustomize>(rowID, out var customize) ||
                customize.UnlockLink != unlockLink ||
                customize.Icon == 0 ||
                icons.Contains(customize.Icon))
            {
                continue;
            }

            icons.Add(customize.Icon);
        }
    }

    private static Dictionary<(byte UnlockType, uint Criteria), PortraitPreview> BuildPortraitPreviewCache()
    {
        var conditionKeys = new Dictionary<uint, (byte UnlockType, uint Criteria)>();
        foreach (var condition in LuminaGetter.Get<BannerCondition>())
        {
            if (condition.RowId == 0)
            {
                continue;
            }

            if (condition.UnlockType1 == BANNER_CONDITION_FRAMERS_KIT)
            {
                conditionKeys[condition.RowId] = (BANNER_CONDITION_FRAMERS_KIT, condition.UnlockCriteria1[0].RowId);
            }
            else if (condition.UnlockType1 == BANNER_CONDITION_UNLOCK_LINK &&
                     condition.UnlockCriteria1[0].RowId != 0)
            {
                conditionKeys[condition.RowId] = (BANNER_CONDITION_UNLOCK_LINK, condition.UnlockCriteria1[0].RowId);
            }
        }

        var slotsByCondition = new Dictionary<uint, PortraitSlots>();

        void Apply(uint conditionID, Action<PortraitSlots> assign)
        {
            if (conditionID == 0 || !conditionKeys.ContainsKey(conditionID))
            {
                return;
            }

            if (!slotsByCondition.TryGetValue(conditionID, out var slots))
            {
                slots = new();
                slotsByCondition.Add(conditionID, slots);
            }

            assign(slots);
        }

        void ApplyAll(uint c0, ushort c1, ushort c2, ushort c3, Action<PortraitSlots> assign)
        {
            Apply(c0, assign);
            Apply(c1, assign);
            Apply(c2, assign);
            Apply(c3, assign);
        }

        foreach (var row in LuminaGetter.Get<BannerBg>())
        {
            if (row.Image <= 0)
            {
                continue;
            }

            var image = (uint)row.Image;
            ApplyAll(row.UnlockCondition.RowId, row.Unknown_70_1, row.Unknown_70_2, row.Unknown0,
                slots => { if (slots.BannerBg == 0) slots.BannerBg = image; });
        }

        foreach (var row in LuminaGetter.Get<BannerFrame>())
        {
            if (row.Image <= 0)
            {
                continue;
            }

            var image = (uint)row.Image;
            ApplyAll(row.UnlockCondition.RowId, row.Unknown_70_1, row.Unknown_70_2, row.Unknown0,
                slots => { if (slots.BannerFrame == 0) slots.BannerFrame = image; });
        }

        foreach (var row in LuminaGetter.Get<BannerDecoration>())
        {
            if (row.Image <= 0)
            {
                continue;
            }

            var image = (uint)row.Image;
            ApplyAll(row.UnlockCondition.RowId, row.Unknown_70_1, row.Unknown_70_2, row.Unknown0,
                slots => { if (slots.BannerDecoration == 0) slots.BannerDecoration = image; });
        }

        foreach (var row in LuminaGetter.Get<CharaCardBase>())
        {
            if (row.Image <= 0)
            {
                continue;
            }

            var image = (uint)row.Image;
            ApplyAll(row.UnlockCondition.RowId, row.Unknown_70_1, row.Unknown_70_2, row.Unknown4,
                slots => { if (slots.BasePlate == 0) slots.BasePlate = image; });
        }

        foreach (var row in LuminaGetter.Get<CharaCardDecoration>())
        {
            if (row.Image <= 0)
            {
                continue;
            }

            var image = (uint)row.Image;
            var component = row.Component;
            ApplyAll(row.UnlockCondition.RowId, row.Unknown_70_1, row.Unknown_70_2, row.Unknown3, slots =>
            {
                switch (component)
                {
                    case 1 when slots.Backing == 0:
                        slots.Backing = image;
                        break;
                    case 2 when slots.PatternOverlay == 0:
                        slots.PatternOverlay = image;
                        break;
                    case 3 when slots.PortraitFrame == 0:
                        slots.PortraitFrame = image;
                        break;
                    case 4 when slots.PlateFrame == 0:
                        slots.PlateFrame = image;
                        break;
                    case 5 when slots.Accent == 0:
                        slots.Accent = image;
                        break;
                }
            });
        }

        foreach (var row in LuminaGetter.Get<CharaCardHeader>())
        {
            if (row.TopImage <= 0 && row.BottomImage <= 0)
            {
                continue;
            }

            var topImage = row.TopImage > 0 ? (uint)row.TopImage : 0u;
            var bottomImage = row.BottomImage > 0 ? (uint)row.BottomImage : 0u;
            ApplyAll(row.UnlockCondition.RowId, row.Unknown_70_1, row.Unknown_70_2, row.Unknown4, slots =>
            {
                if (topImage != 0 && slots.TopBorder == 0)
                {
                    slots.TopBorder = topImage;
                }

                if (bottomImage != 0 && slots.BottomBorder == 0)
                {
                    slots.BottomBorder = bottomImage;
                }
            });
        }

        var cache = new Dictionary<(byte UnlockType, uint Criteria), PortraitPreview>(slotsByCondition.Count);
        var layers = new List<ItemPreviewLayer>(11);
        foreach (var (conditionID, slots) in slotsByCondition)
        {
            layers.Clear();
            var hasPlate = slots.HasPlate;
            if (!hasPlate)
            {
                AddLayer(layers, slots.BannerBg, 0f, 0f, 256f, 420f);
                AddLayer(layers, slots.BannerFrame, 0f, 0f, 256f, 420f);
                AddLayer(layers, slots.BannerDecoration, 0f, 0f, 256f, 420f);
                if (layers.Count != 0)
                {
                    cache.TryAdd(conditionKeys[conditionID], new(layers.ToArray(), new Vector2(256f, 420f), false));
                }

                continue;
            }

            // CharacterCard.uld 1x coordinates shifted by crop origin (-110, -70) onto a 960x556 canvas.
            AddLayer(layers, slots.Backing, -160f, -80f, 1280f, 720f);
            AddLayer(layers, slots.BasePlate != 0 ? slots.BasePlate : DEFAULT_CHARA_CARD_BASE_ICON, 110f, 70f, 740f, 420f);
            AddLayer(layers, slots.PatternOverlay, 110f, 70f, 740f, 420f);
            AddLayer(layers, slots.BannerBg, 562f, 70f, 256f, 420f);
            AddLayer(layers, slots.BannerFrame, 562f, 70f, 256f, 420f);
            AddLayer(layers, slots.BannerDecoration, 562f, 70f, 256f, 420f);
            AddLayer(layers, slots.BottomBorder, 0f, 398f, 960f, 128f);
            AddLayer(layers, slots.TopBorder, 0f, 6f, 960f, 128f);
            AddLayer(layers, slots.PlateFrame, 0f, 6f, 960f, 520f);
            AddLayer(layers, slots.PortraitFrame, 470f, -80f, 440f, 720f);
            AddLayer(layers, slots.Accent, 690f, 300f, 256f, 256f);
            if (layers.Count != 0)
            {
                cache.TryAdd(conditionKeys[conditionID], new(layers.ToArray(), new Vector2(960f, 556f), true));
            }
        }

        return cache;
    }

    private static void AddLayer
    (
        List<ItemPreviewLayer> layers,
        uint                   iconID,
        float                  x,
        float                  y,
        float                  width,
        float                  height
    )
    {
        if (iconID == 0)
        {
            return;
        }

        // Standard-resolution .tex avoids 14.7 MB uncompressed _hr1 Backing textures at tooltip preview sizes.
        layers.Add(new(BuildImageTexturePath(iconID, false), new Vector2(x, y), new Vector2(width, height)));
    }

    private static CharaMakeCustomize? ResolveHairstyleForIcon
    (
        uint       hairstyleID,
        Character* character
    )
    {
        if (ResolveHairstyle(hairstyleID, character) is not { } hairstyle)
        {
            return null;
        }

        return hairstyle.Icon is 0 or 131_094 ? null : hairstyle;
    }

    private static string BuildImageTexturePath
    (
        uint iconID,
        bool highResolution
    ) =>
        $"ui/icon/{iconID / 1000 * 1000:000000}/{iconID:000000}{(highResolution ? "_hr1" : string.Empty)}.tex";

    private sealed class PortraitSlots
    {
        public uint BannerBg;
        public uint BannerFrame;
        public uint BannerDecoration;
        public uint BasePlate;
        public uint Backing;
        public uint PatternOverlay;
        public uint PortraitFrame;
        public uint PlateFrame;
        public uint Accent;
        public uint TopBorder;
        public uint BottomBorder;

        public bool HasPlate =>
            BasePlate != 0 ||
            Backing != 0 ||
            PatternOverlay != 0 ||
            PortraitFrame != 0 ||
            PlateFrame != 0 ||
            Accent != 0 ||
            TopBorder != 0 ||
            BottomBorder != 0;
    }

    private readonly record struct PortraitPreview
    (
        ItemPreviewLayer[] Layers,
        Vector2            CanvasSize,
        bool               IsPlate
    );

    internal readonly record struct ItemPreviewLayer
    (
        string  TexturePath,
        Vector2 Position,
        Vector2 Size
    );

    internal readonly record struct ItemPreviewImage
    (
        ItemPreviewLayer[]   Layers,
        Vector2              CanvasSize,
        ItemPreviewImageKind Kind,
        bool                 IsUnlocked,
        bool                 ClipToCanvas = false
    )
    {
        public static ItemPreviewImage Single
        (
            string               texturePath,
            ItemPreviewImageKind kind,
            bool                 isUnlocked
        ) => new([new(texturePath, Vector2.Zero, Vector2.Zero)], Vector2.Zero, kind, isUnlocked);
    }

    internal enum ItemPreviewImageKind
    {
        Painting,
        Mount,
        Minion,
        Hairstyle,
        FashionAccessory,
        Portrait,
        PortraitPlate,
        TripleTriadCard,
        FacePaint
    }

    internal enum ItemPreviewImageLookup
    {
        Found,
        Pending,
        NotFound
    }

    #region 常量

    private const uint TRIPLE_TRIAD_CARD_ICON_BASE = 87_000U;
    private const uint DEFAULT_CHARA_CARD_BASE_ICON = 193_002U;
    private const ushort PORTRAIT_UNLOCK_LINK_GROUP = 5854;
    private const ushort FACE_PAINT_UNLOCK_LINK_GROUP = 9390;
    private const byte BANNER_CONDITION_UNLOCK_LINK = 2;
    private const byte BANNER_CONDITION_FRAMERS_KIT = 9;
    private const int FACE_PAINT_MENU_INDEX = 7;

    #endregion
}
