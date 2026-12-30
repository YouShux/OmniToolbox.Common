using System.Runtime.InteropServices;

namespace OmniToolbox.Game.Crafting.SirenCraft;

public enum CraftCondition : byte
{
    Normal    = 0,
    Good      = 1,
    Excellent = 2,
    Poor      = 3,
    Centered  = 4,
    Sturdy    = 5,
    Pliant    = 6,
    Malleable = 7,
    Primed    = 8,
    GoodOmen  = 9,
    Robust    = 10
}

public enum CraftSkill : byte
{
    None,
    BasicSynthesis,
    CarefulSynthesis,
    RapidSynthesis,
    Groundwork,
    IntensiveSynthesis,
    PrudentSynthesis,
    MuscleMemory,
    BasicTouch,
    StandardTouch,
    AdvancedTouch,
    HastyTouch,
    DaringTouch,
    PreparatoryTouch,
    PreciseTouch,
    PrudentTouch,
    TrainedFinesse,
    RefinedTouch,
    Reflect,
    ByregotsBlessing,
    TrainedEye,
    DelicateSynthesis,
    Veneration,
    Innovation,
    GreatStrides,
    WasteNot,
    WasteNot2,
    Manipulation,
    MastersMend,
    ImmaculateMend,
    TricksOfTheTrade,
    Observe,
    FinalAppraisal,
    TrainedPerfection,
    CarefulObservation,
    HeartAndSoul,
    QuickInnovation,
    MaterialMiracle,
    SteadyHand
}

public enum CraftCombo : byte
{
    None,
    BasicTouch,
    StandardTouch,
    Observe
}

public enum CraftActionError : byte
{
    None,
    CraftFinished,
    LevelTooLow,
    NotAvailable,
    NotEnoughCP,
    FirstStepOnly,
    NeedsGood,
    WasteNotActive,
    NeedsInnerQuiet,
    NeedsExpedience,
    NoChargesLeft,
    InnovationActive,
    RecipeNotEligible
}

public enum CraftOutcome : byte
{
    InProgress,
    Broken,
    BelowRequirement,
    Completed
}

public enum CraftGoal : byte
{
    Best,
    Top,
    Finish
}

[Flags]
public enum CraftActionTraits : ushort
{
    None       = 0,
    Progress   = 1,
    Quality    = 2,
    Free       = 4,
    Specialist = 8,
    Mission    = 16,
    Long       = 32
}

public readonly record struct CraftActionInfo
(
    CraftSkill        Skill,
    uint              GameID,
    byte              Level,
    short             CP,
    byte              Durability,
    byte              SuccessPercent,
    CraftActionTraits Traits
)
{
    public bool Has(CraftActionTraits trait) => (Traits & trait) != 0;

    public float Seconds => Has(CraftActionTraits.Long) ? 2.5f : 1.25f;

    private const CraftActionTraits P = CraftActionTraits.Progress;
    private const CraftActionTraits Q = CraftActionTraits.Quality;
    private const CraftActionTraits L = CraftActionTraits.Long;
    private const CraftActionTraits F = CraftActionTraits.Free;
    private const CraftActionTraits S = CraftActionTraits.Specialist;
    private const CraftActionTraits M = CraftActionTraits.Mission;

    // 顺序必须与 CraftSkill 枚举值严格一一对应，GameID 为刻木匠基准技能 ID。
    private static readonly CraftActionInfo[] Table = Build(
        new(CraftSkill.None, 0, 0, 0, 0, 100, CraftActionTraits.None),
        new(CraftSkill.BasicSynthesis, 100001, 1, 0, 10, 100, P | L),
        new(CraftSkill.CarefulSynthesis, 100203, 62, 7, 10, 100, P | L),
        new(CraftSkill.RapidSynthesis, 100363, 9, 0, 10, 50, P | L),
        new(CraftSkill.Groundwork, 100403, 72, 18, 20, 100, P | L),
        new(CraftSkill.IntensiveSynthesis, 100315, 78, 6, 10, 100, P | L),
        new(CraftSkill.PrudentSynthesis, 100427, 88, 18, 5, 100, P | L),
        new(CraftSkill.MuscleMemory, 100379, 54, 6, 10, 100, P | L),
        new(CraftSkill.BasicTouch, 100002, 5, 18, 10, 100, Q | L),
        new(CraftSkill.StandardTouch, 100004, 18, 32, 10, 100, Q | L),
        new(CraftSkill.AdvancedTouch, 100411, 68, 46, 10, 100, Q | L),
        new(CraftSkill.HastyTouch, 100355, 9, 0, 10, 60, Q | L),
        new(CraftSkill.DaringTouch, 100451, 96, 0, 10, 60, Q | L),
        new(CraftSkill.PreparatoryTouch, 100299, 71, 40, 20, 100, Q | L),
        new(CraftSkill.PreciseTouch, 100128, 53, 18, 10, 100, Q | L),
        new(CraftSkill.PrudentTouch, 100227, 66, 25, 5, 100, Q | L),
        new(CraftSkill.TrainedFinesse, 100435, 90, 32, 0, 100, Q | L),
        new(CraftSkill.RefinedTouch, 100443, 92, 24, 10, 100, Q | L),
        new(CraftSkill.Reflect, 100387, 69, 6, 10, 100, Q | L),
        new(CraftSkill.ByregotsBlessing, 100339, 50, 24, 10, 100, Q | L),
        new(CraftSkill.TrainedEye, 100283, 80, 250, 0, 100, Q | L),
        new(CraftSkill.DelicateSynthesis, 100323, 76, 32, 10, 100, P | Q | L),
        new(CraftSkill.Veneration, 19297, 15, 18, 0, 100, CraftActionTraits.None),
        new(CraftSkill.Innovation, 19004, 26, 18, 0, 100, CraftActionTraits.None),
        new(CraftSkill.GreatStrides, 260, 21, 32, 0, 100, CraftActionTraits.None),
        new(CraftSkill.WasteNot, 4631, 15, 56, 0, 100, CraftActionTraits.None),
        new(CraftSkill.WasteNot2, 4639, 47, 98, 0, 100, CraftActionTraits.None),
        new(CraftSkill.Manipulation, 4574, 65, 96, 0, 100, CraftActionTraits.None),
        new(CraftSkill.MastersMend, 100003, 7, 88, 0, 100, L),
        new(CraftSkill.ImmaculateMend, 100467, 98, 112, 0, 100, L),
        new(CraftSkill.TricksOfTheTrade, 100371, 13, 0, 0, 100, L),
        new(CraftSkill.Observe, 100010, 13, 7, 0, 100, L),
        new(CraftSkill.FinalAppraisal, 19012, 42, 1, 0, 100, F),
        new(CraftSkill.TrainedPerfection, 100475, 100, 0, 0, 100, L),
        new(CraftSkill.CarefulObservation, 100395, 55, 0, 0, 100, F | S | L),
        new(CraftSkill.HeartAndSoul, 100419, 86, 0, 0, 100, F | S | L),
        new(CraftSkill.QuickInnovation, 100459, 96, 0, 0, 100, F | S | L),
        new(CraftSkill.MaterialMiracle, 41269, 0, 0, 0, 100, F | M),
        new(CraftSkill.SteadyHand, 46843, 0, 0, 0, 100, M));

    private static CraftActionInfo[] Build(params CraftActionInfo[] rows)
    {
        for (var i = 0; i < rows.Length; i++)
        {
            if ((int)rows[i].Skill != i)
                throw new InvalidOperationException($"CraftActionInfo table index mismatch at {rows[i].Skill}.");
        }

        return rows;
    }

    public static ref readonly CraftActionInfo Of(CraftSkill skill) => ref Table[(int)skill];

    public static ReadOnlySpan<CraftActionInfo> All => Table.AsSpan(1);
}

public sealed record CraftRuleOptions
{
    public static readonly CraftRuleOptions Default = new();

    public bool SinglePrecisionQuality { get; init; } = true;
    public bool ExpertGoodReturnsToNormal { get; init; }
    public bool LooseAdvancedTouchCombo { get; init; }
    public bool FreeActionsBreakCombo { get; init; } = true;
    public bool PrimedExtendsSteadyHand { get; init; } = true;
    public bool MiracleChangesConditionAtOnce { get; init; } = true;
    public bool FreeActionsClearExpedience { get; init; }
}

[StructLayout(LayoutKind.Auto)]
public record struct CraftState
{
    public int            Progress;
    public int            Quality;
    public short          Durability;
    public short          CP;
    public short          Step;
    public CraftCondition Condition;
    public CraftCombo     Combo;

    public byte InnerQuiet;
    public byte WasteNot;
    public byte Manipulation;
    public byte GreatStrides;
    public byte Innovation;
    public byte Veneration;
    public byte MuscleMemory;
    public byte FinalAppraisal;
    public byte SteadyHand;
    public byte Expedience;

    public bool TrainedPerfectionReady;
    public bool TrainedPerfectionActive;
    public bool HeartAndSoulReady;
    public bool HeartAndSoulActive;
    public byte QuickInnovationLeft;
    public byte CarefulObservationLeft;
    public byte MaterialMiracleLeft;
    public byte SteadyHandLeft;
    public int  MaterialMiracleMs;
}

public sealed record RecipeLevelInfo
(
    int ID,
    int Level,
    int Stars,
    int Difficulty,
    int Quality,
    int ProgressDiv,
    int QualityDiv,
    int ProgressMod,
    int QualityMod,
    int Durability,
    int Conditions
);

public readonly record struct RecipeIngredientInfo
(
    uint ItemID,
    int  Amount,
    int  ItemLevel,
    bool CanBeHQ
);

public sealed record RecipeMetadata
{
    public required int                    ID                      { get; init; }
    public required uint                   ItemID                  { get; init; }
    public required int                    Job                     { get; init; }
    public required int                    RecipeLevel             { get; init; }
    public required int                    MaxAdjustLevel          { get; init; }
    public required int                    DifficultyFactor        { get; init; }
    public required int                    QualityFactor           { get; init; }
    public required int                    DurabilityFactor        { get; init; }
    public required int                    MaterialFactor          { get; init; }
    public required int                    RequiredQuality         { get; init; }
    public required int                    RequiredCraftsmanship   { get; init; }
    public required int                    RequiredControl         { get; init; }
    public required int                    QuickSynthCraftsmanship { get; init; }
    public required int                    QuickSynthControl       { get; init; }
    public required bool                   CanQuickSynth           { get; init; }
    public required bool                   CanHQ                   { get; init; }
    public required bool                   ExpertFlag              { get; init; }
    public required bool                   SpecialistOnly          { get; init; }
    public required bool                   Collectable             { get; init; }
    public required bool                   TiersArePercent         { get; init; }
    public required (int Low, int Mid, int High) Tiers             { get; init; }
    public required (int Mid, int Low)     TierWorth               { get; init; }
    public required int                    Mission                 { get; init; }
    public required int                    MissionAction           { get; init; }
    public required int                    MissionCharges          { get; init; }
    public required uint                   RequiredItem            { get; init; }
    public required uint                   RequiredStatus          { get; init; }
    public required int                    AmountResult            { get; init; }
    public required RecipeIngredientInfo[] Ingredients             { get; init; }

    public bool ScoredByQuality => Collectable && TiersArePercent && RequiredQuality == 0;
}

public sealed record MissionMetadata
(
    int                          ID,
    int                          Charges,
    int                          Gold,
    (int RecipeID, int Need)[]   Crafts
);

public readonly record struct MissionProgress(int ID, int Score);

public sealed class CraftSpec
{
    private const int CONDITION_COUNT = 11;
    private static readonly double[][] FixedOdds = BuildFixedOdds();

    private readonly double[][] afterOdds = new double[CONDITION_COUNT][];

    public required int MaxProgress { get; init; }
    public required int MaxQuality { get; init; }
    public required int MaxDurability { get; init; }
    public required int MaxCP { get; init; }
    public required int BaseProgress { get; init; }
    public required int BaseQuality { get; init; }
    public required int Level { get; init; }

    public int MinimumQuality { get; init; }
    public (int Low, int Mid, int High) Tiers { get; init; }
    public int InitialQuality { get; init; }
    public bool Expert { get; init; }
    public bool Specialist { get; init; }
    public bool ManipulationUnlocked { get; init; } = true;
    public bool TrainedEyeAllowed { get; init; }
    public float GoodMultiplier { get; init; } = 1.5f;
    public int MaterialMiracleCharges { get; init; }
    public int SteadyHandCharges { get; init; }
    public CraftRuleOptions Rules { get; init; } = CraftRuleOptions.Default;
    public (CraftSpec Goal, float Gain)[]? Ladder { get; init; }
    public required bool GoodReturnsToNormal { get; init; }

    public int LowestQuality => Ladder is [var first, ..] ? first.Goal.MinimumQuality : MinimumQuality;

    public double[] MiracleOdds { get; } = Uniform(
        CraftCondition.Good,
        CraftCondition.Centered,
        CraftCondition.Sturdy,
        CraftCondition.Pliant,
        CraftCondition.Malleable,
        CraftCondition.Primed);

    public required double[] ConditionOdds
    {
        get => afterOdds[0];
        init
        {
            if (value.Length != CONDITION_COUNT || value.Any(static p => p < 0) || Math.Abs(value.Sum() - 1.0) > 1e-6)
                throw new ArgumentException("Condition odds must have 11 non-negative entries summing to 1.");

            Array.Fill(afterOdds, value);
            afterOdds[(int)CraftCondition.Excellent] = FixedOdds[(int)CraftCondition.Poor];
            afterOdds[(int)CraftCondition.Poor]      = FixedOdds[(int)CraftCondition.Normal];
            afterOdds[(int)CraftCondition.GoodOmen]  = FixedOdds[(int)CraftCondition.Good];
            afterOdds[(int)CraftCondition.Robust]    = FixedOdds[(int)CraftCondition.Sturdy];
        }
    }

    public CraftSpec With
    (
        double[]?                       odds          = null,
        CraftRuleOptions?               rules         = null,
        int?                            goal          = null,
        int?                            maxProgress   = null,
        int?                            maxQuality    = null,
        int?                            maxDurability = null,
        int?                            miracles      = null,
        int?                            steadyHands   = null,
        (CraftSpec Goal, float Gain)[]? ladder        = null
    ) => new()
    {
        MaxProgress            = maxProgress ?? MaxProgress,
        MaxQuality             = maxQuality ?? MaxQuality,
        MaxDurability          = maxDurability ?? MaxDurability,
        MaxCP                  = MaxCP,
        BaseProgress           = BaseProgress,
        BaseQuality            = BaseQuality,
        Level                  = Level,
        MinimumQuality         = goal ?? MinimumQuality,
        Tiers                  = Tiers,
        InitialQuality         = InitialQuality,
        Expert                 = Expert,
        Specialist             = Specialist,
        ManipulationUnlocked   = ManipulationUnlocked,
        TrainedEyeAllowed      = TrainedEyeAllowed,
        GoodMultiplier         = GoodMultiplier,
        MaterialMiracleCharges = miracles ?? MaterialMiracleCharges,
        SteadyHandCharges      = steadyHands ?? SteadyHandCharges,
        Rules                  = rules ?? Rules,
        Ladder                 = ladder,
        GoodReturnsToNormal    = !Expert || (rules ?? Rules).ExpertGoodReturnsToNormal,
        ConditionOdds          = odds ?? ConditionOdds
    };

    public ReadOnlySpan<double> OddsAfter(CraftCondition condition) =>
        condition == CraftCondition.Good && GoodReturnsToNormal ? FixedOdds[0] : afterOdds[(int)condition];

    public ReadOnlySpan<double> Certain(CraftCondition condition) => FixedOdds[(int)condition];

    public int GoalQualityFor(RecipeMetadata recipe) =>
        recipe.RequiredQuality > 0
            ? recipe.RequiredQuality
            : recipe.ScoredByQuality
                ? MaxQuality / 10 * 10
                : recipe.Collectable
                    ? Math.Max(Tiers.High, Math.Max(Tiers.Mid, Tiers.Low))
                    : recipe.CanHQ
                        ? MaxQuality
                        : 0;

    public int MissionScore(int quality)
    {
        var tier = TierOf(quality);
        if (tier < 3)
            return tier switch { 2 => 300, 1 => 100, _ => 0 };

        int Percent(int q) => (int)((long)(q / 10) * 100 / Math.Max(1, MaxQuality / 10));
        var low = Percent(Tiers.High + 9);
        var now = Percent(Math.Min(quality, MaxQuality));
        return now >= 100 ? 1000 : 700 + 300 * Math.Max(0, now - low) / Math.Max(1, 100 - low);
    }

    public int TierOf(int quality) =>
        Tiers.High > 0 && quality >= Tiers.High
            ? 3
            : Tiers.Mid > 0 && quality >= Tiers.Mid
                ? 2
                : Tiers.Low > 0 && quality >= Tiers.Low
                    ? 1
                    : 0;

    private static double[][] BuildFixedOdds()
    {
        var result = new double[CONDITION_COUNT][];
        for (var i = 0; i < CONDITION_COUNT; i++)
        {
            var row = new double[CONDITION_COUNT];
            row[i]    = 1.0;
            result[i] = row;
        }

        return result;
    }

    private static double[] Uniform(params CraftCondition[] conditions)
    {
        var result = new double[CONDITION_COUNT];
        var weight = 1.0 / conditions.Length;
        for (var i = 0; i < conditions.Length; i++)
            result[(int)conditions[i]] = weight;
        return result;
    }
}

public sealed record CraftSolveRequest
{
    public int       Recipe         { get; init; }
    public int       Craftsmanship  { get; init; }
    public int       Control        { get; init; }
    public int       CP             { get; init; }
    public int       Level          { get; init; } = 100;
    public bool      Specialist     { get; init; }
    public bool      Manipulation   { get; init; } = true;
    public bool      EnhancedGood   { get; init; }
    public CraftGoal Goal           { get; init; }
    public int       Quality        { get; init; }
    public int       InitialQuality { get; init; }
    public int       Depth          { get; init; }
}

public readonly record struct CraftOption(CraftSkill Skill, float Chance, float Seconds);

public sealed record CraftAdvice
(
    CraftSkill                   Skill,
    uint                         ActionID,
    int                          GoalQuality,
    float                        Chance,
    float                        Seconds,
    IReadOnlyList<CraftOption>   Options
)
{
    public bool IsValid => Skill != CraftSkill.None && ActionID != 0;
}

public readonly record struct CraftSighting
(
    CraftSolveRequest                     Who,
    CraftState                            State,
    (int Progress, int Quality, int Durability) Max,
    bool                                  Busy,
    int                                   Delineations,
    bool                                  MayUseDelineations,
    int?                                  MissionCharges,
    long                                  TimeMs,
    MissionProgress?                      Mission = null
);
