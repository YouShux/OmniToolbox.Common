using System.Runtime.CompilerServices;

namespace OmniToolbox.Game.Crafting.SirenCraft;

public readonly record struct CraftChoice(CraftSkill Skill, CraftEstimate Estimate)
{
    public float Value => Estimate.Value;
    public float Seconds => Estimate.Seconds;
}

public sealed class CraftPlanner
{
    public const CraftCondition CERTAINLY_NORMAL = CraftCondition.Excellent;
    public const float          USUAL_TIME_PRICE = 0.0004f;

    [InlineArray(40)]
    public struct ActionBuffer
    {
        private CraftSkill first;
    }

    [ThreadStatic]
    private static (CraftValueNet Net, CraftSpec Spec, float[] Start)[]? recentStarts;

    [ThreadStatic]
    private static int oldestSlot;

    private readonly float   gambleCost;
    private readonly float[] discount;

    public CraftPlanner(CraftValueNet net)
    {
        Net        = net;
        gambleCost = net.GambleCost;
        var values = Enum.GetValues<CraftSkill>();
        Array.Sort(values);
        discount = new float[values.Length];
        for (var i = 0; i < values.Length; i++)
            discount[i] = MathF.Pow(net.TimeFactor, CraftActionInfo.Of(values[i]).Seconds / CraftValueNet.TIME_STEP);
    }

    public CraftValueNet Net { get; }

    public float TimePrice { get; init; } = USUAL_TIME_PRICE;

    public int InnerWidth { get; init; } = 2;

    private CraftEstimate Finish =>
        new(discount[(int)CraftSkill.BasicSynthesis], CraftActionInfo.Of(CraftSkill.BasicSynthesis).Seconds);

    private float Price(CraftSkill skill, float probability) =>
        discount[(int)skill] * (1f - (gambleCost * (1f - probability)));

    private float Score(CraftEstimate estimate) =>
        estimate.Value - (TimePrice * estimate.Seconds);

    private float[] GetStart(CraftSpec spec)
    {
        var cache = recentStarts ??= new (CraftValueNet, CraftSpec, float[])[16];
        foreach (ref var entry in cache.AsSpan())
        {
            if (ReferenceEquals(entry.Spec, spec) && ReferenceEquals(entry.Net, Net))
                return entry.Start;
        }

        ref var slot = ref cache[oldestSlot++ % cache.Length];
        slot = (Net, spec, Net.Prepare(spec));
        return slot.Start;
    }

    public CraftEstimate Value(CraftSpec spec, in CraftState after)
    {
        if (spec.Ladder is { } ladder)
        {
            var sum = default(CraftEstimate);
            for (var i = 0; i < ladder.Length; i++)
            {
                var gain = ladder[i].Gain;
                while (i + 1 < ladder.Length && ladder[i + 1].Goal.MinimumQuality <= after.Quality)
                    gain += ladder[++i].Gain;
                sum += gain * Value(ladder[i].Goal, after);
            }

            return sum;
        }

        if (after.Progress >= spec.MaxProgress)
            return new(after.Quality >= spec.MinimumQuality ? 1f : 0f, 0f);
        if (after.Durability <= 0)
            return default;
        if (after.Quality >= spec.MinimumQuality && (spec.MaxProgress - after.Progress) * 100L <= spec.BaseProgress * 100L)
            return Finish;

        Span<int> index = stackalloc int[CraftEncoder.MAX_ACTIVE];
        Span<float> weight = stackalloc float[CraftEncoder.MAX_ACTIVE];
        var n = CraftEncoder.Encode(spec, after, index, weight);
        return Net.Evaluate(GetStart(spec), index[..n], weight[..n]);
    }

    public static CraftState After(CraftSpec spec, in CraftState state, CraftSkill skill, bool success)
    {
        var nextCondition = state.Condition switch
        {
            CraftCondition.Robust => CraftCondition.Sturdy,
            CraftCondition.GoodOmen => CraftCondition.Good,
            CraftCondition.Excellent => CraftCondition.Poor,
            CraftCondition.Poor => CERTAINLY_NORMAL,
            CraftCondition.Good when spec.GoodReturnsToNormal => CERTAINLY_NORMAL,
            _ => CraftCondition.Normal
        };
        var after = CraftSimulator.Apply(spec, state, skill, success, nextCondition);
        if (after.MaterialMiracleMs > 0)
            after.Condition = CraftCondition.Normal;
        return after;
    }

    public static ReadOnlySpan<double> NextOdds(CraftSpec spec, in CraftState after) =>
        after.MaterialMiracleMs > 0
            ? spec.MiracleOdds
            : after.Condition == CraftCondition.Normal
                ? spec.ConditionOdds
                : spec.Certain(after.Condition == CERTAINLY_NORMAL ? CraftCondition.Normal : after.Condition);

    public static bool KeepsCondition(CraftSpec spec, CraftSkill skill) =>
        !CraftSimulator.ChangesCondition(spec, skill);

    private CraftEstimate Combine(CraftSkill skill, float probability, CraftEstimate success, CraftEstimate failure)
    {
        var estimate = probability < 1f ? (probability * success) + ((1f - probability) * failure) : success;
        return new(estimate.Value * Price(skill, probability), estimate.Seconds + CraftActionInfo.Of(skill).Seconds);
    }

    public CraftEstimate ValueOf(CraftSpec spec, in CraftState state, CraftSkill skill)
    {
        if (KeepsCondition(spec, skill))
            return Combine(skill, 1f, Best(spec, CraftSimulator.Apply(spec, state, skill, true, state.Condition), skill).Estimate, default);

        var p = (float)CraftSimulator.SuccessRate(state, skill);
        return Combine(skill, p, Value(spec, After(spec, state, skill, true)), p < 1f ? Value(spec, After(spec, state, skill, false)) : default);
    }

    public CraftChoice Best(CraftSpec spec, in CraftState state, CraftSkill previous = CraftSkill.None)
    {
        if (CraftSimulator.IsFinished(spec, state))
            return new(CraftSkill.None, Value(spec, state));

        var actions = new ActionBuffer();
        var count = Candidates(spec, state, ref actions, previous);
        var best = default(CraftChoice);
        var bestScore = float.NegativeInfinity;
        for (var i = 0; i < count; i++)
        {
            var estimate = ValueOf(spec, state, actions[i]);
            var score = Score(estimate);
            if (score > bestScore)
            {
                best      = new(actions[i], estimate);
                bestScore = score;
            }
        }

        return best;
    }

    public CraftChoice Search
    (
        CraftSpec                 spec,
        in CraftState             state,
        int                       depth,
        int                       width    = 6,
        CraftSkill                previous = CraftSkill.None,
        ICollection<CraftChoice>? seen     = null
    )
    {
        if (depth <= 1 || CraftSimulator.IsFinished(spec, state))
            return Best(spec, state, previous);

        var actions = new ActionBuffer();
        var count = Candidates(spec, state, ref actions, previous);
        if (count == 0)
            return default;
        if (count == 1 && !KeepsCondition(spec, actions[0]))
            return new(actions[0], ValueOf(spec, state, actions[0]));

        Span<float> rough = stackalloc float[count];
        for (var i = 0; i < count; i++)
            rough[i] = -Score(ValueOf(spec, state, actions[i]));

        Span<CraftSkill> order = actions;
        rough.Sort(order[..count]);

        var best = default(CraftChoice);
        var bestScore = float.NegativeInfinity;
        var limit = Math.Min(count, width);
        for (var i = 0; i < limit; i++)
        {
            if (i > 0 && -rough[i] < bestScore * 0.8f)
                break;

            var skill = order[i];
            CraftEstimate estimate;
            if (KeepsCondition(spec, skill))
            {
                estimate = Combine(
                    skill,
                    1f,
                    Search(spec, CraftSimulator.Apply(spec, state, skill, true, state.Condition), depth, width, skill).Estimate,
                    default);
            }
            else
            {
                var p = (float)CraftSimulator.SuccessRate(state, skill);
                estimate = Combine(
                    skill,
                    p,
                    Expect(spec, After(spec, state, skill, true), depth - 1, width),
                    p < 1f ? Expect(spec, After(spec, state, skill, false), depth - 1, width) : default);
            }

            seen?.Add(new(skill, estimate));
            var score = Score(estimate);
            if (score > bestScore)
            {
                best      = new(skill, estimate);
                bestScore = score;
            }
        }

        return best;
    }

    private CraftEstimate Expect(CraftSpec spec, in CraftState after, int depth, int width) =>
        CraftSimulator.IsFinished(spec, after) ? Value(spec, after) : Average(spec, after, depth, Math.Min(width, InnerWidth));

    private CraftEstimate Average(CraftSpec spec, in CraftState after, int depth, int width)
    {
        var state = after;
        var odds = NextOdds(spec, after);
        var sum = default(CraftEstimate);
        for (var c = 0; c < odds.Length; c++)
        {
            if (odds[c] <= 0)
                continue;
            state.Condition = (CraftCondition)c;
            sum += (float)odds[c] * Search(spec, state, depth, width).Estimate;
        }

        return sum;
    }

    public static int Candidates(CraftSpec spec, in CraftState state, ref ActionBuffer list, CraftSkill previous = CraftSkill.None)
    {
        var st = state;
        var n = 0;
        var cp = st.CP;
        var pliant = st.Condition == CraftCondition.Pliant;
        var proc = st.Condition is CraftCondition.Good or CraftCondition.Excellent || st.HeartAndSoulActive;
        var wantQuality = st.Quality < spec.MinimumQuality;
        var mayFinish = st.Quality >= spec.LowestQuality;
        var left = spec.MaxProgress - st.Progress;
        var missing = spec.MaxDurability - st.Durability;

        void Add(CraftSkill skill, ref ActionBuffer buffer)
        {
            ref readonly var info = ref CraftActionInfo.Of(skill);
            int cost = skill is CraftSkill.StandardTouch or CraftSkill.AdvancedTouch
                ? CraftSimulator.CPCost(st, skill)
                : pliant
                    ? (info.CP + 1) / 2
                    : info.CP;
            if (spec.Level >= info.Level && cp >= cost)
                buffer[n++] = skill;
        }

        if (previous == CraftSkill.HeartAndSoul)
        {
            Add(CraftSkill.IntensiveSynthesis, ref list);
            if (wantQuality) Add(CraftSkill.PreciseTouch, ref list);
            Add(CraftSkill.TricksOfTheTrade, ref list);
            if (st.QuickInnovationLeft > 0 && st.Innovation == 0 && wantQuality) Add(CraftSkill.QuickInnovation, ref list);
            return n;
        }

        if (st.MaterialMiracleLeft > 0 && st.MaterialMiracleMs <= 0)
            Add(CraftSkill.MaterialMiracle, ref list);

        if (st.Step == 1)
        {
            var before = n;
            if (!wantQuality || CraftSimulator.ProgressGain(spec, st, CraftSkill.MuscleMemory) < left)
                Add(CraftSkill.MuscleMemory, ref list);
            if (wantQuality && spec.TrainedEyeAllowed)
                Add(CraftSkill.TrainedEye, ref list);
            if (wantQuality)
                Add(CraftSkill.Reflect, ref list);
            if (n > before && spec.Expert)
            {
                if (st.QuickInnovationLeft > 0 && st.Innovation == 0 && wantQuality)
                    Add(CraftSkill.QuickInnovation, ref list);
                return n;
            }
        }

        if (previous != CraftSkill.QuickInnovation)
        {
            bool Overshoots(CraftSkill skill) => CraftSimulator.ProgressGain(spec, st, skill) >= left;

            if (previous == CraftSkill.FinalAppraisal)
            {
                void Finisher(CraftSkill skill, ref ActionBuffer buffer)
                {
                    if (Overshoots(skill)) Add(skill, ref buffer);
                }

                Finisher(CraftSkill.CarefulSynthesis, ref list);
                Finisher(CraftSkill.RapidSynthesis, ref list);
                Finisher(CraftSkill.Groundwork, ref list);
                Finisher(CraftSkill.DelicateSynthesis, ref list);
                if (st.WasteNot == 0) Finisher(CraftSkill.PrudentSynthesis, ref list);
                if (proc) Finisher(CraftSkill.IntensiveSynthesis, ref list);
                return n;
            }

            if (st.FinalAppraisal == 0 && wantQuality && left > 1 && Overshoots(CraftSkill.RapidSynthesis))
                Add(CraftSkill.FinalAppraisal, ref list);

            void Synthesis(CraftSkill skill, ref ActionBuffer buffer)
            {
                if (mayFinish || (st.FinalAppraisal > 0 && left > 1) || !Overshoots(skill))
                    Add(skill, ref buffer);
            }

            if (mayFinish || cp < 7 || spec.Level < CraftActionInfo.Of(CraftSkill.CarefulSynthesis).Level)
                Add(CraftSkill.BasicSynthesis, ref list);
            else if (Overshoots(CraftSkill.CarefulSynthesis) && !Overshoots(CraftSkill.BasicSynthesis))
                Add(CraftSkill.BasicSynthesis, ref list);

            Synthesis(CraftSkill.CarefulSynthesis, ref list);
            Synthesis(CraftSkill.RapidSynthesis, ref list);
            Synthesis(CraftSkill.Groundwork, ref list);
            if (st.WasteNot == 0) Synthesis(CraftSkill.PrudentSynthesis, ref list);
            if (proc) Synthesis(CraftSkill.IntensiveSynthesis, ref list);
            if (st.Veneration <= 1 && left * 100L > spec.BaseProgress * 180L) Add(CraftSkill.Veneration, ref list);
        }

        if (wantQuality)
        {
            Add(CraftSkill.DelicateSynthesis, ref list);
            Add(CraftSkill.BasicTouch, ref list);
            if (st.Combo == CraftCombo.BasicTouch)
            {
                Add(CraftSkill.StandardTouch, ref list);
                Add(CraftSkill.RefinedTouch, ref list);
            }

            Add(CraftSkill.AdvancedTouch, ref list);
            Add(st.Expedience > 0 ? CraftSkill.DaringTouch : CraftSkill.HastyTouch, ref list);
            Add(CraftSkill.PreparatoryTouch, ref list);
            if (proc) Add(CraftSkill.PreciseTouch, ref list);
            if (st.WasteNot == 0) Add(CraftSkill.PrudentTouch, ref list);
            if (st.InnerQuiet == CraftSimulator.MAX_INNER_QUIET) Add(CraftSkill.TrainedFinesse, ref list);
            if (st.InnerQuiet >= 3) Add(CraftSkill.ByregotsBlessing, ref list);
            if (st.GreatStrides <= 1) Add(CraftSkill.GreatStrides, ref list);
            if (previous == CraftSkill.QuickInnovation) return n;
            if (st.Innovation <= 1) Add(CraftSkill.Innovation, ref list);
            if (st.QuickInnovationLeft > 0 && st.Innovation == 0) Add(CraftSkill.QuickInnovation, ref list);
        }

        if (st.WasteNot <= 1)
        {
            Add(CraftSkill.WasteNot, ref list);
            Add(CraftSkill.WasteNot2, ref list);
        }

        if (st.Manipulation <= 3 && spec.ManipulationUnlocked) Add(CraftSkill.Manipulation, ref list);
        if (missing >= 20) Add(CraftSkill.MastersMend, ref list);
        if (missing >= 35) Add(CraftSkill.ImmaculateMend, ref list);
        Add(CraftSkill.Observe, ref list);
        if (proc) Add(CraftSkill.TricksOfTheTrade, ref list);
        if (st.TrainedPerfectionReady) Add(CraftSkill.TrainedPerfection, ref list);
        if (st.SteadyHandLeft > 0 && st.SteadyHand == 0) Add(CraftSkill.SteadyHand, ref list);
        if (st.CarefulObservationLeft > 0) Add(CraftSkill.CarefulObservation, ref list);
        if (st.HeartAndSoulReady && !proc) Add(CraftSkill.HeartAndSoul, ref list);
        return n;
    }
}

public sealed class CraftAdvisor
{
    private const float MID_WORTH    = 0.35f;
    private const float LOW_WORTH    = 0.15f;
    private const float FINISH_WORTH = 0.5f;
    private const float CONFIDENT    = 0.97f;
    private const float LADDER_BELOW = 0.8f;

    private static readonly int[] HQPercents      = [95, 90, 85, 80, 75, 70, 60, 45];
    private static readonly int[] MissionPercents = [95, 90, 85, 80, 75];

    private readonly CraftPlanner                  planner;
    private readonly (CraftSpec Spec, float Worth)[] goals;
    private readonly int                           depth;
    private readonly CraftSpec?                    allTiersSpec;
    private readonly float                         ladderBelow;

    public CraftAdvisor
    (
        CraftPlanner   planner,
        RecipeMetadata recipe,
        CraftSpec      spec,
        int            topQuality,
        int            depth       = 0,
        bool           topOnly     = false,
        float          ladderBelow = LADDER_BELOW
    )
    {
        this.planner     = planner;
        this.depth       = depth > 0 ? depth : 2;
        this.ladderBelow = ladderBelow;

        var candidates = new List<(int Quality, float Worth)> { (topQuality, 1f) };
        if (!topOnly)
        {
            if (recipe.ScoredByQuality)
            {
                candidates.AddRange(
                    MissionPercents
                        .Select(p => spec.MaxQuality * p / 1000 * 10)
                        .Where(q => q > spec.Tiers.High)
                        .Append(spec.Tiers.High)
                        .Append(spec.Tiers.Mid)
                        .Append(spec.Tiers.Low)
                        .Select(q => (q, spec.MissionScore(q) / 1000f)));
            }
            else if (recipe.RequiredQuality == 0 && recipe.Collectable)
            {
                candidates.Add((spec.Tiers.Mid, recipe.TierWorth.Mid > 0 ? recipe.TierWorth.Mid / 100f : MID_WORTH));
                candidates.Add((spec.Tiers.Low, recipe.TierWorth.Low > 0 ? recipe.TierWorth.Low / 100f : LOW_WORTH));
            }
            else if (recipe.RequiredQuality == 0 && recipe.CanHQ)
            {
                candidates.AddRange(
                    HQPercents
                        .Select(p => (int)Math.Ceiling(spec.MaxQuality * p / 100.0))
                        .Select(q => (q, FINISH_WORTH + ((1f - FINISH_WORTH) * CraftSimulator.HQPercent(q, spec.MaxQuality) / 100f))));
                candidates.Add((0, FINISH_WORTH));
            }
        }

        goals =
        [
            .. candidates
                .Where((g, i) => i == 0 || (g.Quality < topQuality && (g.Quality > 0 || !recipe.Collectable)))
                .Select(g => (spec.With(goal: g.Quality), g.Worth))
        ];

        if (goals.Length > 1 && ladderBelow > 0f)
        {
            var ascending = goals.OrderBy(static g => g.Spec.MinimumQuality).ToArray();
            var ladder = new (CraftSpec Goal, float Gain)[ascending.Length];
            for (var i = 0; i < ascending.Length; i++)
                ladder[i] = (ascending[i].Spec, ascending[i].Worth - (i == 0 ? 0f : ascending[i - 1].Worth));
            allTiersSpec = spec.With(goal: topQuality, ladder: ladder);
        }
    }

    public static int SpecialistUses(in CraftState state) =>
        state.CarefulObservationLeft + (state.HeartAndSoulReady ? 1 : 0) + state.QuickInnovationLeft;

    public float Worth(in CraftState state) =>
        allTiersSpec is not null ? planner.Best(allTiersSpec, state).Value : GoalFor(state).Worth;

    public CraftAdvice Advise(in CraftState state, Func<CraftSkill, uint> actionIDResolver, int options = 3, int delineations = int.MaxValue)
    {
        var st = Allot(state, Math.Max(0, delineations));
        var goal = Target(st);
        var seen = new List<CraftChoice>();
        var best = planner.Search(goal, st, depth, seen: seen);
        if (seen.Count == 0 && best.Skill != CraftSkill.None)
            seen.Add(best);

        IEnumerable<CraftChoice> top = seen
            .OrderByDescending(c => c.Skill == best.Skill)
            .ThenByDescending(static c => c.Value)
            .Take(options);

        if (goal.Ladder is not null && best.Skill != CraftSkill.None)
        {
            goal = GoalFor(st).Goal;
            top  = top.Select(c => new CraftChoice(c.Skill, planner.ValueOf(goal, st, c.Skill)));
        }

        var list = top.Select(c => new CraftOption(c.Skill, Chance(c.Estimate), c.Seconds)).ToArray();
        var actionID = best.Skill != CraftSkill.None ? actionIDResolver(best.Skill) : 0u;
        return list.Length == 0
            ? new(best.Skill, actionID, goal.MinimumQuality, 0f, 0f, list)
            : new(best.Skill, actionID, goal.MinimumQuality, list[0].Chance, list[0].Seconds, list);
    }

    private (CraftSpec Goal, float Worth) GoalFor(in CraftState state)
    {
        var bestGoal = goals[0].Spec;
        var bestWorth = 0f;
        foreach (var entry in goals)
        {
            var value = planner.Best(entry.Spec, state).Value * entry.Worth;
            if (value > bestWorth)
            {
                bestGoal  = entry.Spec;
                bestWorth = value;
            }

            if (bestWorth > CONFIDENT)
                break;
        }

        return (bestGoal, bestWorth);
    }

    private CraftSpec Target(in CraftState state)
    {
        if (goals.Length == 1)
            return goals[0].Spec;
        if (allTiersSpec is null)
            return GoalFor(state).Goal;

        return state.Quality < goals[0].Spec.MinimumQuality && Chance(planner.Best(goals[0].Spec, state).Estimate) < ladderBelow
            ? allTiersSpec
            : goals[0].Spec;
    }

    private CraftState Allot(in CraftState state, int delineations)
    {
        if (SpecialistUses(state) <= delineations)
            return state;

        var best = state;
        var bestValue = -1f;
        var maxSoul = state.HeartAndSoulReady ? 1 : 0;
        for (var soul = 0; soul <= maxSoul; soul++)
        {
            for (var quick = 0; quick <= state.QuickInnovationLeft; quick++)
            {
                var careful = Math.Min(state.CarefulObservationLeft, delineations - soul - quick);
                if (careful < 0)
                    continue;
                var candidate = state with
                {
                    HeartAndSoulReady      = soul > 0,
                    QuickInnovationLeft    = (byte)quick,
                    CarefulObservationLeft = (byte)careful
                };
                var value = Worth(candidate);
                if (value > bestValue)
                {
                    best      = candidate;
                    bestValue = value;
                }
            }
        }

        return best;
    }

    private float Chance(CraftEstimate estimate) =>
        Math.Clamp(estimate.Value / MathF.Pow(planner.Net.TimeFactor, estimate.Seconds / CraftValueNet.TIME_STEP), 0f, 1f);
}

public sealed record CraftMissionPlan(MissionMetadata Mission, int Number, int Total, int Reserved)
{
    private const double SAME_TOLERANCE = 0.003;

    public static CraftMissionPlan? TryBuild
    (
        SirenCraftEngine engine,
        CraftSolveRequest who,
        RecipeMetadata    recipe,
        CraftAdvisor      advisor,
        in CraftState     now,
        MissionProgress?  progress
    )
    {
        var missionID = progress is { ID: > 0 } p ? p.ID : recipe.Mission;
        if (missionID <= 0 || !engine.Data.TryGetMission(missionID, out var mission))
            return null;

        var ahead = ComputeAhead(engine.Data, mission, recipe.ID, progress?.Score ?? 0);
        if (ahead is null)
            return null;

        int charges = Math.Max(now.SteadyHandLeft, now.MaterialMiracleLeft);
        var reserved = 0;
        if (charges > 0 && ahead.Value.Later.Count > 0)
        {
            var rest = new double[charges + 1];
            foreach (var group in ahead.Value.Later.GroupBy(static id => id))
            {
                if (!engine.TryPrepare(who with { Recipe = group.Key }, out var prepared))
                    return null;

                var worth = ComputeWorths(prepared.Advisor, CraftSimulator.Initial(prepared.Spec), charges);
                foreach (var _ in group)
                {
                    var next = new double[charges + 1];
                    for (var n = 0; n <= charges; n++)
                    {
                        var best = double.NegativeInfinity;
                        for (var k = 0; k <= n; k++)
                            best = Math.Max(best, worth[k] + rest[n - k]);
                        next[n] = best;
                    }

                    rest = next;
                }
            }

            var mine = ComputeWorths(advisor, now, charges);
            var total = new double[charges + 1];
            var maxTotal = double.NegativeInfinity;
            for (var k = 0; k <= charges; k++)
            {
                total[k] = mine[k] + rest[charges - k];
                if (total[k] > maxTotal)
                    maxTotal = total[k];
            }

            var fair = (charges + ahead.Value.Later.Count) / (ahead.Value.Later.Count + 1);
            var bestUse = 0;
            var bestDist = int.MaxValue;
            for (var k = 0; k <= charges; k++)
            {
                if (total[k] < maxTotal - SAME_TOLERANCE)
                    continue;
                var dist = Math.Abs(k - fair);
                if (dist < bestDist)
                {
                    bestDist = dist;
                    bestUse  = k;
                }
            }

            reserved = charges - bestUse;
        }

        return new(mission, ahead.Value.Number, ahead.Value.Total, reserved);
    }

    public CraftState Own(in CraftState state) =>
        Cap(state, Math.Max(0, Math.Max(state.SteadyHandLeft, state.MaterialMiracleLeft) - Reserved));

    private static (int Number, int Total, List<int> Later)? ComputeAhead(LuminaCraftData data, MissionMetadata mission, int recipeID, int score)
    {
        var at = Array.FindIndex(mission.Crafts, c => c.RecipeID == recipeID);
        if (at < 0)
            return null;

        var last = Array.FindLastIndex(mission.Crafts, static c => c.Need > 0);
        if (last < 0)
            last = mission.Crafts.Length - 1;
        if (!data.TryGetRecipe(mission.Crafts[last].RecipeID, out var finalRecipe))
            return null;

        var full = finalRecipe.ScoredByQuality ? 1000 : 800;
        var total = mission.Crafts[last].Need > 0 ? mission.Crafts[last].Need : (mission.Gold + full - 1) / full;
        if (total <= 0)
            return null;

        var early = last > 0 ? Math.Max(0, (mission.Gold / total) - full) : 0;
        var set = full + early;
        var made = score <= early * total ? 0 : Math.Clamp((score - (at == last ? early : 0) + set - 1) / set, 0, total - 1);
        var finals = total - made - (at == last ? 1 : 0);
        var later = new List<int>(Math.Max(0, finals * (last + 1)));
        for (var i = 0; i < finals; i++)
            later.Add(mission.Crafts[last].RecipeID);
        for (var k = 0; k < last; k++)
        {
            var count = Math.Max(0, at != last && k <= at ? finals - 1 : finals);
            for (var i = 0; i < count; i++)
                later.Add(mission.Crafts[k].RecipeID);
        }

        return (made + 1, total, later);
    }

    private static double[] ComputeWorths(CraftAdvisor advisor, CraftState state, int charges)
    {
        var result = new double[charges + 1];
        for (var k = 0; k <= charges; k++)
            result[k] = Math.Log(Math.Max(0.001, advisor.Worth(Cap(state, k))));
        return result;
    }

    private static CraftState Cap(in CraftState state, int limit) => state with
    {
        SteadyHandLeft      = (byte)Math.Min(limit, (int)state.SteadyHandLeft),
        MaterialMiracleLeft = (byte)Math.Min(limit, (int)state.MaterialMiracleLeft)
    };
}
