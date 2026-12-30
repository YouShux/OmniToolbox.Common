using Dalamud.Game.ClientState.Conditions;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Lumina.Excel.Sheets;
using OmenTools.Extensions;
using OmenTools.Interop.Game.ExecuteCommand.Implementations;
using OmenTools.Interop.Game.Lumina;
using OmenTools.OmenService;
using OmniToolbox.Equipment;
using OmniToolbox.Game.Crafting.SirenCraft;
using OmniToolbox.Host;
using OmniToolbox.Operations;

namespace OmniToolbox.Game.Crafting;

public sealed unsafe class OmniCraftRunner : IDisposable
{
    private const ushort REPAIR_DURABILITY_THRESHOLD = 4_500; // 15%
    private const float  CONSUMABLE_REFRESH_SECONDS  = 60f;
    private const int    MAX_CONSECUTIVE_FAILURES    = 3;
    private const int    MAX_QUICK_SYNTH_BATCH       = 99;

    private const long ACTION_THROTTLE_MS          = 450;
    private const long PHASE_OPEN_RECIPE_TIMEOUT   = 15_000;
    private const long PHASE_SYNTH_OPEN_TIMEOUT    = 12_000;
    private const long PHASE_EXIT_TIMEOUT          = 8_000;
    private const long PHASE_MAINTENANCE_TIMEOUT   = 120_000;
    private const long PHASE_GEAR_SWITCH_TIMEOUT   = 10_000;
    private const long PHASE_POST_CRAFT_SETTLE_MS  = 180;
    private const long PHASE_HQ_VERIFY_WAIT_MS     = 1_500;
    private const long CONSUMABLE_USE_TIMEOUT_MS   = 5_000;
    private const long PREVIEW_CACHE_TTL_MS        = 500;

    private enum RunnerPhase : byte
    {
        Idle,
        PrepareJobAndGear,
        ExitForMaintenance,
        RunningMaintenance,
        OpenRecipeNote,
        FillAndStart,
        WaitQuickSynthDialog,
        QuickSynthesizing,
        WaitSynthesisOpen,
        Synthesizing,
        PostCraftSettle,
        ExitCrafting,
        ManualTakeover,
        ManualTakeoverSettle
    }

    private enum MaintenanceKind : byte
    {
        None,
        AutoRepairService,
        SelfRepair,
        MateriaExtraction,
        RefreshFood,
        RefreshPotion
    }

    private readonly OmniCraftDefaults defaults;
    private readonly OperationTracker  operationTracker = new("AutoCraft");
    private readonly CraftLiveTracker  liveTracker      = new(SirenCraftEngine.Instance);
    private readonly CraftAutoPilot    autoPilot        = new() { IntervalMs = OmniCraftDefaults.DEFAULT_ACTION_DELAY_MS };

    private Func<IAutoRepairService?>?        getAutoRepair;
    private Func<IMateriaExtractionService?>? getMateriaExtraction;

    private OmniCraftRequest? activeRequest;
    private RecipeMetadata?   activeRecipe;
    private RunnerPhase       phase = RunnerPhase.Idle;
    private long              phaseEnteredAt;
    private long              nextThrottleAt;
    private bool              frameworkRegistered;
    private bool              manualTakeoverEnabled;
    private bool              manualTakeoverSuppressed;
    private bool              stopRequested;
    private bool              disposed;

    // 当前会话解析后的生效策略
    private CraftGoal             resolvedGoal       = CraftGoal.Best;
    private CraftHQMaterialPolicy resolvedHQPolicy   = CraftHQMaterialPolicy.AutoMinimal;
    private CraftSpecialistPolicy resolvedSpecialist = CraftSpecialistPolicy.ExpertOnly;
    private bool                  isManualTakeoverSession;
    private bool                  solverValidated;

    // 当前会话遥测与结果统计
    private string         sessionID          = string.Empty;
    private string         activeOperationID  = string.Empty;
    private string         activeItemName     = string.Empty;
    private ulong          sessionContentID;
    private DateTimeOffset sessionStartedAtUTC;
    private long           sessionStartedAtTick;
    private int            sessionStartNQ;
    private int            sessionStartHQ;
    private int            completedCount;
    private int            failedCount;
    private int            consecutiveFailures;
    private int            synthOpenRetries;
    private int            totalSteps;
    private bool           usedQuickSynthesis;
    private string         lastError = string.Empty;
    private float          lastChance;

    private int          preCraftHQCount;
    private CraftOutcome lastSynthOutcome;

    private int  quickSynthBatchTarget;
    private bool quickSynthUseHQ;
    private int  quickSynthObservedCount;
    private bool quickSynthQuitSent;

    private (uint ItemID, bool IsHQ)? trackedFood;
    private (uint ItemID, bool IsHQ)? trackedPotion;
    private bool                      requireConfiguredFood;
    private bool                      requireConfiguredPotion;
    private string                    maintenanceOpID = string.Empty;
    private MaintenanceKind           maintenanceKind = MaintenanceKind.None;
    private long                      consumableSentAt;
    private bool                      selfRepairSent;

    // RecipeNote 侧栏 1ms 实时预测缓存（避免 60FPS 重复推理）
    private (int RecipeID, short Level, int Craft, int Control, int CP, bool Spec, CraftGoal Goal, CraftHQMaterialPolicy HQPolicy, CraftSpecialistPolicy SpecPolicy) previewCacheKey;
    private long  previewCachedAt;
    private float previewCachedChance;
    private bool  previewCachedStatsOK;
    private bool  previewCacheValid;

    public OmniCraftRunner(OmniCraftDefaults? defaults = null)
    {
        this.defaults = defaults ?? new OmniCraftDefaults();
        DalamudServices.ClientState.Logout += OnLogout;
        operationTracker.Changed += OnOperationTrackerChanged;
    }

    public bool IsBusy => phase != RunnerPhase.Idle;

    public bool IsStopping => IsBusy && stopRequested;

    public bool IsManualTakeover => phase is RunnerPhase.ManualTakeover or RunnerPhase.ManualTakeoverSettle;

    public bool IsYieldingToMaintenance => phase == RunnerPhase.RunningMaintenance;

    public string CurrentOwner => activeRequest?.Owner ?? (isManualTakeoverSession ? "AutoCraft.Manual" : string.Empty);

    public uint CurrentRecipeID => activeRecipe is { } r ? (uint)r.ID : (activeRequest?.RecipeID ?? 0u);

    public int CompletedCount => completedCount;

    public int TargetCount => activeRequest?.Count ?? (isManualTakeoverSession ? 1 : 0);

    public string LastError => lastError;

    public float LastChance => lastChance;

    public OperationSnapshot? LatestOperation => operationTracker.Latest;

    public event Action<OperationSnapshot>? OperationChanged;

    public event Action<OmniCraftResult>? SessionCompleted;

    public OperationSnapshot? GetOperation(string operationID) => operationTracker.Get(operationID);

    public OmniCraftSnapshot GetSnapshot()
    {
        var (producedTotal, producedHQ, producedNQ) = ComputeCurrentProduced();
        var elapsedMs = IsBusy && sessionStartedAtTick > 0
            ? Math.Max(0, Environment.TickCount64 - sessionStartedAtTick)
            : 0L;
        var targetHQ = activeRecipe is { CanHQ: true } &&
                       (activeRequest?.RequireHQ == true || resolvedGoal != CraftGoal.Finish);
        return new OmniCraftSnapshot(
            IsBusy,
            IsStopping,
            IsManualTakeover,
            activeOperationID,
            CurrentOwner,
            CurrentRecipeID,
            activeRecipe?.ItemID ?? 0u,
            activeItemName,
            completedCount,
            TargetCount,
            failedCount,
            producedTotal,
            producedHQ,
            producedNQ,
            elapsedMs,
            lastError,
            lastChance,
            liveTracker.StepCount,
            targetHQ);
    }

    public void AttachMaintenanceServices
    (
        Func<IAutoRepairService?>?        autoRepairProvider,
        Func<IMateriaExtractionService?>? materiaExtractionProvider
    )
    {
        getAutoRepair        = autoRepairProvider;
        getMateriaExtraction = materiaExtractionProvider;
    }

    public void SetManualTakeoverEnabled(bool enabled)
    {
        manualTakeoverEnabled = enabled;
        if (!enabled)
        {
            manualTakeoverSuppressed = false;
            if (IsManualTakeover)
            {
                manualTakeoverSuppressed = true;
                stopRequested            = true;
            }
            else if (!IsBusy)
            {
                UnregisterFramework();
            }

            return;
        }

        if (!disposed)
            EnsureFrameworkRegistered();
    }

    public bool TryStart(OmniCraftRequest request, out string error) =>
        TryStart(request, out _, out error);

    public bool TryStart
    (
        OmniCraftRequest request,
        out string       operationID,
        out string       error
    )
    {
        operationID = string.Empty;
        error       = string.Empty;
        if (disposed || DalamudServices.IsUnloading)
        {
            error = "craft_runner_unavailable";
            return false;
        }

        if (IsBusy)
        {
            error = "craft_runner_busy";
            return false;
        }

        if (request is null || request.RecipeID == 0 || request.Count <= 0)
        {
            error = "craft_request_invalid";
            return false;
        }

        if (!DalamudServices.ClientState.IsLoggedIn || !DalamudServices.PlayerState.IsLoaded ||
            DalamudServices.ObjectTable.LocalPlayer is null)
        {
            error = "character_not_ready";
            return false;
        }

        if (PluginDependencies.GetAutomationPrerequisiteFailure(requireAutoRepair: true) is { } prereqFailure)
        {
            error = prereqFailure;
            return false;
        }

        if (!SirenCraftEngine.Instance.Data.TryGetRecipe((int)request.RecipeID, out var metadata))
        {
            error = "recipe_unavailable";
            return false;
        }

        if (metadata.RequiredStatus != 0 && !OmniCraftGameReader.HasStatus(metadata.RequiredStatus))
        {
            error = "craft_status_required";
            return false;
        }

        if (CalculateMaxCraftable(metadata, out _) < request.Count)
        {
            error = "materials_insufficient";
            return false;
        }

        var goal = request.Goal ?? defaults.DefaultGoal;
        if (request.RequireHQ && goal == CraftGoal.Finish)
            goal = CraftGoal.Top;
        var hqPolicy = request.HQMaterialPolicy ?? defaults.HQMaterialPolicy;
        var specialistPolicy = request.SpecialistPolicy ?? defaults.SpecialistPolicy;

        ResolveSessionConsumables(request);
        var preValidated = false;
        var targetJobID = (uint)(metadata.Job + 8);
        var onTargetJob = DalamudServices.PlayerState.ClassJob.RowId == targetJobID;
        var requiredItemReady = metadata.RequiredItem == 0 || OmniCraftGameReader.IsItemEquipped(metadata.RequiredItem);
        if (onTargetJob && requiredItemReady && !TryDetectConsumableMaintenance(out _))
        {
            if (!TryValidateSolverPreconditions(request, metadata, goal, hqPolicy, specialistPolicy, out error))
            {
                trackedFood             = null;
                trackedPotion           = null;
                requireConfiguredFood   = false;
                requireConfiguredPotion = false;
                return false;
            }

            preValidated = true;
        }

        activeRequest           = request;
        activeRecipe            = metadata;
        isManualTakeoverSession = false;
        resolvedGoal            = goal;
        resolvedHQPolicy        = hqPolicy;
        resolvedSpecialist      = specialistPolicy;

        BeginSessionTelemetry(metadata, "craft");
        solverValidated = preValidated;
        operationID     = activeOperationID;

        liveTracker.Reset();
        autoPilot.Reset();

        EnsureFrameworkRegistered();
        EnterPhase(RunnerPhase.PrepareJobAndGear);
        return true;
    }

    public bool CancelOperation(string operationID)
    {
        if (!IsBusy || string.IsNullOrEmpty(operationID))
            return false;
        if (!operationTracker.IsCurrent(operationID, DalamudServices.PlayerState.ContentId))
            return false;

        RequestStop();
        return true;
    }

    public void RequestStop()
    {
        if (!IsBusy)
            return;
        stopRequested = true;
        if (IsManualTakeover)
            manualTakeoverSuppressed = true;
    }

    public void ForceAbort(string error = "cancelled")
    {
        if (!IsBusy)
            return;

        CancelActiveMaintenance();
        lastError = error;
        CompleteSessionAndReset(forcedAbort: true);
    }

    public bool TryEvaluateRecipePreview
    (
        int                   recipeID,
        CraftGoal             goal,
        CraftHQMaterialPolicy hqPolicy,
        CraftSpecialistPolicy specialistPolicy,
        out float             chance,
        out bool              statsSufficient
    )
    {
        chance          = 0f;
        statsSufficient = false;
        if (recipeID <= 0 || !DalamudServices.PlayerState.IsLoaded)
            return false;

        var engine = SirenCraftEngine.Instance;
        if (!engine.Data.TryGetRecipe(recipeID, out var recipe))
            return false;

        var who = OmniCraftGameReader.ReadCrafterRequest(engine.Data, recipeID, goal);
        statsSufficient = who.Craftsmanship >= recipe.RequiredCraftsmanship &&
                          who.Control >= recipe.RequiredControl &&
                          (!recipe.SpecialistOnly || who.Specialist);
        if (!statsSufficient)
            return true;

        var now = Environment.TickCount64;
        var key = (recipeID, (short)who.Level, who.Craftsmanship, who.Control, who.CP, who.Specialist, goal, hqPolicy, specialistPolicy);
        if (previewCacheValid && previewCacheKey == key && now - previewCachedAt < PREVIEW_CACHE_TTL_MS)
        {
            chance          = previewCachedChance;
            statsSufficient = previewCachedStatsOK;
            return true;
        }

        if (!engine.TryPrepare(who, out var prepared))
            return false;

        var initQuality = 0;
        if (hqPolicy == CraftHQMaterialPolicy.MaximizeHQ && recipe.MaterialFactor > 0)
        {
            var hqCounts = new int[recipe.Ingredients.Length];
            for (var i = 0; i < recipe.Ingredients.Length; i++)
            {
                var ing = recipe.Ingredients[i];
                if (ing.ItemID == 0 || ing.Amount <= 0 || !ing.CanBeHQ)
                    continue;
                hqCounts[i] = Math.Min(ing.Amount, OmniCraftGameReader.CountInventoryItem(ing.ItemID, hqOnly: true));
            }

            initQuality = CraftSimulator.InitialQuality(recipe, prepared.Spec.MaxQuality, hqCounts);
        }

        var delineations = OmniCraftGameReader.MayUseDelineations(engine.Data, recipeID, specialistPolicy)
            ? OmniCraftGameReader.GetDelineationCount()
            : 0;
        chance               = engine.EvaluateOpeningChance(who, initQuality, delineations);
        previewCacheKey      = key;
        previewCachedAt      = now;
        previewCachedChance  = chance;
        previewCachedStatsOK = statsSufficient;
        previewCacheValid    = true;
        return true;
    }

    public void Dispose()
    {
        if (disposed)
            return;

        disposed              = true;
        manualTakeoverEnabled = false;
        DalamudServices.ClientState.Logout -= OnLogout;
        operationTracker.Changed -= OnOperationTrackerChanged;
        ForceAbort("disposed");
        UnregisterFramework();
    }

    private void OnOperationTrackerChanged(OperationSnapshot snapshot) =>
        OperationChanged?.Invoke(snapshot);

    private void OnLogout(int type, int code) => ForceAbort("character_changed_or_disconnected");

    private void ResolveSessionConsumables(OmniCraftRequest request)
    {
        requireConfiguredFood   = false;
        requireConfiguredPotion = false;

        var foodID = request.FoodItemID ?? defaults.FoodItemID;
        var foodHQ = request.FoodIsHQ ?? defaults.FoodIsHQ;
        if (foodID > 0)
        {
            trackedFood           = (foodID, foodHQ);
            requireConfiguredFood = true;
        }
        else if (request.FoodItemID == 0)
        {
            trackedFood = null;
        }
        else
        {
            trackedFood = OmniCraftGameReader.ReadActiveCraftingFood() is { } f ? (f.ItemID, f.IsHQ) : null;
        }

        var potionID = request.PotionItemID ?? defaults.PotionItemID;
        var potionHQ = request.PotionIsHQ ?? defaults.PotionIsHQ;
        if (potionID > 0)
        {
            trackedPotion           = (potionID, potionHQ);
            requireConfiguredPotion = true;
        }
        else if (request.PotionItemID == 0)
        {
            trackedPotion = null;
        }
        else
        {
            trackedPotion = OmniCraftGameReader.ReadActiveCraftingPotion() is { } p ? (p.ItemID, p.IsHQ) : null;
        }
    }

    private void BeginSessionTelemetry(RecipeMetadata metadata, string operationKind)
    {
        sessionID            = Guid.NewGuid().ToString("N");
        sessionContentID     = DalamudServices.PlayerState.ContentId;
        sessionStartedAtUTC  = DateTimeOffset.UtcNow;
        sessionStartedAtTick = Environment.TickCount64;
        activeItemName       = OmniCraftGameReader.GetItemName(metadata.ItemID);
        sessionStartNQ       = OmniCraftGameReader.CountInventoryItem(metadata.ItemID, hqOnly: false);
        sessionStartHQ       = OmniCraftGameReader.CountInventoryItem(metadata.ItemID, hqOnly: true);
        completedCount       = 0;
        failedCount          = 0;
        consecutiveFailures  = 0;
        synthOpenRetries     = 0;
        totalSteps           = 0;
        usedQuickSynthesis   = false;
        stopRequested        = false;
        lastError            = string.Empty;
        lastChance           = 0f;
        maintenanceOpID      = string.Empty;
        maintenanceKind      = MaintenanceKind.None;
        consumableSentAt     = 0;
        selfRepairSent       = false;
        quickSynthQuitSent   = false;
        solverValidated      = false;

        var op = operationTracker.Begin(operationKind, sessionContentID);
        activeOperationID = op.OperationID;
    }

    private (int Total, int HQ, int NQ) ComputeCurrentProduced()
    {
        if (activeRecipe is not { } recipe)
            return (0, 0, 0);

        var curNQ = OmniCraftGameReader.CountInventoryItem(recipe.ItemID, hqOnly: false);
        var curHQ = OmniCraftGameReader.CountInventoryItem(recipe.ItemID, hqOnly: true);
        var producedNQ = Math.Max(0, curNQ - sessionStartNQ);
        var producedHQ = Math.Max(0, curHQ - sessionStartHQ);
        var producedTotal = producedNQ + producedHQ;
        if (producedTotal == 0 && completedCount > 0)
            producedTotal = completedCount * Math.Max(1, recipe.AmountResult);

        return (producedTotal, producedHQ, producedNQ);
    }

    private void CompleteSessionAndReset(bool forcedAbort = false)
    {
        OmniCraftResult? result = null;
        var opState = OperationState.Succeeded;
        var errorCode = lastError;

        if (activeRecipe is { } recipe && !string.IsNullOrEmpty(sessionID))
        {
            var (producedTotal, producedHQ, producedNQ) = ComputeCurrentProduced();
            var targetCount = TargetCount;
            var elapsedMs = sessionStartedAtTick > 0
                ? Math.Max(0, Environment.TickCount64 - sessionStartedAtTick)
                : 0L;

            OmniCraftSessionOutcome outcome;
            if (forcedAbort || (stopRequested && completedCount < targetCount && string.IsNullOrEmpty(errorCode)))
            {
                outcome = completedCount > 0 && !isManualTakeoverSession
                    ? OmniCraftSessionOutcome.Partial
                    : OmniCraftSessionOutcome.Stopped;
                opState = OperationState.Cancelled;
            }
            else if (!string.IsNullOrEmpty(errorCode))
            {
                outcome = completedCount > 0 ? OmniCraftSessionOutcome.Partial : OmniCraftSessionOutcome.Failed;
                opState = completedCount > 0 && errorCode == "materials_insufficient"
                    ? OperationState.Succeeded
                    : OperationState.Failed;
            }
            else if (completedCount >= targetCount && targetCount > 0)
            {
                outcome = OmniCraftSessionOutcome.Succeeded;
                opState = OperationState.Succeeded;
            }
            else if (completedCount > 0)
            {
                outcome = OmniCraftSessionOutcome.Partial;
                opState = OperationState.Succeeded;
            }
            else
            {
                outcome = OmniCraftSessionOutcome.Stopped;
                opState = OperationState.Cancelled;
            }

            result = new OmniCraftResult(
                sessionID,
                activeOperationID,
                CurrentOwner,
                sessionContentID,
                (uint)recipe.ID,
                recipe.ItemID,
                activeItemName,
                Math.Max(1, recipe.AmountResult),
                targetCount,
                completedCount,
                failedCount,
                producedTotal,
                producedHQ,
                producedNQ,
                sessionStartedAtUTC,
                DateTimeOffset.UtcNow,
                elapsedMs,
                totalSteps,
                usedQuickSynthesis,
                isManualTakeoverSession,
                resolvedGoal,
                resolvedHQPolicy,
                outcome,
                errorCode);
        }

        liveTracker.Reset();
        autoPilot.Reset();
        activeRequest           = null;
        activeRecipe            = null;
        isManualTakeoverSession = false;
        solverValidated         = false;
        stopRequested           = false;
        maintenanceOpID         = string.Empty;
        maintenanceKind         = MaintenanceKind.None;
        sessionID               = string.Empty;
        activeOperationID       = string.Empty;
        activeItemName          = string.Empty;
        phase                   = RunnerPhase.Idle;

        if (!manualTakeoverEnabled)
            UnregisterFramework();

        if (result is not null)
        {
            operationTracker.Complete(opState, errorCode);
            SessionCompleted?.Invoke(result);
        }
    }

    private void EnsureFrameworkRegistered()
    {
        if (frameworkRegistered)
            return;
        DalamudServices.Framework.Update += OnFrameworkUpdate;
        frameworkRegistered               = true;
    }

    private void UnregisterFramework()
    {
        if (!frameworkRegistered)
            return;
        DalamudServices.Framework.Update -= OnFrameworkUpdate;
        frameworkRegistered               = false;
    }

    private void EnterPhase(RunnerPhase next)
    {
        phase          = next;
        phaseEnteredAt = Environment.TickCount64;
        nextThrottleAt = 0;
    }

    private void FailAndExit(string error)
    {
        lastError     = error;
        stopRequested = true;
        if (phase is RunnerPhase.Synthesizing or RunnerPhase.QuickSynthesizing)
            return;
        if (IsManualTakeover)
        {
            manualTakeoverSuppressed = true;
            CompleteSessionAndReset();
            return;
        }

        EnterPhase(RunnerPhase.ExitCrafting);
    }

    private void OnFrameworkUpdate(IFramework _)
    {
        if (disposed)
        {
            UnregisterFramework();
            return;
        }

        if (phase == RunnerPhase.Idle)
        {
            if (manualTakeoverEnabled)
                TryAttachManualTakeover();
            else
                UnregisterFramework();
            return;
        }

        if (!DalamudServices.ClientState.IsLoggedIn || DalamudServices.ObjectTable.LocalPlayer is null)
        {
            ForceAbort("character_changed_or_disconnected");
            return;
        }

        if (DalamudServices.ObjectTable.LocalPlayer.IsDead)
        {
            ForceAbort("player_dead");
            return;
        }

        if (activeRecipe is null || (!isManualTakeoverSession && activeRequest is null))
        {
            CompleteSessionAndReset(forcedAbort: true);
            return;
        }

        try
        {
            switch (phase)
            {
                case RunnerPhase.PrepareJobAndGear:
                    TickPrepareJobAndGear();
                    break;
                case RunnerPhase.ExitForMaintenance:
                    TickExitForMaintenance();
                    break;
                case RunnerPhase.RunningMaintenance:
                    TickRunningMaintenance();
                    break;
                case RunnerPhase.OpenRecipeNote:
                    TickOpenRecipeNote();
                    break;
                case RunnerPhase.FillAndStart:
                    TickFillAndStart();
                    break;
                case RunnerPhase.WaitQuickSynthDialog:
                    TickWaitQuickSynthDialog();
                    break;
                case RunnerPhase.QuickSynthesizing:
                    TickQuickSynthesizing();
                    break;
                case RunnerPhase.WaitSynthesisOpen:
                    TickWaitSynthesisOpen();
                    break;
                case RunnerPhase.Synthesizing:
                    TickSynthesizing();
                    break;
                case RunnerPhase.PostCraftSettle:
                    TickPostCraftSettle();
                    break;
                case RunnerPhase.ExitCrafting:
                    TickExitCrafting();
                    break;
                case RunnerPhase.ManualTakeover:
                    TickManualTakeover();
                    break;
                case RunnerPhase.ManualTakeoverSettle:
                    TickManualTakeoverSettle();
                    break;
            }
        }
        catch (Exception ex)
        {
            DalamudServices.PluginLog.Error(ex, "[OmniCraftRunner] Unexpected error during crafting tick.");
            FailAndExit("craft_execution_exception");
        }
    }

    private void TryAttachManualTakeover()
    {
        if (!DalamudServices.ClientState.IsLoggedIn || !DalamudServices.PlayerState.IsLoaded ||
            DalamudServices.ObjectTable.LocalPlayer is null)
        {
            manualTakeoverSuppressed = false;
            return;
        }

        if (!PluginDependencies.IsAutoRepairEnabled())
            return;

        if (!OmniCraftGameReader.IsSynthesisVisible())
        {
            manualTakeoverSuppressed = false;
            return;
        }

        if (manualTakeoverSuppressed)
            return;

        var recipeNote = RecipeNote.Instance();
        if (recipeNote == null || recipeNote->ActiveCraftRecipeId <= 0)
            return;

        var recipeID = recipeNote->ActiveCraftRecipeId;
        if (!SirenCraftEngine.Instance.Data.TryGetRecipe(recipeID, out var metadata))
            return;

        activeRequest           = null;
        activeRecipe            = metadata;
        isManualTakeoverSession = true;
        resolvedGoal            = defaults.DefaultGoal;
        resolvedHQPolicy        = defaults.HQMaterialPolicy;
        resolvedSpecialist      = defaults.SpecialistPolicy;

        BeginSessionTelemetry(metadata, "manual");
        liveTracker.Reset();
        autoPilot.Reset();
        EnterPhase(RunnerPhase.ManualTakeover);
    }

    private void TickManualTakeover()
    {
        if (!manualTakeoverEnabled || stopRequested)
        {
            manualTakeoverSuppressed = true;
            CompleteSessionAndReset();
            return;
        }

        var now = Environment.TickCount64;
        var sighting = OmniCraftGameReader.ReadSynthesis(
            SirenCraftEngine.Instance.Data,
            resolvedGoal,
            resolvedSpecialist);

        if (sighting is null)
        {
            var steps = liveTracker.StepCount;
            liveTracker.Update(null);
            lastSynthOutcome = liveTracker.LastOutcome;
            totalSteps      += steps;
            EnterPhase(RunnerPhase.ManualTakeoverSettle);
            return;
        }

        liveTracker.Update(sighting);
        if (liveTracker.ErrorMessage is { Length: > 0 } err)
        {
            lastError                = err;
            manualTakeoverSuppressed = true;
            CompleteSessionAndReset();
            return;
        }

        if (liveTracker.Advice is { IsValid: true } currentAdvice)
            lastChance = currentAdvice.Chance;

        autoPilot.IntervalMs = Math.Clamp(
            defaults.ActionDelayMs,
            OmniCraftDefaults.MIN_ACTION_DELAY_MS,
            OmniCraftDefaults.MAX_ACTION_DELAY_MS);
        var next = autoPilot.Next(liveTracker, now, OmniCraftGameReader.IsActionUsable);
        if (autoPilot.StoppedReason is { Length: > 0 } stopReason)
        {
            lastError                = stopReason;
            manualTakeoverSuppressed = true;
            CompleteSessionAndReset();
            return;
        }

        if (next is { IsValid: true })
            OmniCraftGameReader.UseCraftAction(next.ActionID);
    }

    private void TickManualTakeoverSettle()
    {
        var now = Environment.TickCount64;
        if (DalamudServices.Condition[ConditionFlag.ExecutingCraftingAction] ||
            OmniCraftGameReader.IsSynthesisVisible())
        {
            phaseEnteredAt = now;
            return;
        }

        if (now - phaseEnteredAt < PHASE_POST_CRAFT_SETTLE_MS)
            return;

        if (lastSynthOutcome is CraftOutcome.Broken or CraftOutcome.BelowRequirement)
            failedCount++;
        else
            completedCount++;

        CompleteSessionAndReset();
    }

    private void TickPrepareJobAndGear()
    {
        var now = Environment.TickCount64;
        if (stopRequested)
        {
            EnterPhase(RunnerPhase.ExitCrafting);
            return;
        }

        var recipe = activeRecipe!;
        var targetJobID = (uint)(recipe.Job + 8);
        var needJobSwitch = DalamudServices.PlayerState.ClassJob.RowId != targetJobID;
        var needEquipItem = recipe.RequiredItem != 0 && !OmniCraftGameReader.IsItemEquipped(recipe.RequiredItem);

        if (needJobSwitch || needEquipItem)
        {
            if (IsInCraftingPosture())
            {
                TryCloseRecipeNoteThrottled(now);
                if (now - phaseEnteredAt > PHASE_GEAR_SWITCH_TIMEOUT)
                    FailAndExit("craft_exit_timeout");
                return;
            }

            if (DalamudServices.Condition[ConditionFlag.Mounted])
            {
                if (now >= nextThrottleAt)
                {
                    ActionManager.Instance()->UseAction(ActionType.GeneralAction, 23);
                    nextThrottleAt = now + ACTION_THROTTLE_MS;
                }

                if (now - phaseEnteredAt > PHASE_GEAR_SWITCH_TIMEOUT)
                    FailAndExit("craft_dismount_timeout");
                return;
            }

            if (needJobSwitch)
            {
                if (now >= nextThrottleAt)
                {
                    if (!LocalPlayerState.TryFindClassJobGearset(targetJobID, out var gearset) ||
                        !LocalPlayerState.SwitchGearset(gearset))
                    {
                        FailAndExit("craft_job_or_recipe_unavailable");
                        return;
                    }

                    nextThrottleAt = now + 500;
                }

                if (now - phaseEnteredAt > PHASE_GEAR_SWITCH_TIMEOUT)
                    FailAndExit("class_job_switch_unconfirmed");
                return;
            }

            if (needEquipItem)
            {
                if (now >= nextThrottleAt)
                {
                    if (!TryEquipRequiredItem(recipe.RequiredItem))
                    {
                        FailAndExit("craft_required_item_missing");
                        return;
                    }

                    nextThrottleAt = now + 500;
                }

                if (now - phaseEnteredAt > PHASE_GEAR_SWITCH_TIMEOUT)
                    FailAndExit("craft_required_item_missing");
                return;
            }
        }

        if (recipe.RequiredStatus != 0 && !OmniCraftGameReader.HasStatus(recipe.RequiredStatus))
        {
            FailAndExit("craft_status_required");
            return;
        }

        // 若配置了特定食药，允许在属性门槛校验前先食用（避免吃食药后才达标的配方被误拦截）。
        if (TryDetectConsumableMaintenance(out var preKind))
        {
            maintenanceKind  = preKind;
            maintenanceOpID  = string.Empty;
            consumableSentAt = 0;
            EnterPhase(IsInCraftingPosture() ? RunnerPhase.ExitForMaintenance : RunnerPhase.RunningMaintenance);
            return;
        }

        if (!solverValidated)
        {
            if (!TryValidateSolverPreconditions(activeRequest!, recipe, resolvedGoal, resolvedHQPolicy, resolvedSpecialist, out var solverError))
            {
                FailAndExit(solverError);
                return;
            }

            solverValidated = true;
        }

        BeginCycleCheck();
    }

    private void BeginCycleCheck()
    {
        var request = activeRequest!;
        if (stopRequested || completedCount >= request.Count || request.ShouldStopBeforeNextCraft?.Invoke() == true)
        {
            EnterPhase(RunnerPhase.ExitCrafting);
            return;
        }

        var requiredForCycle = completedCount == 0 ? request.Count : 1;
        if (CalculateMaxCraftable(activeRecipe!, out _) < requiredForCycle)
        {
            lastError = "materials_insufficient";
            EnterPhase(RunnerPhase.ExitCrafting);
            return;
        }

        if (!HasSpaceForResult(activeRecipe!))
        {
            lastError = "inventory_full";
            EnterPhase(RunnerPhase.ExitCrafting);
            return;
        }

        if (TryDetectPendingMaintenance(out var kind))
        {
            maintenanceKind  = kind;
            maintenanceOpID  = string.Empty;
            consumableSentAt = 0;
            selfRepairSent   = false;
            EnterPhase(IsInCraftingPosture() ? RunnerPhase.ExitForMaintenance : RunnerPhase.RunningMaintenance);
            return;
        }

        EnterPhase(RunnerPhase.OpenRecipeNote);
    }

    private bool TryDetectPendingMaintenance(out MaintenanceKind kind)
    {
        kind = MaintenanceKind.None;

        if (OmniCraftGameReader.HasEquippedDurabilityBelow(REPAIR_DURABILITY_THRESHOLD))
        {
            if (getAutoRepair?.Invoke() is { IsBusy: false } repair &&
                repair is OmniToolbox.Common.Module.Abstractions.OmniModuleBase { IsEnabled: true })
            {
                kind = MaintenanceKind.AutoRepairService;
                return true;
            }

            if (OmniCraftGameReader.CanSelfRepairEquipped())
            {
                kind = MaintenanceKind.SelfRepair;
                return true;
            }
        }

        if (OmniCraftGameReader.GetEmptyBagSlots() >= 2 &&
            OmniCraftGameReader.HasExtractableEquippedSpiritbond() &&
            getMateriaExtraction?.Invoke() is { IsBusy: false } extract &&
            extract is OmniToolbox.Common.Module.Abstractions.OmniModuleBase { IsEnabled: true })
        {
            kind = MaintenanceKind.MateriaExtraction;
            return true;
        }

        return TryDetectConsumableMaintenance(out kind);
    }

    private bool TryDetectConsumableMaintenance(out MaintenanceKind kind)
    {
        kind = MaintenanceKind.None;

        if (trackedFood is { } food)
        {
            var current = OmniCraftGameReader.ReadActiveCraftingFood();
            var needFood = requireConfiguredFood
                ? (current is null || current.Value.ItemID != food.ItemID || current.Value.IsHQ != food.IsHQ ||
                   current.Value.RemainingSeconds < CONSUMABLE_REFRESH_SECONDS)
                : (current is null || current.Value.RemainingSeconds < CONSUMABLE_REFRESH_SECONDS);
            if (needFood && OmniCraftGameReader.CountInventoryItem(food.ItemID, hqOnly: food.IsHQ) > 0)
            {
                kind = MaintenanceKind.RefreshFood;
                return true;
            }
        }

        if (trackedPotion is { } potion)
        {
            var current = OmniCraftGameReader.ReadActiveCraftingPotion();
            var needPotion = requireConfiguredPotion
                ? (current is null || current.Value.ItemID != potion.ItemID || current.Value.IsHQ != potion.IsHQ ||
                   current.Value.RemainingSeconds < CONSUMABLE_REFRESH_SECONDS)
                : (current is null || current.Value.RemainingSeconds < CONSUMABLE_REFRESH_SECONDS);
            if (needPotion && OmniCraftGameReader.CountInventoryItem(potion.ItemID, hqOnly: potion.IsHQ) > 0)
            {
                kind = MaintenanceKind.RefreshPotion;
                return true;
            }
        }

        return false;
    }

    private void TickExitForMaintenance()
    {
        var now = Environment.TickCount64;
        if (stopRequested)
        {
            EnterPhase(RunnerPhase.ExitCrafting);
            return;
        }

        if (!IsInCraftingPosture())
        {
            EnterPhase(RunnerPhase.RunningMaintenance);
            return;
        }

        TryCloseRecipeNoteThrottled(now);
        if (now - phaseEnteredAt > PHASE_EXIT_TIMEOUT)
            FailAndExit("craft_exit_timeout");
    }

    private void TickRunningMaintenance()
    {
        var now = Environment.TickCount64;
        if (stopRequested)
        {
            CancelActiveMaintenance();
            EnterPhase(RunnerPhase.ExitCrafting);
            return;
        }

        if (now - phaseEnteredAt > PHASE_MAINTENANCE_TIMEOUT)
        {
            CancelActiveMaintenance();
            maintenanceKind = MaintenanceKind.None;
            EnterPhase(RunnerPhase.PrepareJobAndGear);
            return;
        }

        switch (maintenanceKind)
        {
            case MaintenanceKind.AutoRepairService:
                TickAutoRepairMaintenance();
                break;
            case MaintenanceKind.SelfRepair:
                TickSelfRepairMaintenance(now);
                break;
            case MaintenanceKind.MateriaExtraction:
                TickMateriaExtractionMaintenance();
                break;
            case MaintenanceKind.RefreshFood:
                TickConsumableMaintenance(now, isPotion: false);
                break;
            case MaintenanceKind.RefreshPotion:
                TickConsumableMaintenance(now, isPotion: true);
                break;
            default:
                EnterPhase(RunnerPhase.PrepareJobAndGear);
                break;
        }
    }

    private void TickAutoRepairMaintenance()
    {
        var service = getAutoRepair?.Invoke();
        if (service is null)
        {
            maintenanceKind = MaintenanceKind.None;
            BeginCycleCheck();
            return;
        }

        if (maintenanceOpID.Length == 0)
        {
            if (service.IsBusy)
                return;
            if (!service.TryStart(20, "auto", out maintenanceOpID, out _))
            {
                if (OmniCraftGameReader.CanSelfRepairEquipped())
                {
                    maintenanceKind = MaintenanceKind.SelfRepair;
                    return;
                }

                maintenanceKind = MaintenanceKind.None;
                EnterPhase(RunnerPhase.OpenRecipeNote);
            }

            return;
        }

        var snapshot = service.GetOperation(maintenanceOpID);
        if (snapshot is null || snapshot.State == OperationState.Running)
            return;

        maintenanceOpID = string.Empty;
        maintenanceKind = MaintenanceKind.None;
        BeginCycleCheck();
    }

    private void TickSelfRepairMaintenance(long now)
    {
        if (!OmniCraftGameReader.HasEquippedDurabilityBelow(REPAIR_DURABILITY_THRESHOLD))
        {
            maintenanceKind = MaintenanceKind.None;
            BeginCycleCheck();
            return;
        }

        if (!selfRepairSent)
        {
            var manager = RepairManager.Instance();
            if (manager == null || !manager->RepairEquipped(false))
            {
                maintenanceKind = MaintenanceKind.None;
                EnterPhase(RunnerPhase.OpenRecipeNote);
                return;
            }

            selfRepairSent = true;
            nextThrottleAt = now + 4_000;
            return;
        }

        if (now >= nextThrottleAt)
        {
            maintenanceKind = MaintenanceKind.None;
            EnterPhase(RunnerPhase.OpenRecipeNote);
        }
    }

    private void TickMateriaExtractionMaintenance()
    {
        var service = getMateriaExtraction?.Invoke();
        if (service is null)
        {
            maintenanceKind = MaintenanceKind.None;
            BeginCycleCheck();
            return;
        }

        if (maintenanceOpID.Length == 0)
        {
            if (service.IsBusy)
                return;
            if (!service.TryStart("equipped", out maintenanceOpID, out _))
            {
                maintenanceKind = MaintenanceKind.None;
                EnterPhase(RunnerPhase.OpenRecipeNote);
            }

            return;
        }

        var snapshot = service.GetOperation(maintenanceOpID);
        if (snapshot is null || snapshot.State == OperationState.Running)
            return;

        maintenanceOpID = string.Empty;
        maintenanceKind = MaintenanceKind.None;
        BeginCycleCheck();
    }

    private void TickConsumableMaintenance(long now, bool isPotion)
    {
        var target = isPotion ? trackedPotion : trackedFood;
        if (target is null)
        {
            maintenanceKind = MaintenanceKind.None;
            EnterPhase(RunnerPhase.PrepareJobAndGear);
            return;
        }

        var current = isPotion
            ? OmniCraftGameReader.ReadActiveCraftingPotion()
            : OmniCraftGameReader.ReadActiveCraftingFood();
        var satisfied = current is { RemainingSeconds: >= CONSUMABLE_REFRESH_SECONDS + 30f } &&
                        current.Value.ItemID == target.Value.ItemID &&
                        current.Value.IsHQ == target.Value.IsHQ;
        if (satisfied)
        {
            maintenanceKind = MaintenanceKind.None;
            EnterPhase(RunnerPhase.PrepareJobAndGear);
            return;
        }

        if (consumableSentAt == 0)
        {
            if (OmniCraftGameReader.UseInventoryItem(target.Value.ItemID, target.Value.IsHQ))
            {
                consumableSentAt = now;
            }
            else if (now - phaseEnteredAt > CONSUMABLE_USE_TIMEOUT_MS)
            {
                if (isPotion) trackedPotion = null;
                else trackedFood = null;
                maintenanceKind = MaintenanceKind.None;
                EnterPhase(RunnerPhase.PrepareJobAndGear);
            }

            return;
        }

        if (now - consumableSentAt > CONSUMABLE_USE_TIMEOUT_MS)
        {
            if (isPotion) trackedPotion = null;
            else trackedFood = null;
            maintenanceKind = MaintenanceKind.None;
            EnterPhase(RunnerPhase.PrepareJobAndGear);
        }
    }

    private void CancelActiveMaintenance()
    {
        if (maintenanceOpID.Length == 0)
            return;
        if (maintenanceKind == MaintenanceKind.AutoRepairService)
            getAutoRepair?.Invoke()?.CancelOperation(maintenanceOpID);
        else if (maintenanceKind == MaintenanceKind.MateriaExtraction)
            getMateriaExtraction?.Invoke()?.CancelOperation(maintenanceOpID);
        maintenanceOpID = string.Empty;
        maintenanceKind = MaintenanceKind.None;
    }

    private void TickOpenRecipeNote()
    {
        var now = Environment.TickCount64;
        if (stopRequested)
        {
            EnterPhase(RunnerPhase.ExitCrafting);
            return;
        }

        if (OmniCraftGameReader.IsSynthesisVisible())
        {
            EnterPhase(RunnerPhase.Synthesizing);
            return;
        }

        var addon = GetRecipeNoteAddon();
        var recipeNote = RecipeNote.Instance();
        var selected = recipeNote != null && recipeNote->IsRecipeListReady && recipeNote->RecipeList != null
            ? recipeNote->RecipeList->SelectedRecipe
            : null;

        if (addon != null && addon->IsAddonAndNodesReady() &&
            selected != null && selected->RecipeId == activeRecipe!.ID)
        {
            EnterPhase(RunnerPhase.FillAndStart);
            return;
        }

        if (now >= nextThrottleAt)
        {
            var agent = AgentRecipeNote.Instance();
            if (agent != null)
                agent->OpenRecipeByRecipeId((uint)activeRecipe!.ID);
            nextThrottleAt = now + 500;
        }

        if (now - phaseEnteredAt > PHASE_OPEN_RECIPE_TIMEOUT)
            FailAndExit("craft_open_recipe_timeout");
    }

    private void TickFillAndStart()
    {
        if (stopRequested)
        {
            EnterPhase(RunnerPhase.ExitCrafting);
            return;
        }

        var addon = GetRecipeNoteAddon();
        var recipeNote = RecipeNote.Instance();
        var selected = recipeNote != null && recipeNote->IsRecipeListReady && recipeNote->RecipeList != null
            ? recipeNote->RecipeList->SelectedRecipe
            : null;

        if (addon == null || !addon->IsAddonAndNodesReady() || selected == null || selected->RecipeId != activeRecipe!.ID)
        {
            EnterPhase(RunnerPhase.OpenRecipeNote);
            return;
        }

        var request = activeRequest!;
        var recipe = activeRecipe!;

        if (!HasIngredientsForOneCraft(recipe))
        {
            lastError = "materials_insufficient";
            EnterPhase(RunnerPhase.ExitCrafting);
            return;
        }

        if (ShouldUseQuickSynthesis(request, recipe, out var batchCount, out var useHQ))
        {
            quickSynthBatchTarget   = batchCount;
            quickSynthUseHQ         = useHQ;
            quickSynthObservedCount = 0;
            quickSynthQuitSent      = false;
            usedQuickSynthesis      = true;
            FireIntCallback(addon, 9);
            EnterPhase(RunnerPhase.WaitQuickSynthDialog);
            return;
        }

        if (!ApplyOptimalIngredients(selected, request, recipe))
        {
            lastError = "materials_insufficient";
            EnterPhase(RunnerPhase.ExitCrafting);
            return;
        }

        preCraftHQCount  = OmniCraftGameReader.CountInventoryItem(recipe.ItemID, hqOnly: true);
        lastSynthOutcome = CraftOutcome.InProgress;
        liveTracker.Reset();
        autoPilot.Reset();

        // RecipeNote Callback(8) 对应点击“开始制作”。
        FireIntCallback(addon, 8);
        EnterPhase(RunnerPhase.WaitSynthesisOpen);
    }

    private bool ShouldUseQuickSynthesis
    (
        OmniCraftRequest request,
        RecipeMetadata   recipe,
        out int          batchCount,
        out bool         useHQ
    )
    {
        batchCount = 0;
        useHQ      = false;
        if (request.RequireHQ || recipe.Collectable || recipe.RequiredQuality > 0 || recipe.ExpertFlag || !recipe.CanQuickSynth)
            return false;

        // 无需品质（目标为快速完工或配方本身不可出 HQ）时，结合玩家等级与作业/加工属性自动分流简易制作。
        var ignoresQuality = resolvedGoal == CraftGoal.Finish || !recipe.CanHQ;
        if (!ignoresQuality)
            return false;

        var remaining = request.Count - completedCount;
        if (remaining < 2)
            return false;

        var player = DalamudServices.PlayerState;
        var levelRow = SirenCraftEngine.Instance.Data.ResolveLevelRow(recipe, player.Level);
        if (player.Level < levelRow.Level)
            return false;

        var craftsmanship = player.GetAttribute(Dalamud.Game.Player.PlayerAttribute.Craftsmanship);
        var control = player.GetAttribute(Dalamud.Game.Player.PlayerAttribute.Control);
        var minCraft = Math.Max(recipe.QuickSynthCraftsmanship, recipe.RequiredCraftsmanship);
        var minControl = Math.Max(recipe.QuickSynthControl, recipe.RequiredControl);
        if (craftsmanship < minCraft || control < minControl)
            return false;

        var statsComfortable = player.Level >= levelRow.Level + 10;
        if (!statsComfortable)
        {
            var who = OmniCraftGameReader.ReadCrafterRequest(SirenCraftEngine.Instance.Data, recipe.ID, CraftGoal.Finish);
            statsComfortable = SirenCraftEngine.Instance.TryPrepare(who, out var prep) &&
                               prep.Spec.BaseProgress * 4 >= prep.Spec.MaxProgress;
        }

        if (!statsComfortable)
            return false;

        var maxCraftable = CalculateMaxCraftable(recipe, out var needsHQ);
        if (maxCraftable < 2)
            return false;

        batchCount = Math.Min(remaining, Math.Min(maxCraftable, MAX_QUICK_SYNTH_BATCH));
        useHQ      = needsHQ;
        return batchCount >= 2;
    }

    private void TickWaitQuickSynthDialog()
    {
        var now = Environment.TickCount64;
        if (stopRequested)
        {
            var dialogToClose = (AtkUnitBase*)DalamudServices.GameGUI.GetAddonByName("SynthesisSimpleDialog").Address;
            if (dialogToClose != null && dialogToClose->IsVisible)
                dialogToClose->Close(true);
            EnterPhase(RunnerPhase.ExitCrafting);
            return;
        }

        if (OmniCraftGameReader.IsSynthesisSimpleVisible())
        {
            EnterPhase(RunnerPhase.QuickSynthesizing);
            return;
        }

        var dialog = (AtkUnitBase*)DalamudServices.GameGUI.GetAddonByName("SynthesisSimpleDialog").Address;
        if (dialog != null && dialog->IsAddonAndNodesReady() && now >= nextThrottleAt)
        {
            var values = stackalloc AtkValue[3];
            values[0].SetInt(quickSynthBatchTarget);
            values[1].SetBool(quickSynthUseHQ);
            values[2].SetBool(true);
            dialog->FireCallback(3, values, true);
            nextThrottleAt = now + 600;
            return;
        }

        if (now - phaseEnteredAt > PHASE_SYNTH_OPEN_TIMEOUT)
            EnterPhase(RunnerPhase.OpenRecipeNote);
    }

    private void TickQuickSynthesizing()
    {
        var now = Environment.TickCount64;
        var addon = (AtkUnitBase*)DalamudServices.GameGUI.GetAddonByName("SynthesisSimple").Address;
        if (addon == null || !addon->IsVisible)
        {
            completedCount += quickSynthObservedCount;
            if (stopRequested || completedCount >= activeRequest!.Count)
                EnterPhase(RunnerPhase.ExitCrafting);
            else
                EnterPhase(RunnerPhase.PostCraftSettle);
            return;
        }

        if (addon->AtkValuesCount >= 5)
        {
            var current = (int)addon->AtkValues[3].UInt;
            var max = (int)addon->AtkValues[4].UInt;
            if (current > quickSynthObservedCount)
                quickSynthObservedCount = current;

            var wantQuit = stopRequested ||
                           activeRequest!.ShouldStopBeforeNextCraft?.Invoke() == true ||
                           (max > 0 && current >= max);
            if (wantQuit && !quickSynthQuitSent && now >= nextThrottleAt)
            {
                CraftNoteCommand.LeaveQuickSynthesis();
                quickSynthQuitSent = true;
                nextThrottleAt     = now + 600;
            }
        }
    }

    private void TickWaitSynthesisOpen()
    {
        var now = Environment.TickCount64;
        if (OmniCraftGameReader.IsSynthesisVisible())
        {
            synthOpenRetries = 0;
            EnterPhase(RunnerPhase.Synthesizing);
            return;
        }

        if (stopRequested)
        {
            EnterPhase(RunnerPhase.ExitCrafting);
            return;
        }

        if (now - phaseEnteredAt > PHASE_SYNTH_OPEN_TIMEOUT)
        {
            if (++synthOpenRetries <= 1)
            {
                EnterPhase(RunnerPhase.OpenRecipeNote);
                return;
            }

            FailAndExit("craft_start_unconfirmed");
        }
    }

    private void TickSynthesizing()
    {
        var now = Environment.TickCount64;
        var sighting = OmniCraftGameReader.ReadSynthesis(
            SirenCraftEngine.Instance.Data,
            resolvedGoal,
            resolvedSpecialist);

        if (sighting is null)
        {
            var steps = liveTracker.StepCount;
            liveTracker.Update(null);
            lastSynthOutcome = liveTracker.LastOutcome;
            totalSteps      += steps;
            EnterPhase(RunnerPhase.PostCraftSettle);
            return;
        }

        liveTracker.Update(sighting);
        if (liveTracker.ErrorMessage is { Length: > 0 } err)
        {
            FailAndExit(err);
            return;
        }

        if (liveTracker.Advice is { IsValid: true } currentAdvice)
            lastChance = currentAdvice.Chance;

        autoPilot.IntervalMs = Math.Clamp(
            defaults.ActionDelayMs,
            OmniCraftDefaults.MIN_ACTION_DELAY_MS,
            OmniCraftDefaults.MAX_ACTION_DELAY_MS);
        var next = autoPilot.Next(liveTracker, now, OmniCraftGameReader.IsActionUsable);
        if (autoPilot.StoppedReason is { Length: > 0 } stopReason)
        {
            FailAndExit(stopReason);
            return;
        }

        if (next is { IsValid: true })
            OmniCraftGameReader.UseCraftAction(next.ActionID);
    }

    private void TickPostCraftSettle()
    {
        var now = Environment.TickCount64;
        if (DalamudServices.Condition[ConditionFlag.ExecutingCraftingAction] ||
            OmniCraftGameReader.IsSynthesisVisible() ||
            OmniCraftGameReader.IsSynthesisSimpleVisible())
        {
            phaseEnteredAt = now;
            return;
        }

        if (now - phaseEnteredAt < PHASE_POST_CRAFT_SETTLE_MS)
            return;

        if (activeRequest!.RequireHQ)
        {
            var currentHQ = OmniCraftGameReader.CountInventoryItem(activeRecipe!.ItemID, hqOnly: true);
            if (currentHQ <= preCraftHQCount && lastSynthOutcome == CraftOutcome.Completed &&
                now - phaseEnteredAt < PHASE_HQ_VERIFY_WAIT_MS)
            {
                return;
            }

            if (currentHQ > preCraftHQCount)
            {
                completedCount++;
                consecutiveFailures = 0;
            }
            else
            {
                failedCount++;
                consecutiveFailures++;
                if (consecutiveFailures >= MAX_CONSECUTIVE_FAILURES)
                {
                    FailAndExit("craft_hq_failed");
                    return;
                }
            }
        }
        else if (lastSynthOutcome is CraftOutcome.Broken or CraftOutcome.BelowRequirement)
        {
            failedCount++;
            consecutiveFailures++;
            if (consecutiveFailures >= MAX_CONSECUTIVE_FAILURES)
            {
                FailAndExit("craft_consecutive_failures");
                return;
            }
        }
        else
        {
            completedCount++;
            consecutiveFailures = 0;
        }

        BeginCycleCheck();
    }

    private void TickExitCrafting()
    {
        var now = Environment.TickCount64;
        if (OmniCraftGameReader.IsSynthesisVisible())
        {
            // 中途请求停止时先打完当前一炉，避免半途退炉浪费材料。
            TickSynthesizing();
            return;
        }

        if (!IsInCraftingPosture() && GetRecipeNoteAddon() == null)
        {
            CompleteSessionAndReset();
            return;
        }

        TryCloseRecipeNoteThrottled(now);
        if (now - phaseEnteredAt > PHASE_EXIT_TIMEOUT)
            CompleteSessionAndReset();
    }

    private bool ApplyOptimalIngredients
    (
        RecipeNote.RecipeEntry* selected,
        OmniCraftRequest        request,
        RecipeMetadata          recipe
    )
    {
        var slotCount = selected->Ingredients.Length;
        Span<int> nqAvail = stackalloc int[slotCount];
        Span<int> hqAvail = stackalloc int[slotCount];
        Span<int> required = stackalloc int[slotCount];
        Span<int> hqAlloc = stackalloc int[slotCount];

        for (var i = 0; i < slotCount; i++)
        {
            ref var ing = ref selected->Ingredients[i];
            if (ing.ItemId == 0 || ing.Amount == 0)
                continue;

            required[i] = ing.Amount;
            nqAvail[i]  = OmniCraftGameReader.CountInventoryItem(ing.ItemId, hqOnly: false);
            hqAvail[i]  = OmniCraftGameReader.CountInventoryItem(ing.ItemId, hqOnly: true);
            if (nqAvail[i] + hqAvail[i] < ing.Amount)
                return false;

            hqAlloc[i] = Math.Max(0, ing.Amount - nqAvail[i]);
        }

        var wantsQuality = resolvedGoal != CraftGoal.Finish &&
                           (request.RequireHQ || recipe.CanHQ || recipe.Collectable || recipe.RequiredQuality > 0);
        if (wantsQuality && recipe.MaterialFactor > 0)
        {
            if (resolvedHQPolicy == CraftHQMaterialPolicy.MaximizeHQ)
            {
                for (var i = 0; i < slotCount; i++)
                    hqAlloc[i] = Math.Min(required[i], hqAvail[i]);
            }
            else if (resolvedHQPolicy == CraftHQMaterialPolicy.AutoMinimal)
            {
                OptimizeMinimalHQAllocation(selected, request, recipe, hqAvail, required, hqAlloc);
            }
        }

        for (var i = 0; i < slotCount; i++)
        {
            ref var ing = ref selected->Ingredients[i];
            if (ing.ItemId == 0 || ing.Amount == 0)
                continue;
            ing.HQCount = (byte)hqAlloc[i];
            ing.NQCount = (byte)(ing.Amount - hqAlloc[i]);
        }

        return true;
    }

    private void OptimizeMinimalHQAllocation
    (
        RecipeNote.RecipeEntry* selected,
        OmniCraftRequest        request,
        RecipeMetadata          recipe,
        ReadOnlySpan<int>       hqAvail,
        ReadOnlySpan<int>       required,
        Span<int>               hqAlloc
    )
    {
        var engine = SirenCraftEngine.Instance;
        var who = OmniCraftGameReader.ReadCrafterRequest(engine.Data, recipe.ID, resolvedGoal);
        if (!engine.TryPrepare(who, out var prepared))
            return;

        var delineations = OmniCraftGameReader.MayUseDelineations(engine.Data, recipe.ID, resolvedSpecialist)
            ? OmniCraftGameReader.GetDelineationCount()
            : 0;

        var targetChance = request.RequireHQ ? 0.99f : 0.98f;
        var maxQuality = prepared.Spec.MaxQuality;
        var recipeHQBuffer = new int[recipe.Ingredients.Length];

        void SyncRecipeHQ(ReadOnlySpan<int> slotHQ)
        {
            Array.Clear(recipeHQBuffer);
            for (var s = 0; s < selected->Ingredients.Length; s++)
            {
                var itemID = selected->Ingredients[s].ItemId;
                if (itemID == 0 || slotHQ[s] <= 0)
                    continue;
                for (var r = 0; r < recipe.Ingredients.Length; r++)
                {
                    if (recipe.Ingredients[r].ItemID == itemID)
                    {
                        recipeHQBuffer[r] = slotHQ[s];
                        break;
                    }
                }
            }
        }

        SyncRecipeHQ(hqAlloc);
        var initQuality = CraftSimulator.InitialQuality(recipe, maxQuality, recipeHQBuffer);
        if (engine.EvaluateOpeningChance(who, initQuality, delineations) >= targetChance)
            return;

        var candidates = new List<(int Slot, int ItemLevel)>(selected->Ingredients.Length);
        for (var i = 0; i < selected->Ingredients.Length; i++)
        {
            var itemID = selected->Ingredients[i].ItemId;
            if (itemID == 0 || hqAvail[i] <= hqAlloc[i])
                continue;
            var ilvl = 0;
            for (var r = 0; r < recipe.Ingredients.Length; r++)
            {
                if (recipe.Ingredients[r].ItemID == itemID && recipe.Ingredients[r].CanBeHQ)
                {
                    ilvl = recipe.Ingredients[r].ItemLevel;
                    break;
                }
            }

            if (ilvl > 0)
                candidates.Add((i, ilvl));
        }

        candidates.Sort(static (a, b) => b.ItemLevel.CompareTo(a.ItemLevel));
        foreach (var (slot, _) in candidates)
        {
            var limit = Math.Min(required[slot], hqAvail[slot]);
            while (hqAlloc[slot] < limit)
            {
                hqAlloc[slot]++;
                SyncRecipeHQ(hqAlloc);
                initQuality = CraftSimulator.InitialQuality(recipe, maxQuality, recipeHQBuffer);
                if (engine.EvaluateOpeningChance(who, initQuality, delineations) >= targetChance)
                    return;
            }
        }
    }

    private static bool TryValidateSolverPreconditions
    (
        OmniCraftRequest      request,
        RecipeMetadata        recipe,
        CraftGoal             goal,
        CraftHQMaterialPolicy hqPolicy,
        CraftSpecialistPolicy specialistPolicy,
        out string            error
    )
    {
        error = string.Empty;
        var engine = SirenCraftEngine.Instance;
        var who = OmniCraftGameReader.ReadCrafterRequest(engine.Data, recipe.ID, goal);
        if (who.Craftsmanship < recipe.RequiredCraftsmanship || who.Control < recipe.RequiredControl)
        {
            error = "craft_stats_insufficient";
            return false;
        }

        if (recipe.SpecialistOnly && !who.Specialist)
        {
            error = "craft_specialist_required";
            return false;
        }

        if (!engine.TryPrepare(who, out var prepared, out error))
            return false;

        var initQuality = ComputeBatchGuaranteedInitialQuality(recipe, prepared.Spec.MaxQuality, hqPolicy, request.Count);
        var delineations = OmniCraftGameReader.MayUseDelineations(engine.Data, recipe.ID, specialistPolicy)
            ? OmniCraftGameReader.GetDelineationCount()
            : 0;
        return engine.CanCompleteCraft(who, initQuality, delineations, request.RequireHQ, out error);
    }

    private static int ComputeBatchGuaranteedInitialQuality
    (
        RecipeMetadata        recipe,
        int                   maxQuality,
        CraftHQMaterialPolicy policy,
        int                   batchCount
    )
    {
        if (policy == CraftHQMaterialPolicy.PreferNQ || recipe.MaterialFactor <= 0 || maxQuality <= 0)
            return 0;

        var runs = Math.Max(1, batchCount);
        var hqCounts = new int[recipe.Ingredients.Length];
        for (var i = 0; i < recipe.Ingredients.Length; i++)
        {
            var ing = recipe.Ingredients[i];
            if (ing.ItemID == 0 || ing.Amount <= 0 || !ing.CanBeHQ)
                continue;

            var nq = OmniCraftGameReader.CountInventoryItem(ing.ItemID, hqOnly: false);
            var hq = OmniCraftGameReader.CountInventoryItem(ing.ItemID, hqOnly: true);
            var forcedHQPerCraft = Math.Max(0, ing.Amount - (nq / runs));
            var availableHQPerCraft = Math.Min(ing.Amount, hq / runs);
            hqCounts[i] = Math.Min(Math.Max(forcedHQPerCraft, availableHQPerCraft), Math.Min(ing.Amount, hq));
        }

        return CraftSimulator.InitialQuality(recipe, maxQuality, hqCounts);
    }

    private static bool HasIngredientsForOneCraft(RecipeMetadata recipe) =>
        CalculateMaxCraftable(recipe, out _) >= 1;

    private static int CalculateMaxCraftable(RecipeMetadata recipe, out bool requiresHQ)
    {
        requiresHQ = false;
        var maxCraftable = int.MaxValue;
        for (var i = 0; i < recipe.Ingredients.Length; i++)
        {
            var ing = recipe.Ingredients[i];
            if (ing.ItemID == 0 || ing.Amount <= 0)
                continue;

            var nq = OmniCraftGameReader.CountInventoryItem(ing.ItemID, hqOnly: false);
            var hq = OmniCraftGameReader.CountInventoryItem(ing.ItemID, hqOnly: true);
            var total = nq + hq;
            if (total < ing.Amount)
                return 0;
            if (nq < ing.Amount)
                requiresHQ = true;

            maxCraftable = Math.Min(maxCraftable, total / ing.Amount);
        }

        return maxCraftable == int.MaxValue ? 0 : maxCraftable;
    }

    private static bool HasSpaceForResult(RecipeMetadata recipe)
    {
        if (OmniCraftGameReader.GetEmptyBagSlots() > 0)
            return true;
        if (recipe.Collectable)
            return false;

        if (!LuminaGetter.TryGetRow<Item>(recipe.ItemID, out var item) || item.StackSize <= 1)
            return false;

        var manager = InventoryManager.Instance();
        if (manager == null)
            return false;

        InventoryType[] bags = [InventoryType.Inventory1, InventoryType.Inventory2, InventoryType.Inventory3, InventoryType.Inventory4];
        foreach (var type in bags)
        {
            var container = manager->GetInventoryContainer(type);
            if (container == null || !container->IsLoaded)
                continue;
            for (var i = 0; i < container->Size; i++)
            {
                var slot = container->GetInventorySlot(i);
                if (slot != null && slot->GetBaseItemId() == recipe.ItemID && slot->Quantity + recipe.AmountResult <= item.StackSize)
                    return true;
            }
        }

        return false;
    }

    private static bool TryEquipRequiredItem(uint itemID)
    {
        if (!LuminaGetter.TryGetRow<Item>(itemID, out var item) || !item.EquipSlotCategory.IsValid ||
            item.EquipSlotCategory.RowId == 0)
        {
            return false;
        }

        var (armoryContainer, targetSlot) = item.EquipSlotCategory.Value switch
        {
            { MainHand: > 0 }    => (InventoryType.ArmoryMainHand, (ushort)0),
            { OffHand: > 0 }     => (InventoryType.ArmoryOffHand, (ushort)1),
            { Head: > 0 }        => (InventoryType.ArmoryHead, (ushort)2),
            { Body: > 0 }        => (InventoryType.ArmoryBody, (ushort)3),
            { Gloves: > 0 }      => (InventoryType.ArmoryHands, (ushort)4),
            { Legs: > 0 }        => (InventoryType.ArmoryLegs, (ushort)6),
            { Feet: > 0 }        => (InventoryType.ArmoryFeets, (ushort)7),
            { Ears: > 0 }        => (InventoryType.ArmoryEar, (ushort)8),
            { Neck: > 0 }        => (InventoryType.ArmoryNeck, (ushort)9),
            { Wrists: > 0 }      => (InventoryType.ArmoryWrist, (ushort)10),
            { FingerR: > 0 }     => (InventoryType.ArmoryRings, (ushort)11),
            { FingerL: > 0 }     => (InventoryType.ArmoryRings, (ushort)12),
            { SoulCrystal: > 0 } => (InventoryType.ArmorySoulCrystal, (ushort)13),
            _                    => (InventoryType.Invalid, ushort.MaxValue)
        };
        if (armoryContainer == InventoryType.Invalid)
            return false;

        var manager = InventoryManager.Instance();
        if (manager == null)
            return false;

        InventoryType[] containers =
        [
            armoryContainer,
            InventoryType.Inventory1,
            InventoryType.Inventory2,
            InventoryType.Inventory3,
            InventoryType.Inventory4
        ];
        foreach (var type in containers)
        {
            var container = manager->GetInventoryContainer(type);
            if (container == null || !container->IsLoaded)
                continue;
            for (ushort i = 0; i < container->Size; i++)
            {
                var slot = container->GetInventorySlot(i);
                if (slot != null && slot->GetBaseItemId() == itemID)
                {
                    manager->MoveItemSlot(type, i, InventoryType.EquippedItems, targetSlot, true);
                    return true;
                }
            }
        }

        return false;
    }

    private static bool IsInCraftingPosture() =>
        DalamudServices.Condition[ConditionFlag.Crafting] ||
        DalamudServices.Condition[ConditionFlag.PreparingToCraft] ||
        DalamudServices.Condition[ConditionFlag.ExecutingCraftingAction];

    private static AtkUnitBase* GetRecipeNoteAddon()
    {
        var addon = (AtkUnitBase*)DalamudServices.GameGUI.GetAddonByName("RecipeNote").Address;
        return addon != null && addon->IsVisible ? addon : null;
    }

    private void TryCloseRecipeNoteThrottled(long now)
    {
        if (now < nextThrottleAt)
            return;

        var addon = GetRecipeNoteAddon();
        if (addon != null)
            FireIntCallback(addon, -1);

        var cosmic = (AtkUnitBase*)DalamudServices.GameGUI.GetAddonByName("WKSRecipeNotebook").Address;
        if (cosmic != null && cosmic->IsVisible)
            FireIntCallback(cosmic, -1);

        nextThrottleAt = now + ACTION_THROTTLE_MS;
    }

    private static void FireIntCallback(AtkUnitBase* addon, int value)
    {
        var v = new AtkValue();
        v.SetInt(value);
        addon->FireCallback(1, &v, true);
    }
}
