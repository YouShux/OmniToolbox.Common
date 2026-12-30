using System.Runtime.CompilerServices;

namespace OmniToolbox.Game.Crafting.SirenCraft;

public static class CraftSimulator
{
    public const int MAX_INNER_QUIET = 10;
    public const int MATERIAL_MIRACLE_DURATION_MS = 45_000;

    private static readonly byte[] HQTable =
    [
        1, 1, 1, 1, 1, 2, 2, 2, 2, 3, 3, 3, 3, 4, 4, 4, 4, 5, 5, 5, 5, 6, 6, 6, 6, 7, 7, 7, 7, 8, 8, 8, 9, 9, 9, 10, 10, 10, 11, 11, 11, 12, 12, 12, 13,
        13, 13, 14, 14, 14, 15, 15, 15, 16, 16, 17, 17, 17, 18, 18, 18, 19, 19, 20, 20, 21, 22, 23, 24, 26, 28, 31, 34, 38, 42, 47, 52, 58, 64, 68, 71,
        74, 76, 78, 80, 81, 82, 83, 84, 85, 86, 87, 88, 89, 90, 91, 92, 94, 96, 98, 100
    ];

    public static int HQPercent(int quality, int maxQuality) =>
        maxQuality <= 0 ? 0 : HQTable[Math.Clamp((int)((long)quality * 100 / maxQuality), 0, 100)];

    // 整数运算避免浮点边界少 1，与客户端制作基础值一致。
    public static int BaseValue(int stat, int offset, int div, int mod, bool applyMod)
    {
        var n = (stat * 10L) + ((long)offset * div);
        long d = div;
        if (applyMod)
        {
            n *= mod;
            d *= 100;
        }

        return (int)(n / d);
    }

    public static int InitialQuality(RecipeMetadata recipe, int maxQuality, ReadOnlySpan<int> hqAmounts)
    {
        if (hqAmounts.IsEmpty || recipe.MaterialFactor == 0)
            return 0;

        long hq = 0;
        long all = 0;
        for (var i = 0; i < recipe.Ingredients.Length; i++)
        {
            var g = recipe.Ingredients[i];
            if (!g.CanBeHQ)
                continue;
            all += (long)g.ItemLevel * g.Amount;
            var count = i < hqAmounts.Length ? Math.Clamp(hqAmounts[i], 0, g.Amount) : 0;
            hq += (long)g.ItemLevel * count;
        }

        return all == 0 ? 0 : (int)(hq * maxQuality * recipe.MaterialFactor / 100 / all);
    }

    public static CraftState Initial(CraftSpec spec) => new()
    {
        Step                   = 1,
        Durability             = (short)spec.MaxDurability,
        CP                     = (short)spec.MaxCP,
        Quality                = Math.Min(spec.InitialQuality, spec.MaxQuality),
        Condition              = CraftCondition.Normal,
        TrainedPerfectionReady = spec.Level >= CraftActionInfo.Of(CraftSkill.TrainedPerfection).Level,
        HeartAndSoulReady      = spec.Specialist && spec.Level >= CraftActionInfo.Of(CraftSkill.HeartAndSoul).Level,
        QuickInnovationLeft    = (byte)(spec.Specialist && spec.Level >= CraftActionInfo.Of(CraftSkill.QuickInnovation).Level ? 1 : 0),
        CarefulObservationLeft = (byte)(spec.Specialist && spec.Level >= CraftActionInfo.Of(CraftSkill.CarefulObservation).Level ? 3 : 0),
        MaterialMiracleLeft    = (byte)spec.MaterialMiracleCharges,
        SteadyHandLeft         = (byte)spec.SteadyHandCharges
    };

    public static CraftOutcome Outcome(CraftSpec spec, in CraftState state)
    {
        if (state.Progress >= spec.MaxProgress)
            return state.Quality >= spec.MinimumQuality ? CraftOutcome.Completed : CraftOutcome.BelowRequirement;
        return state.Durability <= 0 ? CraftOutcome.Broken : CraftOutcome.InProgress;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool IsFinished(CraftSpec spec, in CraftState state) =>
        state.Progress >= spec.MaxProgress || state.Durability <= 0;

    public static CraftActionError Check(CraftSpec spec, in CraftState state, CraftSkill skill)
    {
        if (IsFinished(spec, state))
            return CraftActionError.CraftFinished;
        if (spec.Level < CraftActionInfo.Of(skill).Level)
            return CraftActionError.LevelTooLow;

        var error = skill switch
        {
            CraftSkill.None => CraftActionError.NotAvailable,
            CraftSkill.IntensiveSynthesis or CraftSkill.PreciseTouch or CraftSkill.TricksOfTheTrade =>
                IsGood(state.Condition) || state.HeartAndSoulActive ? CraftActionError.None : CraftActionError.NeedsGood,
            CraftSkill.PrudentSynthesis or CraftSkill.PrudentTouch =>
                state.WasteNot == 0 ? CraftActionError.None : CraftActionError.WasteNotActive,
            CraftSkill.MuscleMemory or CraftSkill.Reflect =>
                state.Step == 1 ? CraftActionError.None : CraftActionError.FirstStepOnly,
            CraftSkill.TrainedEye =>
                state.Step != 1
                    ? CraftActionError.FirstStepOnly
                    : spec.TrainedEyeAllowed
                        ? CraftActionError.None
                        : CraftActionError.RecipeNotEligible,
            CraftSkill.TrainedFinesse =>
                state.InnerQuiet == MAX_INNER_QUIET ? CraftActionError.None : CraftActionError.NeedsInnerQuiet,
            CraftSkill.ByregotsBlessing =>
                state.InnerQuiet > 0 ? CraftActionError.None : CraftActionError.NeedsInnerQuiet,
            CraftSkill.DaringTouch =>
                state.Expedience > 0 ? CraftActionError.None : CraftActionError.NeedsExpedience,
            CraftSkill.Manipulation =>
                spec.ManipulationUnlocked ? CraftActionError.None : CraftActionError.NotAvailable,
            CraftSkill.TrainedPerfection =>
                state.TrainedPerfectionReady ? CraftActionError.None : CraftActionError.NoChargesLeft,
            CraftSkill.CarefulObservation =>
                !spec.Specialist
                    ? CraftActionError.NotAvailable
                    : state.CarefulObservationLeft > 0
                        ? CraftActionError.None
                        : CraftActionError.NoChargesLeft,
            CraftSkill.HeartAndSoul =>
                !spec.Specialist
                    ? CraftActionError.NotAvailable
                    : state.HeartAndSoulReady
                        ? CraftActionError.None
                        : CraftActionError.NoChargesLeft,
            CraftSkill.QuickInnovation =>
                !spec.Specialist
                    ? CraftActionError.NotAvailable
                    : state.QuickInnovationLeft == 0
                        ? CraftActionError.NoChargesLeft
                        : state.Innovation > 0
                            ? CraftActionError.InnovationActive
                            : CraftActionError.None,
            CraftSkill.MaterialMiracle =>
                spec.MaterialMiracleCharges == 0
                    ? CraftActionError.NotAvailable
                    : state.MaterialMiracleLeft > 0 && state.MaterialMiracleMs <= 0
                        ? CraftActionError.None
                        : CraftActionError.NoChargesLeft,
            CraftSkill.SteadyHand =>
                spec.SteadyHandCharges == 0
                    ? CraftActionError.NotAvailable
                    : state.SteadyHandLeft > 0
                        ? CraftActionError.None
                        : CraftActionError.NoChargesLeft,
            _ => CraftActionError.None
        };

        if (error != CraftActionError.None)
            return error;

        return state.CP >= CPCost(state, skill) ? CraftActionError.None : CraftActionError.NotEnoughCP;
    }

    public static int CPCost(in CraftState state, CraftSkill skill)
    {
        int cost = skill switch
        {
            CraftSkill.StandardTouch when state.Combo == CraftCombo.BasicTouch => 18,
            CraftSkill.AdvancedTouch when state.Combo is CraftCombo.StandardTouch or CraftCombo.Observe => 18,
            _ => CraftActionInfo.Of(skill).CP
        };
        return state.Condition == CraftCondition.Pliant ? (cost + 1) / 2 : cost;
    }

    public static int DurabilityCost(in CraftState state, CraftSkill skill)
    {
        int cost = CraftActionInfo.Of(skill).Durability;
        if (cost == 0 || state.TrainedPerfectionActive)
            return 0;
        if (state.WasteNot > 0)
            cost = (cost + 1) / 2;
        if (state.Condition is CraftCondition.Sturdy or CraftCondition.Robust)
            cost = (cost + 1) / 2;
        return cost;
    }

    public static double SuccessRate(in CraftState state, CraftSkill skill)
    {
        int p = CraftActionInfo.Of(skill).SuccessPercent;
        if (p == 100 || state.SteadyHand > 0)
            return 1.0;
        return (state.Condition == CraftCondition.Centered ? p + 25 : p) / 100.0;
    }

    public static int ProgressGain(CraftSpec spec, in CraftState state, CraftSkill skill)
    {
        var efficiency = skill switch
        {
            CraftSkill.BasicSynthesis => spec.Level >= 31 ? 120 : 100,
            CraftSkill.CarefulSynthesis => spec.Level >= 82 ? 180 : 150,
            CraftSkill.RapidSynthesis => spec.Level >= 63 ? 500 : 250,
            CraftSkill.Groundwork => (spec.Level >= 86 ? 360 : 300) / (state.Durability >= DurabilityCost(state, skill) ? 1 : 2),
            CraftSkill.IntensiveSynthesis => 400,
            CraftSkill.PrudentSynthesis => 180,
            CraftSkill.MuscleMemory => 300,
            CraftSkill.DelicateSynthesis => spec.Level >= 94 ? 150 : 100,
            _ => 0
        };
        if (efficiency == 0)
            return 0;

        var buff = 2 + (state.MuscleMemory > 0 ? 2 : 0) + (state.Veneration > 0 ? 1 : 0);
        var condition = state.Condition == CraftCondition.Malleable ? 3 : 2;
        return (int)((long)spec.BaseProgress * efficiency * buff * condition / 400);
    }

    public static int QualityGain(CraftSpec spec, in CraftState state, CraftSkill skill)
    {
        var efficiency = skill switch
        {
            CraftSkill.BasicTouch or CraftSkill.HastyTouch or CraftSkill.PrudentTouch or CraftSkill.TrainedFinesse
                or CraftSkill.RefinedTouch or CraftSkill.DelicateSynthesis => 100,
            CraftSkill.StandardTouch => 125,
            CraftSkill.AdvancedTouch or CraftSkill.DaringTouch or CraftSkill.PreciseTouch => 150,
            CraftSkill.PreparatoryTouch => 200,
            CraftSkill.Reflect => 300,
            CraftSkill.ByregotsBlessing => 100 + (20 * state.InnerQuiet),
            CraftSkill.TrainedEye => -1,
            _ => 0
        };
        if (efficiency == 0)
            return 0;
        if (efficiency < 0)
            return spec.MaxQuality;

        // 客户端品质以单精度固定顺序连乘后截断，勿改为双精度或整数。
        var buff = 1f + (state.GreatStrides > 0 ? 1f : 0f) + (state.Innovation > 0 ? 0.5f : 0f);
        var innerQuiet = 1f + (state.InnerQuiet / 10f);
        var condition = state.Condition switch
        {
            CraftCondition.Good => spec.GoodMultiplier,
            CraftCondition.Excellent => 4f,
            CraftCondition.Poor => 0.5f,
            _ => 1f
        };
        if (!spec.Rules.SinglePrecisionQuality)
            return (int)((long)spec.BaseQuality * efficiency * (int)(buff * 2) * (10 + state.InnerQuiet) * (int)(condition * 4) / 8000);

        var q = spec.BaseQuality * (float)efficiency / 100f;
        q *= buff;
        q *= innerQuiet;
        q *= condition;
        return (int)q;
    }

    public static bool ChangesCondition(CraftSpec spec, CraftSkill skill) =>
        !CraftActionInfo.Of(skill).Has(CraftActionTraits.Free) ||
        skill == CraftSkill.CarefulObservation ||
        (skill == CraftSkill.MaterialMiracle && spec.Rules.MiracleChangesConditionAtOnce);

    public static ReadOnlySpan<double> NextConditionOdds(CraftSpec spec, in CraftState state, CraftSkill skill)
    {
        if (!ChangesCondition(spec, skill))
            return spec.Certain(state.Condition);
        return MiracleActiveAfter(state, skill) ? spec.MiracleOdds : spec.OddsAfter(state.Condition);
    }

    public static CraftState Apply(CraftSpec spec, in CraftState state, CraftSkill skill, bool success, CraftCondition nextCondition)
    {
        ref readonly var info = ref CraftActionInfo.Of(skill);
        var free = info.Has(CraftActionTraits.Free);
        var next = state;

        next.CP         = (short)(state.CP - CPCost(state, skill));
        next.Durability = (short)Math.Max(0, state.Durability - DurabilityCost(state, skill));
        if (info.Durability > 0)
            next.TrainedPerfectionActive = false;

        if (success)
        {
            var progress = ProgressGain(spec, state, skill);
            if (progress > 0)
            {
                next.MuscleMemory = 0;
                next.Progress     = Math.Min(state.Progress + progress, spec.MaxProgress);
                if (next.Progress >= spec.MaxProgress && state.FinalAppraisal > 0)
                {
                    next.Progress       = spec.MaxProgress - 1;
                    next.FinalAppraisal = 0;
                }
            }

            if (info.Has(CraftActionTraits.Quality))
            {
                next.Quality      = Math.Min(state.Quality + QualityGain(spec, state, skill), spec.MaxQuality);
                next.GreatStrides = 0;
                next.InnerQuiet   = (byte)InnerQuietAfter(spec, state, skill);
            }
        }

        if (state.HeartAndSoulActive && !IsGood(state.Condition) &&
            skill is CraftSkill.IntensiveSynthesis or CraftSkill.PreciseTouch or CraftSkill.TricksOfTheTrade)
            next.HeartAndSoulActive = false;

        if (IsFinished(spec, next))
        {
            if (!free)
                next.Step++;
            next.Combo = CraftCombo.None;
            return next;
        }

        if (!free)
        {
            next.Step++;
            if (state.Manipulation > 0 && skill != CraftSkill.Manipulation)
                next.Durability = (short)Math.Min(spec.MaxDurability, next.Durability + 5);

            Tick(ref next.WasteNot);
            Tick(ref next.Manipulation);
            Tick(ref next.GreatStrides);
            Tick(ref next.Innovation);
            Tick(ref next.Veneration);
            Tick(ref next.MuscleMemory);
            Tick(ref next.FinalAppraisal);
            Tick(ref next.SteadyHand);
            Tick(ref next.Expedience);
        }
        else if (spec.Rules.FreeActionsClearExpedience)
        {
            next.Expedience = 0;
        }

        var extra = state.Condition == CraftCondition.Primed ? 2 : 0;
        switch (skill)
        {
            case CraftSkill.WasteNot: next.WasteNot = (byte)(4 + extra); break;
            case CraftSkill.WasteNot2: next.WasteNot = (byte)(8 + extra); break;
            case CraftSkill.Manipulation: next.Manipulation = (byte)(8 + extra); break;
            case CraftSkill.GreatStrides: next.GreatStrides = (byte)(3 + extra); break;
            case CraftSkill.Innovation: next.Innovation = (byte)(4 + extra); break;
            case CraftSkill.Veneration: next.Veneration = (byte)(4 + extra); break;
            case CraftSkill.MuscleMemory: next.MuscleMemory = (byte)(5 + extra); break;
            case CraftSkill.FinalAppraisal: next.FinalAppraisal = (byte)(5 + extra); break;
            case CraftSkill.QuickInnovation:
                next.Innovation = (byte)(1 + extra);
                next.QuickInnovationLeft--;
                break;
            case CraftSkill.HeartAndSoul:
                next.HeartAndSoulActive = true;
                next.HeartAndSoulReady  = false;
                break;
            case CraftSkill.CarefulObservation: next.CarefulObservationLeft--; break;
            case CraftSkill.TrainedPerfection:
                next.TrainedPerfectionActive = true;
                next.TrainedPerfectionReady  = false;
                break;
            case CraftSkill.SteadyHand:
                next.SteadyHand = (byte)(3 + (spec.Rules.PrimedExtendsSteadyHand ? extra : 0));
                next.SteadyHandLeft--;
                break;
            case CraftSkill.MastersMend: next.Durability = (short)Math.Min(spec.MaxDurability, next.Durability + 30); break;
            case CraftSkill.ImmaculateMend: next.Durability = (short)spec.MaxDurability; break;
            case CraftSkill.TricksOfTheTrade: next.CP = (short)Math.Min(spec.MaxCP, next.CP + 20); break;
            case CraftSkill.HastyTouch when success && spec.Level >= 96 && state.Expedience == 0: next.Expedience = 1; break;
        }

        next.MaterialMiracleMs = Math.Max(0, state.MaterialMiracleMs - DurationMs(skill));
        if (skill == CraftSkill.MaterialMiracle)
        {
            next.MaterialMiracleMs = MATERIAL_MIRACLE_DURATION_MS;
            next.MaterialMiracleLeft--;
        }

        if (!free || spec.Rules.FreeActionsBreakCombo)
            next.Combo = ComboAfter(spec, state, skill);
        if (ChangesCondition(spec, skill))
            next.Condition = nextCondition;

        return next;
    }

    private static bool IsGood(CraftCondition condition) =>
        condition is CraftCondition.Good or CraftCondition.Excellent;

    private static int DurationMs(CraftSkill skill) =>
        (int)(CraftActionInfo.Of(skill).Seconds * 1000);

    private static bool MiracleActiveAfter(in CraftState state, CraftSkill skill) =>
        skill == CraftSkill.MaterialMiracle || state.MaterialMiracleMs > DurationMs(skill);

    private static int InnerQuietAfter(CraftSpec spec, in CraftState state, CraftSkill skill)
    {
        if (skill == CraftSkill.ByregotsBlessing || spec.Level < 11)
            return 0;

        var gain = skill switch
        {
            CraftSkill.PreparatoryTouch or CraftSkill.PreciseTouch or CraftSkill.Reflect => 2,
            CraftSkill.RefinedTouch when state.Combo == CraftCombo.BasicTouch => 2,
            _ => 1
        };
        return Math.Min(MAX_INNER_QUIET, state.InnerQuiet + gain);
    }

    private static CraftCombo ComboAfter(CraftSpec spec, in CraftState state, CraftSkill skill) => skill switch
    {
        CraftSkill.BasicTouch => CraftCombo.BasicTouch,
        CraftSkill.StandardTouch when state.Combo == CraftCombo.BasicTouch || spec.Rules.LooseAdvancedTouchCombo => CraftCombo.StandardTouch,
        CraftSkill.Observe => CraftCombo.Observe,
        _ => CraftCombo.None
    };

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Tick(ref byte turns)
    {
        if (turns > 0)
            turns--;
    }
}

public readonly record struct CraftObservedStep(CraftSkill Skill, bool Success, CraftState State);

public static class CraftTracker
{
    public static CraftState Visible(in CraftState state) => state with
    {
        Combo                  = default,
        CarefulObservationLeft = 0,
        QuickInnovationLeft    = 0,
        HeartAndSoulReady      = false,
        TrainedPerfectionReady = false,
        MaterialMiracleLeft    = 0,
        SteadyHandLeft         = 0,
        MaterialMiracleMs      = state.MaterialMiracleMs > 0 ? 1 : 0,
        Expedience             = (byte)(state.Expedience > 0 ? 1 : 0)
    };

    public static CraftObservedStep Advance(CraftSpec spec, in CraftState before, in CraftState seen, CraftSkill hint = CraftSkill.None)
    {
        var want = Visible(seen);
        var miracle = before.MaterialMiracleMs <= 0 && seen.MaterialMiracleMs > 0;
        want.MaterialMiracleMs = 0;

        var found = default(CraftObservedStep);
        foreach (var info in CraftActionInfo.All)
        {
            var skill = info.Skill;
            if ((skill == CraftSkill.MaterialMiracle) != miracle ||
                (found.Skill != CraftSkill.None && skill != hint) ||
                CraftSimulator.Check(spec, before, skill) != CraftActionError.None)
                continue;

            var branches = CraftSimulator.SuccessRate(before, skill) < 1.0 ? 2 : 1;
            for (var failed = 0; failed < branches; failed++)
            {
                var next = CraftSimulator.Apply(spec, before, skill, failed == 0, seen.Condition);
                var same = Visible(next) with { MaterialMiracleMs = 0 };
                var matches = CraftSimulator.IsFinished(spec, next)
                    ? same.Progress == want.Progress && same.Quality == want.Quality &&
                      Math.Max((short)0, same.Durability) == Math.Max((short)0, want.Durability)
                    : same == want;
                if (!matches)
                    continue;

                found = new(skill, failed == 0, next with { MaterialMiracleMs = seen.MaterialMiracleMs });
                break;
            }
        }

        if (found.Skill != CraftSkill.None)
            return found;

        return new(CraftSkill.None, false, seen with
        {
            Combo                  = CraftCombo.None,
            MaterialMiracleLeft    = Spent(before.MaterialMiracleLeft, miracle),
            SteadyHandLeft         = Spent(before.SteadyHandLeft, seen.SteadyHand > before.SteadyHand),
            CarefulObservationLeft = before.CarefulObservationLeft,
            QuickInnovationLeft    = before.QuickInnovationLeft,
            HeartAndSoulReady      = before.HeartAndSoulReady && !seen.HeartAndSoulActive,
            TrainedPerfectionReady = before.TrainedPerfectionReady && !seen.TrainedPerfectionActive
        });
    }

    private static byte Spent(byte left, bool used) =>
        used && left > 0 ? (byte)(left - 1) : left;
}
