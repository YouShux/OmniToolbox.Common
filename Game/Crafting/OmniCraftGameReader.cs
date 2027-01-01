using Dalamud.Game.ClientState.Conditions;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using FFXIVClientStructs.FFXIV.Client.Game.WKS;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Lumina.Excel.Sheets;
using OmenTools.Interop.Game.Lumina;
using OmenTools.OmenService;
using OmniToolbox.Game.Crafting.SirenCraft;
using DalamudPlayerAttribute = Dalamud.Game.Player.PlayerAttribute;

namespace OmniToolbox.Game.Crafting;

internal static unsafe class OmniCraftGameReader
{
    private const uint DELINEATION_ITEM_ID = 28724;
    private const int  SOUL_CRYSTAL_SLOT   = 13;

    // Synthesis 界面 AtkValues 索引（与客户端制作窗口一致）。
    private const int IDX_PROGRESS        = 5;
    private const int IDX_MAX_PROGRESS    = 6;
    private const int IDX_DURABILITY      = 7;
    private const int IDX_MAX_DURABILITY  = 8;
    private const int IDX_QUALITY         = 9;
    private const int IDX_CONDITION       = 12;
    private const int IDX_STEP            = 15;
    private const int IDX_MAX_QUALITY     = 17;
    private const int REQUIRED_ATK_VALUES = 26;

    private const uint STATUS_INNER_QUIET        = 251;
    private const uint STATUS_WASTE_NOT          = 252;
    private const uint STATUS_GREAT_STRIDES      = 254;
    private const uint STATUS_WASTE_NOT_2        = 257;
    private const uint STATUS_MANIPULATION       = 1164;
    private const uint STATUS_INNOVATION         = 2189;
    private const uint STATUS_FINAL_APPRAISAL    = 2190;
    private const uint STATUS_MUSCLE_MEMORY      = 2191;
    private const uint STATUS_VENERATION         = 2226;
    private const uint STATUS_HEART_AND_SOUL     = 2665;
    private const uint STATUS_EXPEDIENCE         = 3812;
    private const uint STATUS_TRAINED_PERFECTION = 3813;
    private const uint STATUS_MATERIAL_MIRACLE   = 4220;
    private const uint STATUS_STEADY_HAND        = 4839;

    private const uint STATUS_WELL_FED  = 48;
    private const uint STATUS_MEDICATED = 49;

    private readonly record struct IndexedConsumable
    (
        uint   ItemID,
        uint   IconID,
        uint   ItemLevel,
        bool   IsPotion,
        bool   CanBeHQ,
        string StatNQ,
        string StatHQ
    );

    private static readonly Dictionary<uint, bool>                                       ManipulationCache          = [];
    private static readonly Dictionary<uint, (uint FoodParamID, uint ItemID, bool IsHQ)> CraftingConsumablesByParam = [];
    private static readonly List<IndexedConsumable>                                      CraftingConsumableItems    = [];
    private static bool consumableIndexBuilt;

    public static bool IsSynthesisVisible()
    {
        var addon = (AtkUnitBase*)DalamudServices.GameGUI.GetAddonByName("Synthesis").Address;
        return addon != null && addon->IsVisible && addon->AtkValuesCount >= REQUIRED_ATK_VALUES;
    }

    public static bool IsSynthesisSimpleVisible()
    {
        var addon = (AtkUnitBase*)DalamudServices.GameGUI.GetAddonByName("SynthesisSimple").Address;
        return addon != null && addon->IsVisible;
    }

    public static string GetItemName(uint itemID) =>
        itemID != 0 && LuminaGetter.TryGetRow<Item>(itemID, out var item)
            ? item.Name.ToString()
            : string.Empty;

    public static uint GetItemIconID(uint itemID) =>
        itemID != 0 && LuminaGetter.TryGetRow<Item>(itemID, out var item)
            ? item.Icon
            : 0u;

    public static bool TryFindRecipeForItem(uint itemID, out uint recipeID)
    {
        recipeID = 0;
        if (itemID == 0)
            return false;

        var playerState = PlayerState.Instance();
        var currentJobID = playerState != null && playerState->IsLoaded ? playerState->CurrentClassJobId : 0u;

        uint bestUnlocked = 0;
        var bestUnlockedMatchesJob = false;
        var bestUnlockedNoSecret = false;
        uint fallback = 0;

        foreach (var row in LuminaGetter.Get<Recipe>())
        {
            if (row.RowId == 0 || row.ItemResult.RowId != itemID)
                continue;

            if (fallback == 0)
                fallback = row.RowId;

            var secretID = row.SecretRecipeBook.RowId;
            var questID = row.Quest.RowId;
            var unlocked = true;
            if (playerState != null && playerState->IsLoaded)
            {
                if (secretID != 0 && !playerState->IsSecretRecipeBookUnlocked(secretID))
                    unlocked = false;
                if (unlocked && questID != 0 && !QuestManager.IsQuestComplete(questID))
                    unlocked = false;
            }

            if (!unlocked)
                continue;

            var matchesJob = currentJobID != 0 && row.CraftType.RowId + 8 == currentJobID;
            var noSecret = secretID == 0;
            if (bestUnlocked == 0 ||
                (matchesJob && !bestUnlockedMatchesJob) ||
                (matchesJob == bestUnlockedMatchesJob && noSecret && !bestUnlockedNoSecret))
            {
                bestUnlocked           = row.RowId;
                bestUnlockedMatchesJob = matchesJob;
                bestUnlockedNoSecret   = noSecret;
            }
        }

        recipeID = bestUnlocked != 0 ? bestUnlocked : fallback;
        return recipeID != 0;
    }

    public static List<CraftingConsumableOption> ListInventoryCraftingConsumables(bool isPotion)
    {
        EnsureConsumableIndex();
        var results = new List<CraftingConsumableOption>();
        var manager = InventoryManager.Instance();
        if (manager == null)
            return results;

        for (var i = 0; i < CraftingConsumableItems.Count; i++)
        {
            var entry = CraftingConsumableItems[i];
            if (entry.IsPotion != isPotion)
                continue;

            if (entry.CanBeHQ)
            {
                var hqCount = manager->GetInventoryItemCount(entry.ItemID, isHq: true);
                if (hqCount > 0)
                    results.Add(new(entry.ItemID, entry.IconID, entry.ItemLevel, true, hqCount, GetItemName(entry.ItemID), entry.StatHQ));
            }

            var nqCount = manager->GetInventoryItemCount(entry.ItemID, isHq: false);
            if (nqCount > 0)
                results.Add(new(entry.ItemID, entry.IconID, entry.ItemLevel, false, nqCount, GetItemName(entry.ItemID), entry.StatNQ));
        }

        results.Sort(static (a, b) =>
        {
            var lvCmp = b.ItemLevel.CompareTo(a.ItemLevel);
            if (lvCmp != 0)
                return lvCmp;
            var idCmp = b.ItemID.CompareTo(a.ItemID);
            if (idCmp != 0)
                return idCmp;
            return b.IsHQ.CompareTo(a.IsHQ);
        });
        return results;
    }

    public static bool TryReadSelectedRecipeNote
    (
        LuminaCraftData            data,
        out SelectedRecipeNoteInfo info
    )
    {
        info = null!;
        var recipeAddon = (AtkUnitBase*)DalamudServices.GameGUI.GetAddonByName("RecipeNote").Address;
        var recipeVisible = recipeAddon != null && recipeAddon->IsVisible;
        var synthAddon = (AtkUnitBase*)DalamudServices.GameGUI.GetAddonByName("Synthesis").Address;
        var synthVisible = synthAddon != null && synthAddon->IsVisible;

        if (!recipeVisible && !synthVisible)
            return false;

        var anchorAddon = recipeVisible ? recipeAddon : synthAddon;
        var scale = anchorAddon->Scale <= 0f ? 1f : anchorAddon->Scale;
        var addonPos = new Vector2(anchorAddon->X, anchorAddon->Y);
        var addonSize = anchorAddon->RootNode != null
            ? new Vector2(anchorAddon->RootNode->Width * scale, anchorAddon->RootNode->Height * scale)
            : new Vector2(400f, 520f);

        var recipeNote = RecipeNote.Instance();
        uint recipeID = 0;
        if (recipeVisible && recipeNote != null && recipeNote->IsRecipeListReady &&
            recipeNote->RecipeList != null && recipeNote->RecipeList->SelectedRecipe != null)
        {
            recipeID = recipeNote->RecipeList->SelectedRecipe->RecipeId;
        }
        else if (recipeNote != null && recipeNote->ActiveCraftRecipeId != 0)
        {
            recipeID = (uint)recipeNote->ActiveCraftRecipeId;
        }

        if (recipeID == 0 || !data.TryGetRecipe((int)recipeID, out var meta))
        {
            info = new SelectedRecipeNoteInfo(
                recipeVisible,
                synthVisible,
                addonPos,
                addonSize,
                0,
                0,
                0,
                string.Empty,
                0,
                0,
                false,
                false,
                false,
                false,
                false,
                0,
                []);
            return true;
        }

        var ingredients = new List<SelectedRecipeIngredientStatus>(meta.Ingredients.Length);
        var maxCraftable = int.MaxValue;
        for (var i = 0; i < meta.Ingredients.Length; i++)
        {
            var ing = meta.Ingredients[i];
            if (ing.ItemID == 0 || ing.Amount <= 0)
                continue;
            var nq = CountInventoryItem(ing.ItemID, hqOnly: false);
            var hq = CountInventoryItem(ing.ItemID, hqOnly: true);
            ingredients.Add(new(ing.ItemID, GetItemName(ing.ItemID), ing.Amount, nq, hq));
            maxCraftable = Math.Min(maxCraftable, (nq + hq) / ing.Amount);
        }

        if (maxCraftable == int.MaxValue)
            maxCraftable = 0;

        var targetJobID = (uint)(meta.Job + 8);
        var needsJobSwitch = DalamudServices.PlayerState.IsLoaded &&
                             DalamudServices.PlayerState.ClassJob.RowId != targetJobID;

        info = new SelectedRecipeNoteInfo(
            recipeVisible,
            synthVisible,
            addonPos,
            addonSize,
            (uint)meta.ID,
            meta.ItemID,
            GetItemIconID(meta.ItemID),
            GetItemName(meta.ItemID),
            meta.AmountResult,
            maxCraftable,
            meta.CanHQ,
            meta.CanQuickSynth,
            meta.ExpertFlag,
            meta.Collectable,
            needsJobSwitch,
            targetJobID,
            ingredients.ToArray());
        return true;
    }

    public static CraftSighting? ReadSynthesis
    (
        LuminaCraftData       data,
        CraftGoal             goal,
        CraftSpecialistPolicy specialistPolicy
    )
    {
        var condition = DalamudServices.Condition;
        if (!condition[ConditionFlag.Crafting] || DalamudServices.ObjectTable.LocalPlayer is not { } me)
            return null;

        var addon = (AtkUnitBase*)DalamudServices.GameGUI.GetAddonByName("Synthesis").Address;
        if (addon == null || !addon->IsVisible || addon->AtkValuesCount < REQUIRED_ATK_VALUES)
            return null;

        var values = new ReadOnlySpan<AtkValue>(addon->AtkValues, addon->AtkValuesCount);
        var recipeNote = RecipeNote.Instance();
        if (recipeNote == null)
            return null;

        var recipeID = recipeNote->ActiveCraftRecipeId;
        var maxProgress = values[IDX_MAX_PROGRESS].Int;
        var conditionByte = (byte)values[IDX_CONDITION].Int;
        if (recipeID == 0 || maxProgress <= 0 || !Enum.IsDefined((CraftCondition)conditionByte))
            return null;

        var state = new CraftState
        {
            Progress   = values[IDX_PROGRESS].Int,
            Quality    = values[IDX_QUALITY].Int,
            Durability = (short)values[IDX_DURABILITY].Int,
            Step       = (short)Math.Max(1, values[IDX_STEP].Int),
            Condition  = (CraftCondition)conditionByte,
            CP         = (short)me.CurrentCp
        };

        foreach (var status in me.StatusList)
        {
            var stack = (byte)status.Param;
            switch (status.StatusID)
            {
                case STATUS_INNER_QUIET: state.InnerQuiet = stack; break;
                case STATUS_WASTE_NOT or STATUS_WASTE_NOT_2: state.WasteNot = stack; break;
                case STATUS_MANIPULATION: state.Manipulation = stack; break;
                case STATUS_GREAT_STRIDES: state.GreatStrides = stack; break;
                case STATUS_INNOVATION: state.Innovation = stack; break;
                case STATUS_VENERATION: state.Veneration = stack; break;
                case STATUS_MUSCLE_MEMORY: state.MuscleMemory = stack; break;
                case STATUS_FINAL_APPRAISAL: state.FinalAppraisal = stack; break;
                case STATUS_STEADY_HAND: state.SteadyHand = stack; break;
                case STATUS_EXPEDIENCE: state.Expedience = 1; break;
                case STATUS_HEART_AND_SOUL: state.HeartAndSoulActive = true; break;
                case STATUS_TRAINED_PERFECTION: state.TrainedPerfectionActive = true; break;
                case STATUS_MATERIAL_MIRACLE: state.MaterialMiracleMs = (int)(Math.Abs(status.RemainingTime) * 1000f); break;
            }
        }

        var who = ReadCrafterRequest(data, recipeID, goal);
        var mayUseSpecialist = MayUseDelineations(data, recipeID, specialistPolicy);
        return new CraftSighting(
            who,
            state,
            (maxProgress, values[IDX_MAX_QUALITY].Int, values[IDX_MAX_DURABILITY].Int),
            condition[ConditionFlag.ExecutingCraftingAction],
            GetDelineationCount(),
            mayUseSpecialist,
            ReadMissionCharges(data, recipeID),
            Environment.TickCount64,
            ReadMissionProgress());
    }

    public static CraftSolveRequest ReadCrafterRequest(LuminaCraftData data, int recipeID, CraftGoal goal)
    {
        var player = DalamudServices.PlayerState;
        return new CraftSolveRequest
        {
            Recipe        = recipeID,
            Level         = player.Level,
            Craftsmanship = player.GetAttribute(DalamudPlayerAttribute.Craftsmanship),
            Control       = player.GetAttribute(DalamudPlayerAttribute.Control),
            CP            = player.GetAttribute(DalamudPlayerAttribute.CraftingPoints),
            Specialist    = IsSpecialist(),
            EnhancedGood  = data.IsEnhancedGoodTool(GetEquippedItemID(0)),
            Manipulation  = KnowsManipulation(data, recipeID),
            Goal          = goal
        };
    }

    public static bool KnowsManipulation(LuminaCraftData data, int recipeID)
    {
        if (!data.TryGetRecipe(recipeID, out var recipe))
            return true;

        var actionID = data.GetActionID(CraftSkill.Manipulation, recipe.Job);
        if (actionID == 0)
            return false;

        if (ManipulationCache.TryGetValue(actionID, out var known) && known)
            return true;

        var unlocked = LuminaGetter.TryGetRow<Lumina.Excel.Sheets.Action>(actionID, out var row) &&
                       DalamudServices.UnlockState.IsActionUnlocked(row);
        ManipulationCache[actionID] = unlocked;
        return unlocked;
    }

    public static bool MayUseDelineations(LuminaCraftData data, int recipeID, CraftSpecialistPolicy policy) =>
        policy switch
        {
            CraftSpecialistPolicy.Never => false,
            CraftSpecialistPolicy.Always => true,
            _ => data.TryGetRecipe(recipeID, out var r) && r.ExpertFlag
        };

    public static int GetDelineationCount()
    {
        var manager = InventoryManager.Instance();
        return manager == null ? 0 : manager->GetInventoryItemCount(DELINEATION_ITEM_ID);
    }

    public static bool IsSpecialist() => GetEquippedItemID(SOUL_CRYSTAL_SLOT) != 0;

    public static uint GetEquippedItemID(int slot)
    {
        var manager = InventoryManager.Instance();
        if (manager == null)
            return 0;
        var bag = manager->GetInventoryContainer(InventoryType.EquippedItems);
        if (bag == null || !bag->IsLoaded)
            return 0;
        var item = bag->GetInventorySlot(slot);
        return item == null ? 0 : item->GetBaseItemId();
    }

    public static bool HasStatus(uint statusID)
    {
        if (statusID == 0)
            return true;
        var player = DalamudServices.ObjectTable.LocalPlayer;
        if (player is null)
            return false;
        foreach (var status in player.StatusList)
        {
            if (status.StatusID == statusID)
                return true;
        }

        return false;
    }

    public static bool IsActionUsable(uint actionID)
    {
        if (actionID == 0)
            return false;
        var manager = ActionManager.Instance();
        if (manager == null || manager->AnimationLock > 0f)
            return false;
        return manager->GetActionStatus(GetActionType(actionID), actionID) == 0;
    }

    public static bool UseCraftAction(uint actionID)
    {
        if (actionID == 0)
            return false;
        var manager = ActionManager.Instance();
        if (manager == null || manager->AnimationLock > 0f)
            return false;
        var type = GetActionType(actionID);
        return manager->GetActionStatus(type, actionID) == 0 && manager->UseAction(type, actionID);
    }

    public static bool UseInventoryItem(uint itemID, bool isHQ)
    {
        if (itemID == 0)
            return false;
        var manager = ActionManager.Instance();
        if (manager == null || manager->AnimationLock > 0f)
            return false;
        var rawID = isHQ ? itemID + 1_000_000u : itemID;
        if (manager->GetActionStatus(ActionType.Item, rawID) != 0)
            return false;
        return manager->UseAction(ActionType.Item, rawID, extraParam: 65535);
    }

    public static (uint ItemID, bool IsHQ, float RemainingSeconds)? ReadActiveCraftingFood() =>
        ReadActiveConsumable(STATUS_WELL_FED, isPotion: false);

    public static (uint ItemID, bool IsHQ, float RemainingSeconds)? ReadActiveCraftingPotion() =>
        ReadActiveConsumable(STATUS_MEDICATED, isPotion: true);

    public static bool IsItemEquipped(uint baseItemID)
    {
        var manager = InventoryManager.Instance();
        if (manager == null)
            return false;
        var container = manager->GetInventoryContainer(InventoryType.EquippedItems);
        if (container == null || !container->IsLoaded)
            return false;
        for (var i = 0; i < container->Size; i++)
        {
            var slot = container->GetInventorySlot(i);
            if (slot != null && slot->GetBaseItemId() == baseItemID)
                return true;
        }

        return false;
    }

    public static int CountInventoryItem(uint baseItemID, bool? hqOnly = null)
    {
        var manager = InventoryManager.Instance();
        if (manager == null || baseItemID == 0)
            return 0;

        if (hqOnly == true)
            return manager->GetInventoryItemCount(baseItemID, isHq: true);
        if (hqOnly == false)
            return manager->GetInventoryItemCount(baseItemID, isHq: false);
        return manager->GetInventoryItemCount(baseItemID, isHq: false) +
               manager->GetInventoryItemCount(baseItemID, isHq: true);
    }

    public static int CalculateMaxCraftable(RecipeMetadata recipe, out bool requiresHQ)
    {
        requiresHQ = false;
        var maxCraftable = int.MaxValue;
        for (var i = 0; i < recipe.Ingredients.Length; i++)
        {
            var ing = recipe.Ingredients[i];
            if (ing.ItemID == 0 || ing.Amount <= 0)
                continue;

            var nq = CountInventoryItem(ing.ItemID, hqOnly: false);
            var hq = CountInventoryItem(ing.ItemID, hqOnly: true);
            var total = nq + hq;
            if (total < ing.Amount)
                return 0;
            if (nq < ing.Amount)
                requiresHQ = true;

            maxCraftable = Math.Min(maxCraftable, total / ing.Amount);
        }

        return maxCraftable == int.MaxValue ? 0 : maxCraftable;
    }

    public static int GetMaxCraftable(uint recipeID) =>
        recipeID != 0 && SirenCraftEngine.Instance.Data.TryGetRecipe((int)recipeID, out var meta)
            ? CalculateMaxCraftable(meta, out _)
            : 0;

    public static int GetEmptyBagSlots()
    {
        var manager = InventoryManager.Instance();
        return manager == null ? 0 : (int)manager->GetEmptySlotsInBag();
    }

    public static bool HasEquippedDurabilityBelow(ushort conditionThreshold)
    {
        var manager = InventoryManager.Instance();
        if (manager == null)
            return false;
        var container = manager->GetInventoryContainer(InventoryType.EquippedItems);
        if (container == null || !container->IsLoaded)
            return false;
        for (var i = 0; i < container->Size; i++)
        {
            var slot = container->GetInventorySlot(i);
            if (slot == null || slot->IsSymbolic || slot->ItemId == 0)
                continue;
            if ((slot->Flags & InventoryItem.ItemFlags.Collectable) != 0)
                continue;
            if (slot->Condition < conditionThreshold &&
                LuminaGetter.TryGetRow<Item>(slot->GetBaseItemId(), out var item) &&
                item.EquipSlotCategory.RowId != 0 &&
                item.ItemRepair.RowId != 0)
            {
                return true;
            }
        }

        return false;
    }

    public static bool HasExtractableEquippedSpiritbond()
    {
        var manager = InventoryManager.Instance();
        if (manager == null)
            return false;
        var container = manager->GetInventoryContainer(InventoryType.EquippedItems);
        if (container == null || !container->IsLoaded)
            return false;
        for (var i = 0; i < container->Size; i++)
        {
            var slot = container->GetInventorySlot(i);
            if (slot == null || slot->IsSymbolic || slot->ItemId == 0 || slot->SpiritbondOrCollectability < 10_000)
                continue;
            if ((slot->Flags & InventoryItem.ItemFlags.Collectable) != 0)
                continue;
            if (LuminaGetter.TryGetRow<Item>(slot->GetBaseItemId(), out var item) &&
                item.EquipSlotCategory.RowId != 0 &&
                item.MaterializeType > 0)
            {
                return true;
            }
        }

        return false;
    }

    public static bool CanSelfRepairEquipped()
    {
        var manager = InventoryManager.Instance();
        if (manager == null)
            return false;
        var container = manager->GetInventoryContainer(InventoryType.EquippedItems);
        if (container == null || !container->IsLoaded)
            return false;

        var resources = new Dictionary<uint, int>();
        foreach (var row in LuminaGetter.Get<ItemRepairResource>())
        {
            if (row.Item.RowId != 0)
                resources[row.RowId] = (int)LocalPlayerState.GetItemCount(row.Item.RowId);
        }

        var anyNeedsRepair = false;
        for (var i = 0; i < container->Size; i++)
        {
            var slot = container->GetInventorySlot(i);
            if (slot == null || slot->IsSymbolic || slot->ItemId == 0 || slot->Condition >= 30_000)
                continue;
            if (!LuminaGetter.TryGetRow<Item>(slot->GetBaseItemId(), out var item) ||
                item.EquipSlotCategory.RowId == 0 ||
                item.ClassJobRepair.RowId == 0 ||
                item.ItemRepair.RowId == 0)
                continue;

            anyNeedsRepair = true;
            var requiredLevel = Math.Max(1, item.LevelEquip - 10);
            if (LocalPlayerState.GetClassJobLevel(item.ClassJobRepair.RowId) < requiredLevel)
                return false;

            var matched = 0u;
            foreach (var (resID, count) in resources.OrderBy(static kv => kv.Key))
            {
                if (resID >= item.ItemRepair.RowId && count > 0)
                {
                    matched = resID;
                    break;
                }
            }

            if (matched == 0)
                return false;
            resources[matched]--;
        }

        return anyNeedsRepair;
    }

    private static ActionType GetActionType(uint actionID) =>
        actionID >= 100_000 ? ActionType.CraftAction : ActionType.Action;

    private static MissionProgress? ReadMissionProgress()
    {
        var wks = WKSManager.Instance();
        if (wks == null)
            return null;
        var current = wks->State.CurrentMission;
        return current.MissionUnitRowId != 0 ? new((int)current.MissionUnitRowId, (int)current.ScoreUInt) : null;
    }

    private static int? ReadMissionCharges(LuminaCraftData data, int recipeID)
    {
        if (!data.TryGetRecipe(recipeID, out var recipe) || recipe.MissionAction == 0)
            return null;
        var duty = DutyActionManager.GetInstanceIfReady();
        if (duty == null)
            return null;
        for (var i = 0; i < duty->CurCharges.Length; i++)
        {
            if (duty->ActionId[i] == recipe.MissionAction)
                return duty->CurCharges[i];
        }

        return null;
    }

    private static (uint ItemID, bool IsHQ, float RemainingSeconds)? ReadActiveConsumable(uint statusID, bool isPotion)
    {
        var player = DalamudServices.ObjectTable.LocalPlayer;
        if (player is null)
            return null;

        EnsureConsumableIndex();
        foreach (var status in player.StatusList)
        {
            if (status.StatusID != statusID)
                continue;
            var key = ((uint)status.Param << 1) | (isPotion ? 1u : 0u);
            if (CraftingConsumablesByParam.TryGetValue(key, out var match))
                return (match.ItemID, match.IsHQ, MathF.Max(0f, status.RemainingTime));
        }

        return null;
    }

    private static void EnsureConsumableIndex()
    {
        if (consumableIndexBuilt)
            return;

        consumableIndexBuilt = true;
        foreach (var item in LuminaGetter.Get<Item>())
        {
            var isFood = item.ItemUICategory.RowId == 46;
            var isPotion = item.ItemUICategory.RowId == 44;
            if (!isFood && !isPotion)
                continue;
            if (!item.ItemAction.IsValid)
                continue;

            var action = item.ItemAction.Value;
            if (action.Action.RowId is not (844 or 845 or 846) || action.Data.Count < 2)
                continue;
            uint status = action.Data[0];
            if (status is not STATUS_WELL_FED and not STATUS_MEDICATED)
                continue;

            if (!LuminaGetter.TryGetRow<ItemFood>(action.Data[1], out var food))
                continue;

            var hasCraftParam = false;
            for (var i = 0; i < food.Params.Count; i++)
            {
                if (food.Params[i].BaseParam.RowId is 11 or 70 or 71)
                {
                    hasCraftParam = true;
                    break;
                }
            }

            if (!hasCraftParam)
                continue;

            CraftingConsumableItems.Add(new(
                item.RowId,
                item.Icon,
                item.LevelItem.RowId,
                isPotion,
                item.CanBeHq,
                FormatConsumableStats(food, isHQ: false),
                item.CanBeHq ? FormatConsumableStats(food, isHQ: true) : string.Empty));

            var flag = isPotion ? 1u : 0u;
            var nqKey = ((uint)action.Data[1] << 1) | flag;
            CraftingConsumablesByParam.TryAdd(nqKey, (action.Data[1], item.RowId, false));

            if (item.CanBeHq && action.DataHQ.Count >= 2)
            {
                var hqParam = (uint)action.DataHQ[1] + 10_000u;
                var hqKey = (hqParam << 1) | flag;
                CraftingConsumablesByParam.TryAdd(hqKey, (hqParam, item.RowId, true));
            }
        }
    }

    private static string FormatConsumableStats(ItemFood food, bool isHQ)
    {
        List<string>? parts = null;
        for (var i = 0; i < food.Params.Count; i++)
        {
            var bonus = food.Params[i];
            if (bonus.BaseParam.RowId is not (11 or 70 or 71) || bonus.BaseParam.ValueNullable is not { } baseParam)
                continue;

            var value = isHQ ? bonus.ValueHQ : bonus.Value;
            if (value == 0)
                continue;

            var paramName = baseParam.Name.ToString();
            if (string.IsNullOrWhiteSpace(paramName))
                continue;

            var max = isHQ ? bonus.MaxHQ : bonus.Max;
            var piece = bonus.IsRelative
                ? $"{paramName} +{value}% ({max})"
                : $"{paramName} +{value}";
            (parts ??= []).Add(piece);
        }

        return parts is null ? string.Empty : string.Join(" · ", parts);
    }
}
