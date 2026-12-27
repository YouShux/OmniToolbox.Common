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
    private Dictionary<uint, uint>?                                          occultRecordImageCache;
    private Dictionary<uint, uint>?                                          mahjongVoiceImageCache;

    internal static uint BuildImagePreviewConfigMask(ItemImagePreviewConfig config) =>
        (config.ShowMounts ? 1u << 0 : 0u) |
        (config.ShowMinions ? 1u << 1 : 0u) |
        (config.ShowHairstyles ? 1u << 2 : 0u) |
        (config.ShowPaintings ? 1u << 3 : 0u) |
        (config.ShowFashionAccessories ? 1u << 4 : 0u) |
        (config.ShowPortraits ? 1u << 5 : 0u) |
        (config.ShowTripleTriadCards ? 1u << 6 : 0u) |
        (config.ShowFacePaints ? 1u << 7 : 0u) |
        (config.ShowExchangeRewards ? 1u << 8 : 0u) |
        (config.ShowBardings ? 1u << 9 : 0u) |
        (config.ShowFieldNotes ? 1u << 10 : 0u) |
        (config.ShowOccultRecords ? 1u << 11 : 0u) |
        (config.ShowMahjongVoices ? 1u << 12 : 0u) |
        (config.ShowBestiary ? 1u << 13 : 0u) |
        (config.ShowSoulShards ? 1u << 14 : 0u) |
        (config.ShowGlasses ? 1u << 15 : 0u);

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
        if (entry.Type == CollectionType.Glasses)
        {
            if (config.ShowGlasses &&
                LuminaGetter.TryGetRow<Glasses>(entry.ID, out var glasses) &&
                glasses.Icon > 0)
            {
                preview = ItemPreviewImage.Single(
                    BuildImageTexturePath((uint)glasses.Icon, true),
                    ItemPreviewImageKind.Glasses,
                    entry.IsUnlocked,
                    useIconFrame: true);
                return ItemPreviewImageLookup.Found;
            }

            preview = default;
            return ItemPreviewImageLookup.NotFound;
        }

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
                                            LuminaGetter.TryGetRow<Companion>(entry.ID, out var minion) &&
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
            case CollectionType.Barding when config.ShowBardings &&
                                             LuminaGetter.TryGetRow<BuddyEquip>(entry.ID, out var barding):
                var bardingIcon = barding.IconBody != 0 ? barding.IconBody : barding.IconHead;
                if (bardingIcon == 0)
                {
                    return ItemPreviewImageLookup.NotFound;
                }

                preview = ItemPreviewImage.Single(
                    BuildImageTexturePath(bardingIcon, true),
                    ItemPreviewImageKind.Barding,
                    entry.IsUnlocked,
                    useIconFrame: true);
                return ItemPreviewImageLookup.Found;
            case CollectionType.Bestiary when config.ShowBestiary && entry.IconID != 0:
                preview = ItemPreviewImage.Single(
                    BuildImageTexturePath(entry.IconID, true),
                    ItemPreviewImageKind.Bestiary,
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

        // 货币可兑换大量奖励，兑换奖励回退会误取其中第一件的预览图。
        if (LuminaGetter.TryGetRow<Item>(itemID, out var item) && ItemCategoryMap.IsCurrency(item))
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

        if (config.ShowFieldNotes &&
            hasItem &&
            TryResolveFieldNoteImage(item, out preview))
        {
            return true;
        }

        if (config.ShowOccultRecords &&
            hasItem &&
            TryResolveOccultRecordImage(item, out preview))
        {
            return true;
        }

        if (config.ShowMahjongVoices &&
            hasItem &&
            TryResolveMahjongVoiceImage(item, out preview))
        {
            return true;
        }

        if (config.ShowSoulShards &&
            hasItem &&
            TryResolveSoulShardImage(item, out preview))
        {
            return true;
        }

        if (!GetPreviewTargets().TryGetValue(itemID, out var target))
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
                                                LuminaGetter.TryGetRow<Companion>(target.ID, out var minion) &&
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
            case CollectionType.Glasses when config.ShowGlasses &&
                                             LuminaGetter.TryGetRow<Glasses>(target.ID, out var glasses) &&
                                             glasses.Icon > 0:
                preview = ItemPreviewImage.Single(
                    BuildImageTexturePath((uint)glasses.Icon, true),
                    ItemPreviewImageKind.Glasses,
                    DalamudServices.UnlockState.IsGlassesUnlocked(glasses),
                    useIconFrame: true);
                return true;
            case CollectionType.Barding when config.ShowBardings &&
                                             LuminaGetter.TryGetRow<BuddyEquip>(target.ID, out var barding):
                var bardingIcon = hasItem && item.Icon != 0
                    ? item.Icon
                    : barding.IconBody != 0
                        ? barding.IconBody
                        : barding.IconHead;
                if (bardingIcon == 0)
                {
                    return false;
                }

                preview = ItemPreviewImage.Single(
                    BuildImageTexturePath(bardingIcon, true),
                    ItemPreviewImageKind.Barding,
                    DalamudServices.UnlockState.IsBuddyEquipUnlocked(barding),
                    useIconFrame: true);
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

        const float TILE_SIZE = 192f;
        const float TILE_GAP = 8f;
        var layers = new ItemPreviewLayer[icons.Count];
        for (var i = 0; i < icons.Count; i++)
        {
            layers[i] = new(
                BuildImageTexturePath(icons[i], true),
                new Vector2(i * (TILE_SIZE + TILE_GAP), 0f),
                new Vector2(TILE_SIZE));
        }

        preview = new(
            layers,
            new Vector2(icons.Count * TILE_SIZE + (icons.Count - 1) * TILE_GAP, TILE_SIZE),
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

    private static bool TryResolveFieldNoteImage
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
        if (action.Action.RowId != (uint)ItemActionKind.FieldNote)
        {
            return false;
        }

        var noteID = (uint)action.Data[0];
        if (noteID == 0 ||
            !LuminaGetter.TryGetRow<MYCWarResultNotebook>(noteID, out var fieldNote) ||
            fieldNote.Image <= 0)
        {
            return false;
        }

        var exdItem = ExdModule.GetItemRowById(item.RowId);
        var uiState = UIState.Instance();
        preview = ItemPreviewImage.Single(
            BuildImageTexturePath((uint)fieldNote.Image, true),
            ItemPreviewImageKind.FieldNote,
            exdItem != null &&
            uiState != null &&
            uiState->IsItemActionUnlocked(exdItem) == 1);
        return true;
    }

    private bool TryResolveOccultRecordImage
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
        if (action.Action.RowId != (uint)ItemActionKind.OccultRecord || action.Data[0] == 0)
        {
            return false;
        }

        occultRecordImageCache ??= BuildOccultRecordImageCache();
        if (!occultRecordImageCache.TryGetValue(action.Data[0], out var imageID))
        {
            return false;
        }

        preview = ItemPreviewImage.Single(
            BuildImageTexturePath(imageID, true),
            ItemPreviewImageKind.OccultRecord,
            DalamudServices.UnlockState.IsItemUnlocked(item));
        return true;
    }

    private bool TryResolveMahjongVoiceImage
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
        if (action.Action.RowId != (uint)ItemActionKind.UnlockLink || action.Data[0] == 0)
        {
            return false;
        }

        mahjongVoiceImageCache ??= BuildMahjongVoiceImageCache();
        if (!mahjongVoiceImageCache.TryGetValue(action.Data[0], out var imageID))
        {
            return false;
        }

        preview = ItemPreviewImage.Single(
            BuildImageTexturePath(imageID, true),
            ItemPreviewImageKind.MahjongVoice,
            DalamudServices.UnlockState.IsItemUnlocked(item));
        return true;
    }

    private static bool TryResolveSoulShardImage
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
        if (action.Action.RowId != (uint)ItemActionKind.SoulShard)
        {
            return false;
        }

        var supportJobID = (uint)action.Data[0];
        if (supportJobID >= MKD_SUPPORT_JOB_MAX_SLOTS ||
            !LuminaGetter.TryGetRow<MKDSupportJob>(supportJobID, out _))
        {
            return false;
        }

        var col = supportJobID % MKD_SUPPORT_JOB_ATLAS_COLUMNS;
        var row = supportJobID / MKD_SUPPORT_JOB_ATLAS_COLUMNS;
        var uvMin = new Vector2(
            col / (float)MKD_SUPPORT_JOB_ATLAS_COLUMNS,
            row / (float)MKD_SUPPORT_JOB_ATLAS_ROWS);
        var uvMax = new Vector2(
            (col + 1) / (float)MKD_SUPPORT_JOB_ATLAS_COLUMNS,
            (row + 1) / (float)MKD_SUPPORT_JOB_ATLAS_ROWS);
        var exdItem = ExdModule.GetItemRowById(item.RowId);
        var uiState = UIState.Instance();
        preview = ItemPreviewImage.SubRect(
            MKD_SUPPORT_JOB_TEXTURE_PATH,
            new Vector2(MKD_SUPPORT_JOB_SPRITE_WIDTH, MKD_SUPPORT_JOB_SPRITE_HEIGHT),
            uvMin,
            uvMax,
            ItemPreviewImageKind.SoulShard,
            exdItem != null &&
            uiState != null &&
            uiState->IsItemActionUnlocked(exdItem) == 1);
        return true;
    }

    private static Dictionary<uint, uint> BuildOccultRecordImageCache()
    {
        var cache = new Dictionary<uint, uint>();
        foreach (var row in LuminaGetter.Get<MKDLore>())
        {
            if (row.RowId != 0 && row.UnlockLink != 0 && row.Image != 0)
            {
                cache.TryAdd(row.UnlockLink, row.Image);
            }
        }

        return cache;
    }

    private static Dictionary<uint, uint> BuildMahjongVoiceImageCache()
    {
        var cache = new Dictionary<uint, uint>();
        foreach (var npc in LuminaGetter.Get<EmjVoiceNpc>())
        {
            if (npc.RowId == 0 ||
                npc.UnlockLink == 0 ||
                !LuminaGetter.TryGetSubRowAll<EmjCostume>(npc.RowId, out var costumes))
            {
                continue;
            }

            uint fallbackImage = 0;
            uint selectedImage = 0;
            foreach (var costume in costumes)
            {
                if (costume.Image == 0)
                {
                    continue;
                }

                if (fallbackImage == 0)
                {
                    fallbackImage = costume.Image;
                }

                if (costume.SubrowId == npc.EmjCostume)
                {
                    selectedImage = costume.Image;
                    break;
                }
            }

            var imageID = selectedImage != 0 ? selectedImage : fallbackImage;
            if (imageID != 0)
            {
                cache.TryAdd(npc.UnlockLink, imageID);
            }
        }

        return cache;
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
            else if (condition.UnlockType1 == BANNER_CONDITION_FRAMERS_KIT_ARRAY &&
                     TryResolveFramerKitArrayTarget(condition.UnlockCriteria1[0].RowId, out var kitID))
            {
                conditionKeys[condition.RowId] = (BANNER_CONDITION_FRAMERS_KIT, kitID);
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

            // CharacterCard.uld 1x 坐标经裁剪原点 (-110, -70) 平移后映射到 960x556 画布。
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

    private static bool TryResolveFramerKitArrayTarget
    (
        uint     arrayRowID,
        out uint kitID
    )
    {
        kitID = 0;
        if (arrayRowID == 0 ||
            !LuminaGetter.TryGetRow<GameConditionValueArray>(arrayRowID, out var array))
        {
            return false;
        }

        // PvP 排位阶梯肖像条件将高段位至本段位可解锁该样式的教材 ID 依次写入 8 槽数组，末位非零项即本段位教材。
        ReadOnlySpan<uint> values =
        [
            array.Unknown0,
            array.Unknown1,
            array.Unknown2,
            array.Unknown3,
            array.Unknown4,
            array.Unknown5,
            array.Unknown6,
            array.Unknown7
        ];
        for (var i = values.Length - 1; i >= 0; i--)
        {
            if (values[i] != 0)
            {
                kitID = values[i];
                return true;
            }
        }

        return false;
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

        // 提示框预览尺寸下使用标清 .tex，避免加载 14.7 MB 未压缩的 _hr1 背景纹理。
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
        Vector2 Size,
        Vector2 UvMin,
        Vector2 UvMax
    )
    {
        public ItemPreviewLayer
        (
            string  texturePath,
            Vector2 position,
            Vector2 size
        ) : this(texturePath, position, size, Vector2.Zero, Vector2.One)
        {
        }
    }

    internal readonly record struct ItemPreviewImage
    (
        ItemPreviewLayer[]   Layers,
        Vector2              CanvasSize,
        ItemPreviewImageKind Kind,
        bool                 IsUnlocked,
        bool                 ClipToCanvas = false,
        bool                 UseIconFrame = false
    )
    {
        public static ItemPreviewImage Single
        (
            string               texturePath,
            ItemPreviewImageKind kind,
            bool                 isUnlocked,
            bool                 useIconFrame = false
        ) => new([new(texturePath, Vector2.Zero, Vector2.Zero)], Vector2.Zero, kind, isUnlocked, UseIconFrame: useIconFrame);

        public static ItemPreviewImage SubRect
        (
            string               texturePath,
            Vector2              canvasSize,
            Vector2              uvMin,
            Vector2              uvMax,
            ItemPreviewImageKind kind,
            bool                 isUnlocked
        ) => new([new(texturePath, Vector2.Zero, canvasSize, uvMin, uvMax)], canvasSize, kind, isUnlocked);
    }

    internal enum ItemPreviewImageKind
    {
        Painting,
        Mount,
        Minion,
        Hairstyle,
        FashionAccessory,
        Glasses,
        Portrait,
        PortraitPlate,
        TripleTriadCard,
        FacePaint,
        Barding,
        FieldNote,
        OccultRecord,
        MahjongVoice,
        Bestiary,
        SoulShard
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
    private const byte BANNER_CONDITION_FRAMERS_KIT_ARRAY = 11;
    private const int FACE_PAINT_MENU_INDEX = 7;
    private const string MKD_SUPPORT_JOB_TEXTURE_PATH = "ui/uld/mkdsupportjob_hr1.tex";
    private const uint MKD_SUPPORT_JOB_ATLAS_COLUMNS = 10;
    private const uint MKD_SUPPORT_JOB_ATLAS_ROWS = 6;
    private const uint MKD_SUPPORT_JOB_MAX_SLOTS = 30;
    private const float MKD_SUPPORT_JOB_SPRITE_WIDTH = 80f;
    private const float MKD_SUPPORT_JOB_SPRITE_HEIGHT = 116f;

    #endregion
}
