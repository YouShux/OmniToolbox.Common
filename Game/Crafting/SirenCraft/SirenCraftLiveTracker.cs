using System.Collections.Concurrent;
using System.Threading.Tasks;

namespace OmniToolbox.Game.Crafting.SirenCraft;

public sealed class CraftLiveTracker(SirenCraftEngine engine, bool background = true)
{
    private const int SETTLE_MS       = 800;
    private const int STABLE_MS       = 100;
    private const int STABLE_AFTER_MS = 30;

    private CraftSighting                                           lastSighting;
    private long                                                    changedAt;
    private long                                                    busyFrom;
    private int                                                     busyMs;
    private long                                                    idleAt;
    private bool                                                    taken;
    private int                                                     sheetsAtBusy;
    private volatile ConcurrentDictionary<(CraftState, int), CraftAdvice> aheadCache = [];
    private CraftSolveRequest?                                      askedWho;
    private Task<CraftAdvice>?                                      thinkingTask;
    private CraftAdvisor?                                           advisor;
    private bool                                                    mayUseDelineations;
    private bool                                                    redoPending;
    private CraftSkill                                              suggestedSkill;
    private CraftObservedStep?                                      pendingStep;
    private bool                                                    pressedOn;
    private int                                                     lostCount;

    public int SearchDepth { get; init; } = 2;

    public RecipeMetadata? Recipe { get; private set; }
    public CraftSpec? Spec { get; private set; }
    public CraftSolveRequest? Who { get; private set; }
    public CraftState State { get; private set; }
    public CraftAdvice? Advice { get; private set; }
    public string? ErrorMessage { get; private set; }
    public CraftMissionPlan? MissionPlan { get; private set; }
    public int DelineationsNow { get; private set; }
    public int StepCount { get; private set; }
    public int UnexplainedSteps { get; private set; }
    public bool DataMismatch { get; private set; }
    public bool Waiting => busyFrom != 0 || busyMs > 0;
    public CraftOutcome LastOutcome { get; private set; } = CraftOutcome.InProgress;

    public void Reset() => End();

    public void Update(CraftSighting? seen)
    {
        if (seen is not { } now)
        {
            End();
            return;
        }

        if (Spec is not null && (now.Who.Recipe != Who!.Recipe || now.State.Step < State.Step))
            End();

        if (Spec is null)
        {
            if (now.Max.Progress <= 0)
                return;

            var pressed = now.Busy && !lastSighting.Busy;
            var same = now.State == lastSighting.State && now.Who == lastSighting.Who;
            if (!same)
                changedAt = now.TimeMs;
            lastSighting = now;

            var opening = now.State.Step == 1 && now.State.Progress == 0 &&
                          now.State.Condition == CraftCondition.Normal &&
                          now.State.CP == now.Who.CP &&
                          now.State.Durability == now.Max.Durability;
            var between = pressed && same && now.State.Step > 1 && now.State.Progress < now.Max.Progress;
            if (now.Busy && !opening && !between)
                return;

            Begin(now, between);
            if (Spec is not null && now.Busy)
                busyFrom = now.TimeMs;
            return;
        }

        var started = now.Busy && busyFrom == 0;
        if (started)
        {
            busyFrom     = now.TimeMs;
            sheetsAtBusy = DelineationsNow;
        }
        else if (!now.Busy && busyFrom != 0)
        {
            var took = (int)(now.TimeMs - busyFrom);
            if (!taken)
                busyMs = took;
            busyFrom = 0;
            idleAt   = now.TimeMs;
            taken    = false;
        }

        var redo = ((now.Delineations != DelineationsNow || now.MayUseDelineations != mayUseDelineations) || redoPending) &&
                   CraftAdvisor.SpecialistUses(State) > 0;
        redoPending        = redo && busyFrom != 0 && !taken;
        redo               &= !redoPending;
        DelineationsNow    = now.Delineations;
        mayUseDelineations = now.MayUseDelineations;

        if (CraftTracker.Visible(now.State) != CraftTracker.Visible(lastSighting.State))
            changedAt = now.TimeMs;
        lastSighting = now;

        if (CraftSimulator.IsFinished(Spec, State))
        {
            LastOutcome = CraftSimulator.Outcome(Spec, State);
            return;
        }

        var visible = CraftTracker.Visible(now.State);
        if (visible == CraftTracker.Visible(State))
        {
            pendingStep = null;
            pressedOn   = false;
            lostCount   = 0;
            State       = State with { MaterialMiracleMs = now.State.MaterialMiracleMs };

            if (busyMs > 0 && (started || now.TimeMs - idleAt >= (DelineationsNow < sheetsAtBusy || suggestedSkill == CraftSkill.CarefulObservation ? SETTLE_MS / 3 : SETTLE_MS)))
            {
                if (CraftSimulator.Check(Spec, State, CraftSkill.CarefulObservation) == CraftActionError.None)
                {
                    var after = CraftSimulator.Apply(Spec, State, CraftSkill.CarefulObservation, true, State.Condition);
                    RecordStep(after);
                    State = after;
                    Think();
                    if (started)
                        Foresee();
                    return;
                }

                busyMs = 0;
            }

            if (!now.Busy && busyMs == 0 && now.MissionCharges is { } charges &&
                (State.SteadyHandLeft > charges || State.MaterialMiracleLeft > charges))
            {
                State = State with
                {
                    SteadyHandLeft      = (byte)Math.Min(State.SteadyHandLeft, charges),
                    MaterialMiracleLeft = (byte)Math.Min(State.MaterialMiracleLeft, charges)
                };
                redo = true;
            }

            if (askedWho is not null && !redo)
                Collect();
            else
                Think();

            if (started)
                Foresee();
            return;
        }

        if (State.MaterialMiracleMs > 0 && now.State.MaterialMiracleMs == 0 &&
            busyMs == 0 && (busyFrom == 0 || taken) &&
            visible == CraftTracker.Visible(State with { MaterialMiracleMs = 0 }))
        {
            State = State with { MaterialMiracleMs = 0 };
            Think();
            return;
        }

        if (busyMs == 0 && (busyFrom == 0 || taken) && StepCount > 0 &&
            visible == CraftTracker.Visible(State with { Condition = now.State.Condition }))
        {
            State = State with { Condition = now.State.Condition };
            Think();
            return;
        }

        if (askedWho is not null || Advice is not null)
        {
            askedWho     = null;
            thinkingTask = null;
            Advice       = null;
        }

        var found = CraftTracker.Advance(Spec, State, now.State, suggestedSkill);
        if (found.Skill != CraftSkill.None && (found.Skill != CraftSkill.CarefulObservation || !now.Busy))
        {
            pendingStep = found;
        }
        else if (found.Skill == CraftSkill.None && pendingStep is { } earlier && (pressedOn || now.State.CP < earlier.State.CP))
        {
            RecordStep(earlier.State);
            State = earlier.State;
            if (CraftSimulator.IsFinished(Spec, State))
            {
                LastOutcome = CraftSimulator.Outcome(Spec, State);
                return;
            }

            Think();
            Update(seen);
            return;
        }

        if (started)
        {
            pressedOn = pendingStep is not null;
            lostCount++;
        }

        if (found.Skill == CraftSkill.None && !(started && lostCount > 1) && (now.Busy || now.TimeMs - changedAt < SETTLE_MS))
            return;

        if (found.Skill != CraftSkill.None && !CraftSimulator.IsFinished(Spec, found.State) && !IsSettled(found, now))
            return;

        if (found.Skill == CraftSkill.None)
            UnexplainedSteps++;

        RecordStep(found.State);
        State = found.State;
        if (CraftSimulator.IsFinished(Spec, State))
        {
            LastOutcome = CraftSimulator.Outcome(Spec, State);
            return;
        }

        Think();
    }

    private bool IsSettled(CraftObservedStep found, in CraftSighting now)
    {
        var wait = now.TimeMs - changedAt;
        if (found.Skill == CraftSkill.CarefulObservation)
            return !now.Busy && wait >= STABLE_MS;
        if (!CraftSimulator.ChangesCondition(Spec!, found.Skill))
            return true;

        var p = CraftSimulator.NextConditionOdds(Spec!, State, found.Skill)[(int)now.State.Condition];
        return p >= 1.0 || (p > 0.0
            ? now.State.Condition != State.Condition || wait >= (now.Busy ? STABLE_MS : STABLE_AFTER_MS)
            : !now.Busy && wait >= SETTLE_MS);
    }

    private void RecordStep(in CraftState after)
    {
        pendingStep = null;
        pressedOn   = false;
        lostCount   = 0;
        StepCount++;
        if (CraftSimulator.IsFinished(Spec!, after))
            LastOutcome = CraftSimulator.Outcome(Spec!, after);
        if (busyMs == 0 && busyFrom != 0)
            taken = true;
        busyMs = 0;
    }

    private void Begin(CraftSighting now, bool settled)
    {
        pendingStep        = null;
        pressedOn          = false;
        lostCount          = 0;
        busyFrom           = 0;
        busyMs             = 0;
        taken              = false;
        redoPending        = false;
        DataMismatch       = false;
        aheadCache         = [];
        idleAt             = 0;
        DelineationsNow    = now.Delineations;
        mayUseDelineations = now.MayUseDelineations;
        StepCount          = 0;
        UnexplainedSteps   = 0;
        ErrorMessage       = null;
        Who                = now.Who;
        MissionPlan        = null;
        LastOutcome        = CraftOutcome.InProgress;

        if (!engine.TryPrepare(now.Who with { Depth = SearchDepth }, out var prepared, out var error))
        {
            ErrorMessage = error;
            Recipe       = null;
            advisor      = null;
            Spec         = null;
            return;
        }

        Recipe  = prepared.Recipe;
        Spec    = prepared.Spec;
        advisor = prepared.Advisor;

        if (now.Max != (Spec.MaxProgress, Spec.MaxQuality, Spec.MaxDurability))
        {
            DataMismatch = true;
            Spec         = Spec.With(maxProgress: now.Max.Progress, maxQuality: now.Max.Quality, maxDurability: now.Max.Durability);
            advisor      = engine.CreateAdvisor(now.Who with { Depth = SearchDepth }, Recipe, Spec);
        }

        var initial = CraftSimulator.Initial(Spec);
        if (now.MissionCharges is { } charges)
        {
            initial = initial with
            {
                MaterialMiracleLeft = (byte)Math.Min(charges, initial.MaterialMiracleLeft),
                SteadyHandLeft      = (byte)Math.Min(charges, initial.SteadyHandLeft)
            };
        }

        var fromStart = CraftTracker.Visible(now.State) == CraftTracker.Visible(initial with { Quality = now.State.Quality });
        if (!fromStart && !settled && now.TimeMs - changedAt < SETTLE_MS)
        {
            Recipe  = null;
            Spec    = null;
            Who     = null;
            advisor = null;
            return;
        }

        var knownMission = now.MissionCharges is not null;
        State = fromStart
            ? initial with { Quality = now.State.Quality }
            : now.State with
            {
                MaterialMiracleLeft = knownMission ? initial.MaterialMiracleLeft : (byte)0,
                SteadyHandLeft      = knownMission ? initial.SteadyHandLeft : (byte)0
            };

        MissionPlan = Recipe.Mission == 0
            ? null
            : CraftMissionPlan.TryBuild(engine, Who, Recipe, advisor, State, now.Mission);

        Think();
    }

    private int EffectiveSheets => mayUseDelineations ? DelineationsNow : 0;

    private void Think()
    {
        if (advisor is null || Spec is null || CraftSimulator.IsFinished(Spec, State))
            return;

        var solver = BuildSolverDelegate();
        var state = State;
        var sheets = EffectiveSheets;
        askedWho = Who;
        if (aheadCache.TryGetValue(CacheKey(state, sheets), out var precomputed))
            thinkingTask = Task.FromResult(precomputed);
        else
            thinkingTask = background ? Task.Run(() => solver(state, sheets)) : Task.FromResult(solver(state, sheets));

        Collect();
    }

    private Func<CraftState, int, CraftAdvice> BuildSolverDelegate()
    {
        var recipe = Recipe!;
        var activeAdvisor = advisor!;
        var plan = MissionPlan;
        var data = engine.Data;
        return (state, sheets) =>
        {
            var effectiveState = plan?.Own(state) ?? state;
            return activeAdvisor.Advise(effectiveState, skill => data.GetActionID(skill, recipe.Job), delineations: sheets);
        };
    }

    private static (CraftState, int) CacheKey(in CraftState state, int sheets) =>
        (state with { MaterialMiracleMs = state.MaterialMiracleMs > 0 ? 1 : 0 }, Math.Min(sheets, CraftAdvisor.SpecialistUses(state)));

    // 技能动画播放期间在后台并行预判所有可能分支，动画结束时实现零延迟出招。
    private void Foresee()
    {
        if (advisor is null || Advice is not { IsValid: true } advice || Spec is null || CraftSimulator.IsFinished(Spec, State))
            return;

        var skill = advice.Skill;
        var state = State;
        var spec = Spec;
        var sheets = EffectiveSheets;
        var nextCache = new ConcurrentDictionary<(CraftState, int), CraftAdvice>();
        var solver = BuildSolverDelegate();
        aheadCache = nextCache;

        if (CraftSimulator.Check(spec, state, skill) != CraftActionError.None)
            return;

        if (skill is CraftSkill.CarefulObservation or CraftSkill.HeartAndSoul or CraftSkill.QuickInnovation)
            sheets--;

        var futures = new List<(double Probability, CraftState After)>(16);
        var successRate = CraftSimulator.SuccessRate(state, skill);
        double[] odds = CraftSimulator.ChangesCondition(spec, skill)
            ? [.. CraftSimulator.NextConditionOdds(spec, state, skill)]
            : [];

        for (var failed = 0; failed < 2; failed++)
        {
            var branchProb = failed == 0 ? successRate : 1.0 - successRate;
            if (branchProb <= 0)
                continue;
            if (odds.Length == 0)
            {
                futures.Add((branchProb, CraftSimulator.Apply(spec, state, skill, failed == 0, state.Condition)));
            }
            else
            {
                for (var c = 0; c < odds.Length; c++)
                {
                    if (odds[c] > 0)
                        futures.Add((branchProb * odds[c], CraftSimulator.Apply(spec, state, skill, failed == 0, (CraftCondition)c)));
                }
            }
        }

        void Work()
        {
            foreach (var (_, after) in futures.OrderByDescending(static f => f.Probability))
            {
                if (!ReferenceEquals(aheadCache, nextCache))
                    return;
                if (!CraftSimulator.IsFinished(spec, after))
                    nextCache[CacheKey(after, sheets)] = solver(after, sheets);
            }
        }

        if (background)
            Task.Run(Work);
        else
            Work();
    }

    private void Collect()
    {
        if (thinkingTask is not { IsCompleted: true } done)
            return;

        thinkingTask = null;
        if (done.IsFaulted)
        {
            ErrorMessage = done.Exception?.InnerException?.Message ?? "solve_failed";
            Advice       = null;
            return;
        }

        suggestedSkill = done.Result.Skill;
        Advice         = done.Result;
    }

    private void End()
    {
        if (Spec is null)
            return;

        if (LastOutcome == CraftOutcome.InProgress)
            LastOutcome = CraftSimulator.Outcome(Spec, State);

        askedWho       = null;
        thinkingTask   = null;
        suggestedSkill = CraftSkill.None;
        aheadCache     = [];
        Advice         = null;
        Recipe         = null;
        Spec           = null;
        Who            = null;
        advisor        = null;
        MissionPlan    = null;
    }
}

public sealed class CraftAutoPilot
{
    private const int RETRY_MS  = 2_500;
    private const int MAX_TRIES = 4;

    private int  pressedStep     = -1;
    private int  tries;
    private int  unexplainedBase = -1;
    private int  readyStep       = -1;
    private long pressedAt;
    private long blockedFrom;
    private long readyAt;

    public int IntervalMs { get; set; } = 60;

    public string? StoppedReason { get; private set; }

    public void Reset()
    {
        pressedStep     = -1;
        tries           = 0;
        unexplainedBase = -1;
        readyStep       = -1;
        pressedAt       = 0;
        blockedFrom     = 0;
        readyAt         = 0;
        StoppedReason   = null;
    }

    public CraftAdvice? Next(CraftLiveTracker live, long nowMs, Func<uint, bool> isActionUsable)
    {
        if (live.Spec is null)
        {
            Reset();
            return null;
        }

        if (StoppedReason is not null)
            return null;

        if (unexplainedBase < 0)
            unexplainedBase = live.UnexplainedSteps;

        if (live.UnexplainedSteps > unexplainedBase + 2)
        {
            StoppedReason = "craft_state_desync";
            return null;
        }

        if (live.Waiting || live.Advice is not { IsValid: true } advice)
            return null;

        var step = live.StepCount;
        if (readyStep != step)
        {
            readyStep = step;
            readyAt   = nowMs;
        }

        if (nowMs - readyAt < IntervalMs)
            return null;

        if (pressedStep == step)
        {
            if (nowMs - pressedAt < RETRY_MS)
                return null;
            if (tries >= MAX_TRIES)
            {
                StoppedReason = "craft_action_no_response";
                return null;
            }
        }
        else
        {
            tries = 0;
        }

        if (!isActionUsable(advice.ActionID))
        {
            if (blockedFrom == 0)
                blockedFrom = nowMs;
            else if (nowMs - blockedFrom >= RETRY_MS)
                StoppedReason = "craft_action_unusable";
            return null;
        }

        pressedStep = step;
        pressedAt   = nowMs;
        blockedFrom = 0;
        tries++;
        return advice;
    }
}
