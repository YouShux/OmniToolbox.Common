using System.Collections.Concurrent;
using System.Threading;
using Lumina.Excel.Sheets;
using OmenTools.Interop.Game.Lumina;

namespace OmniToolbox.Game.Crafting.SirenCraft;

public sealed class LuminaCraftData
{
    public const int MATERIAL_MIRACLE_ID = 41269;
    public const int STEADY_HAND_ID      = 46843;

    private const int NORMAL_CONDITIONS_FLAG = 15;

    // 各职业（0 刻木 … 7 烹调）对应游戏技能编号，顺序与 CraftSkill 枚举（不含 None）一致。
    private static readonly Dictionary<uint, uint[]> ActionIDsByBase = new()
    {
        [100001] = [100001, 100015, 100030, 100075, 100045, 100060, 100090, 100105],
        [100002] = [100002, 100016, 100031, 100076, 100046, 100061, 100091, 100106],
        [100003] = [100003, 100017, 100032, 100077, 100047, 100062, 100092, 100107],
        [100004] = [100004, 100018, 100034, 100078, 100048, 100064, 100093, 100109],
        [100010] = [100010, 100023, 100040, 100082, 100053, 100070, 100099, 100113],
        [100128] = [100128, 100129, 100130, 100131, 100132, 100133, 100134, 100135],
        [100203] = [100203, 100204, 100205, 100206, 100207, 100208, 100209, 100210],
        [100227] = [100227, 100228, 100229, 100230, 100231, 100232, 100233, 100234],
        [100283] = [100283, 100284, 100285, 100286, 100287, 100288, 100289, 100290],
        [100299] = [100299, 100300, 100301, 100302, 100303, 100304, 100305, 100306],
        [100315] = [100315, 100316, 100317, 100318, 100319, 100320, 100321, 100322],
        [100323] = [100323, 100324, 100325, 100326, 100327, 100328, 100329, 100330],
        [100339] = [100339, 100340, 100341, 100342, 100343, 100344, 100345, 100346],
        [100355] = [100355, 100356, 100357, 100358, 100359, 100360, 100361, 100362],
        [100363] = [100363, 100364, 100365, 100366, 100367, 100368, 100369, 100370],
        [100371] = [100371, 100372, 100373, 100374, 100375, 100376, 100377, 100378],
        [100379] = [100379, 100380, 100381, 100382, 100383, 100384, 100385, 100386],
        [100387] = [100387, 100388, 100389, 100390, 100391, 100392, 100393, 100394],
        [100395] = [100395, 100396, 100397, 100398, 100399, 100400, 100401, 100402],
        [100403] = [100403, 100404, 100405, 100406, 100407, 100408, 100409, 100410],
        [100411] = [100411, 100412, 100413, 100414, 100415, 100416, 100417, 100418],
        [100419] = [100419, 100420, 100421, 100422, 100423, 100424, 100425, 100426],
        [100427] = [100427, 100428, 100429, 100430, 100431, 100432, 100433, 100434],
        [100435] = [100435, 100436, 100437, 100438, 100439, 100440, 100441, 100442],
        [100443] = [100443, 100444, 100445, 100446, 100447, 100448, 100449, 100450],
        [100451] = [100451, 100452, 100453, 100454, 100455, 100456, 100457, 100458],
        [100459] = [100459, 100460, 100461, 100462, 100463, 100464, 100465, 100466],
        [100467] = [100467, 100468, 100469, 100470, 100471, 100472, 100473, 100474],
        [100475] = [100475, 100476, 100477, 100478, 100479, 100480, 100481, 100482],
        [260]    = [260, 261, 262, 263, 265, 264, 266, 267],
        [4574]   = [4574, 4575, 4576, 4577, 4578, 4579, 4580, 4581],
        [4631]   = [4631, 4632, 4633, 4634, 4635, 4636, 4637, 4638],
        [4639]   = [4639, 4640, 4641, 4642, 4643, 4644, 19002, 19003],
        [19004]  = [19004, 19005, 19006, 19007, 19008, 19009, 19010, 19011],
        [19012]  = [19012, 19013, 19014, 19015, 19016, 19017, 19018, 19019],
        [19297]  = [19297, 19298, 19299, 19300, 19301, 19302, 19303, 19304],
        [41269]  = [41269, 41269, 41269, 41269, 41269, 41269, 41269, 41269],
        [46843]  = [46843, 46843, 46843, 46843, 46843, 46843, 46843, 46843]
    };

    // 高难配方球色实测概率表（来源：SirenCraft condition_odds.tsv，百分比转概率）。
    private static readonly Dictionary<int, double[]> ExpertConditionOdds = new()
    {
        [115]  = Odds(46, 12, 0, 0, 15, 15, 12, 0, 0, 0, 0),
        [483]  = Odds(37, 12, 0, 0, 0, 15, 12, 12, 12, 0, 0),
        [499]  = Odds(30, 12, 0, 0, 13, 10, 10, 10, 15, 0, 0),
        [435]  = Odds(40, 12, 0, 0, 12, 12, 0, 12, 12, 0, 0),
        [995]  = Odds(32, 4, 0, 0, 0, 15, 10, 12, 15, 12, 0),
        [627]  = Odds(42, 4, 0, 0, 15, 15, 12, 0, 0, 12, 0),
        [1011] = Odds(22, 12, 0, 0, 12, 12, 10, 10, 12, 10, 0),
        [19]   = Odds(48, 12, 0, 0, 40, 0, 0, 0, 0, 0, 0),
        [67]   = Odds(48, 12, 0, 0, 0, 0, 40, 0, 0, 0, 0),
        [35]   = Odds(48, 12, 0, 0, 0, 40, 0, 0, 0, 0, 0),
        [515]  = Odds(68, 2, 0, 0, 0, 0, 0, 0, 0, 30, 0),
        [259]  = Odds(48, 12, 0, 0, 0, 0, 0, 0, 40, 0, 0),
        [131]  = Odds(48, 12, 0, 0, 0, 0, 0, 40, 0, 0, 0),
        [1363] = Odds(45, 12, 0, 0, 13, 0, 10, 0, 12, 0, 8),
        [1491] = Odds(25, 17, 0, 0, 12, 0, 11, 15, 10, 0, 10),
        [243]  = Odds(30, 12, 0, 0, 19, 12, 15, 12, 0, 0, 0),
        [1459] = Odds(32, 12, 0, 0, 15, 10, 0, 12, 14, 0, 5),
        [1523] = Odds(20, 12, 0, 0, 15, 8, 15, 10, 10, 0, 10)
    };

    private readonly ConcurrentDictionary<int, RecipeMetadata?>  recipeCache       = [];
    private readonly ConcurrentDictionary<int, RecipeLevelInfo?> recipeLevelCache  = [];
    private readonly ConcurrentDictionary<uint, bool>            enhancedGoodCache = [];

    private readonly Lock                                                tableLock = new();
    private bool                                                         collectableTablesLoaded;
    private Dictionary<uint, (int Low, int Mid, int High)>               hwdTiers           = [];
    private Dictionary<uint, (int Low, int Mid, int High)>               satisfactionTiers  = [];
    private Dictionary<uint, (int Low, int Mid, int High)>               sharlayanTiers     = [];
    private Dictionary<uint, (int Low, int Mid, int High)>               bankaTiers         = [];
    private Dictionary<(byte Kind, uint ItemID), (int Mid, int Low)>     collectableWorths  = [];
    private bool                                                         missionTablesLoaded;
    private Dictionary<int, (int MissionID, int ActionID, int Charges)>  recipeMissionMap   = [];
    private Dictionary<int, MissionMetadata>                             missionsByID       = [];

    public uint GetActionID(CraftSkill skill, int job)
    {
        if (skill == CraftSkill.None || (uint)job >= 8u)
            return 0u;
        var baseID = CraftActionInfo.Of(skill).GameID;
        return ActionIDsByBase.TryGetValue(baseID, out var ids) ? ids[job] : 0u;
    }

    public bool IsEnhancedGoodTool(uint itemID)
    {
        if (itemID == 0)
            return false;

        return enhancedGoodCache.GetOrAdd(itemID, static id =>
        {
            if (!LuminaGetter.TryGetRow<Item>(id, out var item))
                return false;
            var description = item.Description.ToString();
            return description.Contains("1.75", StringComparison.Ordinal);
        });
    }

    public bool TryGetRecipe(int recipeID, out RecipeMetadata metadata)
    {
        if (recipeID <= 0)
        {
            metadata = null!;
            return false;
        }

        var cached = recipeCache.GetOrAdd(recipeID, LoadRecipeMetadata);
        if (cached is null)
        {
            metadata = null!;
            return false;
        }

        metadata = cached;
        return true;
    }

    public bool TryGetMission(int missionID, out MissionMetadata mission)
    {
        EnsureMissionTables();
        return missionsByID.TryGetValue(missionID, out mission!);
    }

    public RecipeLevelInfo ResolveLevelRow(RecipeMetadata recipe, int crafterLevel)
    {
        if (recipe.MaxAdjustLevel > 0)
        {
            var clamped = Math.Clamp(crafterLevel, 1, recipe.MaxAdjustLevel);
            if (LuminaGetter.TryGetRow<GathererCrafterLvAdjustTable>((uint)clamped, out var adj) &&
                adj.RecipeLevel.RowId > 0 &&
                TryGetRecipeLevel((int)adj.RecipeLevel.RowId, out var adjusted))
            {
                return adjusted with { Durability = 80 };
            }
        }

        if (TryGetRecipeLevel(recipe.RecipeLevel, out var levelRow))
            return levelRow;

        throw new InvalidOperationException($"RecipeLevelTable row {recipe.RecipeLevel} is unavailable.");
    }

    public double[] ResolveConditionOdds(int flags, bool expert, int crafterLevel)
    {
        if (!expert || flags == NORMAL_CONDITIONS_FLAG)
        {
            var good = crafterLevel >= 63 ? 0.25 : 0.20;
            const double EXCELLENT = 0.04;
            return [1.0 - good - EXCELLENT, good, EXCELLENT, 0, 0, 0, 0, 0, 0, 0, 0];
        }

        if (ExpertConditionOdds.TryGetValue(flags, out var known))
            return known;

        // 未知新版本高难球色掩码回退：按启用位均匀分配，避免客户端更新后抛异常中断制作。
        var fallback = new double[11];
        var active = 0;
        for (var bit = 0; bit < 11; bit++)
        {
            if (bit == (int)CraftCondition.Poor)
                continue;
            if ((flags & (1 << bit)) != 0)
                active++;
        }

        if (active == 0)
        {
            fallback[0] = 1.0;
            return fallback;
        }

        var weight = 1.0 / active;
        for (var bit = 0; bit < 11; bit++)
        {
            if (bit == (int)CraftCondition.Poor)
                continue;
            if ((flags & (1 << bit)) != 0)
                fallback[bit] = weight;
        }

        return fallback;
    }

    public CraftSpec CreateSpec
    (
        RecipeMetadata    recipe,
        int               craftsmanship,
        int               control,
        int               cp,
        int               level,
        bool              specialist,
        bool              manipulationUnlocked,
        bool              enhancedGood,
        int               initialQuality = 0,
        CraftRuleOptions? rules          = null
    )
    {
        var lv = ResolveLevelRow(recipe, level);
        var expert = recipe.ExpertFlag && lv.Conditions != NORMAL_CONDITIONS_FLAG;
        var maxQuality = (int)((long)lv.Quality * recipe.QualityFactor / 100);

        var tiers = recipe.Tiers;
        if (recipe.TiersArePercent)
        {
            int Scale(int percent) => (int)((long)percent * lv.Quality * recipe.QualityFactor / 100_000) * 10;
            tiers = (Scale(tiers.Low), Scale(tiers.Mid), Scale(tiers.High));
        }
        else
        {
            tiers = (tiers.Low * 10, tiers.Mid * 10, tiers.High * 10);
        }

        var effectiveRules = rules ?? CraftRuleOptions.Default;
        var odds = ResolveConditionOdds(lv.Conditions, expert, level);

        return new CraftSpec
        {
            MaxProgress            = lv.Difficulty * recipe.DifficultyFactor / 100,
            MaxQuality             = maxQuality,
            MaxDurability          = lv.Durability * recipe.DurabilityFactor / 100,
            MaxCP                  = cp,
            BaseProgress           = CraftSimulator.BaseValue(craftsmanship, 2, lv.ProgressDiv, lv.ProgressMod, level <= lv.Level),
            BaseQuality            = CraftSimulator.BaseValue(control, 35, lv.QualityDiv, lv.QualityMod, level <= lv.Level),
            Level                  = level,
            MinimumQuality         = Math.Max(recipe.RequiredQuality, recipe.Collectable ? tiers.Low : 0),
            Tiers                  = tiers,
            InitialQuality         = Math.Clamp(initialQuality, 0, maxQuality),
            Expert                 = expert,
            Specialist             = specialist,
            ManipulationUnlocked   = manipulationUnlocked,
            TrainedEyeAllowed      = !recipe.ExpertFlag && level >= lv.Level + 10,
            GoodMultiplier         = enhancedGood ? 1.75f : 1.5f,
            MaterialMiracleCharges = recipe.MissionAction == MATERIAL_MIRACLE_ID ? recipe.MissionCharges : 0,
            SteadyHandCharges      = recipe.MissionAction == STEADY_HAND_ID ? recipe.MissionCharges : 0,
            ConditionOdds          = odds,
            GoodReturnsToNormal    = !expert || effectiveRules.ExpertGoodReturnsToNormal,
            Rules                  = effectiveRules
        };
    }

    private bool TryGetRecipeLevel(int id, out RecipeLevelInfo info)
    {
        var cached = recipeLevelCache.GetOrAdd(id, static rowID =>
        {
            if (rowID < 0 || !LuminaGetter.TryGetRow<RecipeLevelTable>((uint)rowID, out var row))
                return null;
            return new RecipeLevelInfo(
                (int)row.RowId,
                row.ClassJobLevel,
                row.Stars,
                row.Difficulty,
                (int)row.Quality,
                Math.Max(1, (int)row.ProgressDivider),
                Math.Max(1, (int)row.QualityDivider),
                row.ProgressModifier,
                row.QualityModifier,
                row.Durability,
                row.ConditionsFlag);
        });
        if (cached is null)
        {
            info = null!;
            return false;
        }

        info = cached;
        return true;
    }

    private RecipeMetadata? LoadRecipeMetadata(int recipeID)
    {
        if (!LuminaGetter.TryGetRow<Recipe>((uint)recipeID, out var row))
            return null;

        var resultItemID = row.ItemResult.RowId;
        if (resultItemID == 0 || !LuminaGetter.TryGetRow<Item>(resultItemID, out var resultItem))
            return null;

        var collectable = resultItem.AlwaysCollectable;
        var tiers = (Low: 0, Mid: 0, High: 0);
        var tiersArePercent = false;
        var tierWorth = (Mid: 0, Low: 0);
        var key = row.CollectableMetadataKey;
        var metaID = row.CollectableMetadata.RowId;

        if (collectable)
        {
            EnsureCollectableTables();
            switch (key)
            {
                case 1 when LuminaGetter.TryGetRow<CollectablesShopRefine>(metaID, out var shopRefine):
                    tiers = (shopRefine.LowCollectability, shopRefine.MidCollectability, shopRefine.HighCollectability);
                    break;
                case 2 when hwdTiers.TryGetValue(resultItemID, out var hwd):
                    tiers = hwd;
                    break;
                case 3 when satisfactionTiers.TryGetValue(resultItemID, out var sat):
                    tiers = sat;
                    break;
                case 4 when sharlayanTiers.TryGetValue(resultItemID, out var shar):
                    tiers = shar;
                    break;
                case 6 when bankaTiers.TryGetValue(resultItemID, out var banka):
                    tiers = banka;
                    break;
                case 7 when LuminaGetter.TryGetRow<WKSMissionToDoEvalutionRefin>(metaID, out var wks):
                    tiers           = (wks.Unknown0, wks.Unknown1, wks.Unknown2);
                    tiersArePercent = true;
                    break;
            }

            collectableWorths.TryGetValue((key, resultItemID), out tierWorth);
        }

        EnsureMissionTables();
        recipeMissionMap.TryGetValue(recipeID, out var missionInfo);

        var ingredients = new List<RecipeIngredientInfo>(8);
        var ingCount = Math.Min(row.Ingredient.Count, row.AmountIngredient.Count);
        for (var i = 0; i < ingCount; i++)
        {
            var ingID = row.Ingredient[i].RowId;
            var amount = row.AmountIngredient[i];
            if (ingID == 0 || amount == 0)
                continue;

            var ilvl = 0;
            var canHQ = false;
            if (LuminaGetter.TryGetRow<Item>(ingID, out var ingItem))
            {
                ilvl  = (int)ingItem.LevelItem.RowId;
                canHQ = ingItem.CanBeHq;
            }

            ingredients.Add(new(ingID, amount, ilvl, canHQ));
        }

        return new RecipeMetadata
        {
            ID                      = recipeID,
            ItemID                  = resultItemID,
            Job                     = (int)row.CraftType.RowId,
            RecipeLevel             = (int)row.RecipeLevelTable.RowId,
            MaxAdjustLevel          = (int)row.MaxAdjustableJobLevel.RowId,
            DifficultyFactor        = row.DifficultyFactor,
            QualityFactor           = row.QualityFactor,
            DurabilityFactor        = row.DurabilityFactor,
            MaterialFactor          = row.MaterialQualityFactor,
            RequiredQuality         = (int)row.RequiredQuality,
            RequiredCraftsmanship   = row.RequiredCraftsmanship,
            RequiredControl         = row.RequiredControl,
            QuickSynthCraftsmanship = row.QuickSynthCraftsmanship,
            QuickSynthControl       = row.QuickSynthControl,
            CanQuickSynth           = row.CanQuickSynth,
            CanHQ                   = row.CanHq,
            ExpertFlag              = row.IsExpert,
            SpecialistOnly          = row.IsSpecializationRequired,
            Collectable             = collectable,
            TiersArePercent         = tiersArePercent,
            Tiers                   = tiers,
            TierWorth               = tierWorth,
            Mission                 = missionInfo.MissionID,
            MissionAction           = missionInfo.ActionID,
            MissionCharges          = missionInfo.Charges,
            RequiredItem            = row.ItemRequired.RowId,
            RequiredStatus          = row.StatusRequired.RowId,
            AmountResult            = Math.Max(1, (int)row.AmountResult),
            Ingredients             = [.. ingredients]
        };
    }

    private void EnsureCollectableTables()
    {
        if (collectableTablesLoaded)
            return;

        using (tableLock.EnterScope())
        {
            if (collectableTablesLoaded)
                return;

            var hwd = new Dictionary<uint, (int, int, int)>();
            var sat = new Dictionary<uint, (int, int, int)>();
            var shar = new Dictionary<uint, (int, int, int)>();
            var banka = new Dictionary<uint, (int, int, int)>();
            var worths = new Dictionary<(byte, uint), (int, int)>();

            void AddWorth(byte kind, uint itemID, int low, int mid, int high)
            {
                if (itemID != 0 && high > 0)
                    worths.TryAdd((kind, itemID), (mid * 100 / high, low * 100 / high));
            }

            foreach (var subrows in LuminaGetter.GetSub<CollectablesShopItem>())
            {
                foreach (var entry in subrows)
                {
                    if (entry.Item.RowId == 0 || !entry.CollectablesShopRewardScrip.IsValid)
                        continue;
                    var scrip = entry.CollectablesShopRewardScrip.Value;
                    AddWorth(1, entry.Item.RowId, scrip.LowReward, scrip.MidReward, scrip.HighReward);
                }
            }

            foreach (var supply in LuminaGetter.Get<HWDCrafterSupply>())
            {
                foreach (var entry in supply.HWDCrafterSupplyParams)
                {
                    var itemID = entry.ItemTradeIn.RowId;
                    if (itemID == 0)
                        continue;
                    hwd.TryAdd(itemID, (entry.BaseCollectableRating, entry.MidCollectableRating, entry.HighCollectableRating));
                    var low = entry.BaseCollectableReward.IsValid ? entry.BaseCollectableReward.Value.ScriptRewardAmount : 0;
                    var mid = entry.MidCollectableReward.IsValid ? entry.MidCollectableReward.Value.ScriptRewardAmount : 0;
                    var high = entry.HighCollectableReward.IsValid ? entry.HighCollectableReward.Value.ScriptRewardAmount : 0;
                    AddWorth(2, itemID, low, mid, high);
                }
            }

            foreach (var subrows in LuminaGetter.GetSub<SatisfactionSupply>())
            {
                foreach (var entry in subrows)
                {
                    var itemID = entry.Item.RowId;
                    if (itemID == 0)
                        continue;
                    sat.TryAdd(itemID, (entry.CollectabilityLow, entry.CollectabilityMid, entry.CollectabilityHigh));
                    if (entry.Reward.IsValid)
                    {
                        var reward = entry.Reward.Value;
                        AddWorth(3, itemID, reward.SatisfactionLow, reward.SatisfactionMid, reward.SatisfactionHigh);
                    }
                }
            }

            foreach (var supply in LuminaGetter.Get<SharlayanCraftWorksSupply>())
            {
                foreach (var entry in supply.Item)
                {
                    if (entry.ItemId.RowId != 0)
                        shar.TryAdd(entry.ItemId.RowId, (entry.CollectabilityMid, entry.CollectabilityHigh, 0));
                }
            }

            foreach (var supply in LuminaGetter.Get<BankaCraftWorksSupply>())
            {
                foreach (var entry in supply.Item)
                {
                    if (entry.ItemId.RowId != 0 && entry.Collectability.IsValid)
                    {
                        var refine = entry.Collectability.Value;
                        banka.TryAdd(entry.ItemId.RowId, (refine.CollectabilityLow, refine.CollectabilityMid, refine.CollectabilityHigh));
                    }
                }
            }

            hwdTiers                = hwd;
            satisfactionTiers       = sat;
            sharlayanTiers          = shar;
            bankaTiers              = banka;
            collectableWorths       = worths;
            collectableTablesLoaded = true;
        }
    }

    private void EnsureMissionTables()
    {
        if (missionTablesLoaded)
            return;

        using (tableLock.EnterScope())
        {
            if (missionTablesLoaded)
                return;

            var byRecipe = new Dictionary<int, (int MissionID, int ActionID, int Charges)>();
            var byMission = new Dictionary<int, MissionMetadata>();

            var itemInfoMap = new Dictionary<uint, uint>();
            foreach (var info in LuminaGetter.Get<WKSItemInfo>())
            {
                if (info.Item.RowId != 0)
                    itemInfoMap[info.RowId] = info.Item.RowId;
            }

            foreach (var unit in LuminaGetter.Get<WKSMissionUnit>())
            {
                if (!unit.WKSMissionRecipe.IsValid)
                    continue;

                var recipeRow = unit.WKSMissionRecipe.Value;
                var recipeIDs = new List<int>(5);
                for (var i = 0; i < recipeRow.Recipe.Count; i++)
                {
                    var rid = (int)recipeRow.Recipe[i].RowId;
                    if (rid > 0)
                        recipeIDs.Add(rid);
                }

                if (recipeIDs.Count == 0)
                    continue;

                var actionID = 0;
                var charges = 0;
                var needByItem = new Dictionary<uint, int>();

                if (unit.MissionToDo.Count > 0 && unit.MissionToDo[0].IsValid)
                {
                    var todo = unit.MissionToDo[0].Value;
                    var tempAction = (int)todo.TemporaryAction.RowId;
                    if (tempAction is MATERIAL_MIRACLE_ID or STEADY_HAND_ID)
                    {
                        actionID = tempAction;
                        charges  = (int)todo.Unknown2;
                    }

                    var reqCount = Math.Min(todo.RequiredItem.Count, todo.RequiredItemQuantity.Count);
                    for (var i = 0; i < reqCount; i++)
                    {
                        var infoID = todo.RequiredItem[i].RowId;
                        if (infoID != 0 && itemInfoMap.TryGetValue(infoID, out var itemID))
                            needByItem[itemID] = todo.RequiredItemQuantity[i];
                    }
                }

                var crafts = new (int RecipeID, int Need)[recipeIDs.Count];
                for (var i = 0; i < recipeIDs.Count; i++)
                {
                    var rid = recipeIDs[i];
                    byRecipe.TryAdd(rid, ((int)unit.RowId, actionID, charges));
                    var need = 0;
                    if (LuminaGetter.TryGetRow<Recipe>((uint)rid, out var r) &&
                        needByItem.TryGetValue(r.ItemResult.RowId, out var qty))
                        need = qty;
                    crafts[i] = (rid, need);
                }

                byMission[(int)unit.RowId] = new((int)unit.RowId, charges, (int)unit.GoldStarRequirement, crafts);
            }

            recipeMissionMap    = byRecipe;
            missionsByID        = byMission;
            missionTablesLoaded = true;
        }
    }

    private static double[] Odds(params int[] percents)
    {
        var result = new double[percents.Length];
        for (var i = 0; i < percents.Length; i++)
            result[i] = percents[i] / 100.0;
        return result;
    }
}

public sealed class SirenCraftEngine
{
    public const double USUAL_GOOD_CHANCE = 0.18;

    private const string RESOURCE_NAME = "OmniToolbox.Data.Crafting.expert.net";

    private static readonly Lazy<SirenCraftEngine> Shared = new(CreateFromEmbeddedResource, LazyThreadSafetyMode.ExecutionAndPublication);

    private readonly ConcurrentDictionary<CraftSolveRequest, (RecipeMetadata Recipe, CraftSpec Spec, CraftAdvisor Advisor)> preparedCache = [];

    public static SirenCraftEngine Instance => Shared.Value;

    public LuminaCraftData Data { get; }
    public CraftPlanner Planner { get; }

    public SirenCraftEngine(LuminaCraftData data, CraftPlanner planner)
    {
        Data    = data;
        Planner = planner;
    }

    private static SirenCraftEngine CreateFromEmbeddedResource()
    {
        using var stream = typeof(SirenCraftEngine).Assembly.GetManifestResourceStream(RESOURCE_NAME)
                           ?? throw new InvalidOperationException($"Embedded resource '{RESOURCE_NAME}' is missing.");
        var net = CraftValueNet.Load(stream);
        return new(new LuminaCraftData(), new CraftPlanner(net) { TimePrice = CraftPlanner.USUAL_TIME_PRICE });
    }

    public bool TryPrepare
    (
        CraftSolveRequest                                                      request,
        out (RecipeMetadata Recipe, CraftSpec Spec, CraftAdvisor Advisor)      result,
        out string                                                             error
    )
    {
        error = string.Empty;
        var key = request with { InitialQuality = 0 };
        if (preparedCache.TryGetValue(key, out result))
            return true;

        if (!Data.TryGetRecipe(request.Recipe, out var recipe))
        {
            error  = "recipe_unavailable";
            result = default;
            return false;
        }

        if (request.Level is < 1 or > 200 || request.Craftsmanship < 1 || request.Control < 0 || request.CP < 0)
        {
            error  = "crafter_stats_invalid";
            result = default;
            return false;
        }

        var spec = Data.CreateSpec(
            recipe,
            request.Craftsmanship,
            request.Control,
            request.CP,
            request.Level,
            request.Specialist,
            request.Manipulation,
            request.EnhancedGood);

        if (!spec.Expert && Data.ResolveLevelRow(recipe, request.Level).Level >= 90)
        {
            var odds = (double[])spec.ConditionOdds.Clone();
            odds[(int)CraftCondition.Excellent] *= USUAL_GOOD_CHANCE / odds[(int)CraftCondition.Good];
            odds[(int)CraftCondition.Good]       = USUAL_GOOD_CHANCE;
            odds[0]                              = 1.0 - odds[(int)CraftCondition.Good] - odds[(int)CraftCondition.Excellent];
            spec                                 = spec.With(odds: odds);
        }

        if (preparedCache.Count > 256)
            preparedCache.Clear();

        result             = (recipe, spec, CreateAdvisor(request, recipe, spec));
        preparedCache[key] = result;
        return true;
    }

    public bool TryPrepare
    (
        CraftSolveRequest                                                 request,
        out (RecipeMetadata Recipe, CraftSpec Spec, CraftAdvisor Advisor) result
    ) => TryPrepare(request, out result, out _);

    public CraftAdvisor CreateAdvisor(CraftSolveRequest request, RecipeMetadata recipe, CraftSpec spec)
    {
        var topQuality = request.Goal == CraftGoal.Finish
            ? recipe.RequiredQuality
            : request.Quality > 0
                ? Math.Clamp(request.Quality, Math.Min(recipe.RequiredQuality, spec.MaxQuality), spec.MaxQuality)
                : spec.GoalQualityFor(recipe);
        return new(Planner, recipe, spec, topQuality, depth: request.Depth, topOnly: request.Goal != CraftGoal.Best);
    }

    public float EvaluateOpeningChance(CraftSolveRequest request, int initialQuality, int delineations)
    {
        if (!TryPrepare(request, out var prepared))
            return 0f;

        var initial = CraftSimulator.Initial(prepared.Spec) with
        {
            Quality = Math.Clamp(initialQuality, 0, prepared.Spec.MaxQuality)
        };
        var advice = prepared.Advisor.Advise(initial, skill => Data.GetActionID(skill, prepared.Recipe.Job), options: 1, delineations: delineations);
        return advice.IsValid ? advice.Chance : 0f;
    }

    public bool CanCompleteCraft
    (
        CraftSolveRequest request,
        int               initialQuality,
        int               delineations,
        bool              requireHQ,
        out string        error
    )
    {
        error = string.Empty;
        if (!TryPrepare(request, out var prepared, out error))
            return false;

        var recipe = prepared.Recipe;
        var spec = prepared.Spec;
        var clampedSheets = Math.Max(0, delineations);
        var initial = CraftSimulator.Initial(spec) with
        {
            Quality = Math.Clamp(initialQuality, 0, spec.MaxQuality)
        };
        var opening = prepared.Advisor.Advise(
            initial,
            skill => Data.GetActionID(skill, recipe.Job),
            options: 1,
            delineations: clampedSheets);
        if (!opening.IsValid)
        {
            error = "craft_solver_uncompletable";
            return false;
        }

        // 高难配方依赖特殊状态推进，不以全白球路径硬拒，仅校验开局存在有效完成概率。
        if (recipe.ExpertFlag)
        {
            var minChance = requireHQ ? 0.05f : 0.01f;
            if (opening.Chance >= minChance)
                return true;

            if (!requireHQ && request.Goal != CraftGoal.Finish &&
                TryPrepare(request with { Goal = CraftGoal.Finish }, out var finishPrep))
            {
                var finishInitial = CraftSimulator.Initial(finishPrep.Spec) with
                {
                    Quality = Math.Clamp(initialQuality, 0, finishPrep.Spec.MaxQuality)
                };
                var finishOpening = finishPrep.Advisor.Advise(
                    finishInitial,
                    skill => Data.GetActionID(skill, recipe.Job),
                    options: 1,
                    delineations: clampedSheets);
                if (finishOpening.IsValid && finishOpening.Chance >= 0.05f)
                    return true;
            }

            error = "craft_solver_uncompletable";
            return false;
        }

        // 常规配方先做 1-ply 全白球快验，未过时以执行同款 2-ply 复核，兼顾速度与准确度。
        if (SimulateNormalRollout(request with { Depth = 1 }, initialQuality, clampedSheets, requireHQ, opening.Chance) ||
            SimulateNormalRollout(request with { Depth = 2 }, initialQuality, clampedSheets, requireHQ, opening.Chance))
        {
            return true;
        }

        error = "craft_solver_uncompletable";
        return false;
    }

    private bool SimulateNormalRollout
    (
        CraftSolveRequest request,
        int               initialQuality,
        int               delineations,
        bool              requireHQ,
        float             openingChance
    )
    {
        if (!TryPrepare(request, out var prepared))
            return false;

        var recipe = prepared.Recipe;
        var spec = prepared.Spec;
        var advisor = prepared.Advisor;
        var state = CraftSimulator.Initial(spec) with
        {
            Quality = Math.Clamp(initialQuality, 0, spec.MaxQuality)
        };
        var sheets = delineations;
        var minQuality = recipe.RequiredQuality > 0
            ? recipe.RequiredQuality
            : recipe.Collectable
                ? spec.Tiers.Low
                : 0;

        for (var step = 0; step < 80 && !CraftSimulator.IsFinished(spec, state); step++)
        {
            var advice = advisor.Advise(
                state,
                skill => Data.GetActionID(skill, recipe.Job),
                options: 1,
                delineations: sheets);
            if (!advice.IsValid || CraftSimulator.Check(spec, state, advice.Skill) != CraftActionError.None)
                return false;

            if (advice.Skill is CraftSkill.CarefulObservation or CraftSkill.HeartAndSoul or CraftSkill.QuickInnovation && sheets > 0)
                sheets--;

            state = CraftSimulator.Apply(spec, state, advice.Skill, success: true, CraftCondition.Normal);
        }

        if (state.Progress < spec.MaxProgress)
            return false;
        if (minQuality > 0 && state.Quality < minQuality)
            return false;
        if (requireHQ && recipe.CanHQ &&
            CraftSimulator.HQPercent(state.Quality, spec.MaxQuality) < 100 &&
            (openingChance < 0.50f || state.Quality <= 0))
            return false;

        return true;
    }
}
