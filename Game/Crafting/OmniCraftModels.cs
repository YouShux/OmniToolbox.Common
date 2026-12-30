using System.Globalization;
using System.Text.Json.Nodes;
using OmniToolbox.Game.Crafting.SirenCraft;
using OmniToolbox.Operations;

namespace OmniToolbox.Game.Crafting;

public enum CraftHQMaterialPolicy : byte
{
    AutoMinimal = 0,
    PreferNQ    = 1,
    MaximizeHQ  = 2
}

public enum CraftSpecialistPolicy : byte
{
    ExpertOnly = 0,
    Always     = 1,
    Never      = 2
}

public enum OmniCraftSessionOutcome : byte
{
    Succeeded = 0,
    Partial   = 1,
    Stopped   = 2,
    Failed    = 3
}

public sealed class OmniCraftDefaults
{
    public const int MIN_ACTION_DELAY_MS     = 0;
    public const int MAX_ACTION_DELAY_MS     = 1_000;
    public const int DEFAULT_ACTION_DELAY_MS = 500;

    public CraftGoal             DefaultGoal             { get; set; } = CraftGoal.Best;
    public CraftHQMaterialPolicy HQMaterialPolicy        { get; set; } = CraftHQMaterialPolicy.AutoMinimal;
    public CraftSpecialistPolicy SpecialistPolicy        { get; set; } = CraftSpecialistPolicy.ExpertOnly;
    public int                   ActionDelayMs           { get; set; } = DEFAULT_ACTION_DELAY_MS;
    public uint                  FoodItemID              { get; set; }
    public bool                  FoodIsHQ                { get; set; } = true;
    public uint                  PotionItemID            { get; set; }
    public bool                  PotionIsHQ              { get; set; } = true;
    public bool                  AutoTakeoverManualCraft { get; set; }
}

public sealed record OmniCraftRequest
{
    public required uint          RecipeID                  { get; init; }
    public int                    Count                     { get; init; } = 1;
    public CraftGoal?             Goal                      { get; init; }
    public bool                   RequireHQ                 { get; init; }
    public CraftHQMaterialPolicy? HQMaterialPolicy          { get; init; }
    public CraftSpecialistPolicy? SpecialistPolicy          { get; init; }
    public uint?                  FoodItemID                { get; init; }
    public bool?                  FoodIsHQ                  { get; init; }
    public uint?                  PotionItemID              { get; init; }
    public bool?                  PotionIsHQ                { get; init; }
    public string                 Owner                     { get; init; } = string.Empty;
    public Func<bool>?            ShouldStopBeforeNextCraft { get; init; }
}

public readonly record struct OmniCraftSnapshot
(
    bool   IsBusy,
    bool   IsStopping,
    bool   IsManualTakeover,
    string OperationID,
    string Owner,
    uint   RecipeID,
    uint   ResultItemID,
    string ItemName,
    int    CompletedCount,
    int    TargetCount,
    int    FailedCount,
    int    ProducedTotal,
    int    ProducedHQ,
    int    ProducedNQ,
    long   ElapsedMs,
    string LastError,
    float  LastChance,
    int    CurrentStep,
    bool   TargetHQ = false
)
{
    public JsonObject ToJSON() => new()
    {
        ["busy"]             = IsBusy,
        ["stopping"]         = IsStopping,
        ["manualTakeover"]   = IsManualTakeover,
        ["operationID"]      = string.IsNullOrEmpty(OperationID) ? null : OperationID,
        ["owner"]            = string.IsNullOrEmpty(Owner) ? null : Owner,
        ["recipeID"]         = RecipeID,
        ["resultItemID"]     = ResultItemID,
        ["itemName"]         = string.IsNullOrEmpty(ItemName) ? null : ItemName,
        ["completedCount"]   = CompletedCount,
        ["targetCount"]      = TargetCount,
        ["failedCount"]      = FailedCount,
        ["producedTotal"]    = ProducedTotal,
        ["producedHQ"]       = ProducedHQ,
        ["producedNQ"]       = ProducedNQ,
        ["elapsedMs"]        = ElapsedMs,
        ["error"]            = string.IsNullOrEmpty(LastError) ? null : LastError,
        ["chance"]           = MathF.Round(LastChance, 4),
        ["currentStep"]      = CurrentStep,
        ["targetHQ"]         = TargetHQ
    };
}

public sealed record OmniCraftResult
(
    string                  SessionID,
    string                  OperationID,
    string                  Owner,
    ulong                   CharacterContentID,
    uint                    RecipeID,
    uint                    ResultItemID,
    string                  ItemName,
    int                     AmountPerCraft,
    int                     TargetCount,
    int                     CompletedCrafts,
    int                     FailedCrafts,
    int                     ProducedTotal,
    int                     ProducedHQ,
    int                     ProducedNQ,
    DateTimeOffset          StartedAtUTC,
    DateTimeOffset          CompletedAtUTC,
    long                    ElapsedMs,
    int                     TotalSteps,
    bool                    UsedQuickSynthesis,
    bool                    ManualTakeover,
    CraftGoal               Goal,
    CraftHQMaterialPolicy   HQMaterialPolicy,
    OmniCraftSessionOutcome Outcome,
    string                  ErrorCode
)
{
    public JsonObject ToJSON() => new()
    {
        ["sessionID"]          = SessionID,
        ["operationID"]        = string.IsNullOrEmpty(OperationID) ? null : OperationID,
        ["owner"]              = string.IsNullOrEmpty(Owner) ? null : Owner,
        ["characterContentID"] = CharacterContentID.ToString(CultureInfo.InvariantCulture),
        ["recipeID"]           = RecipeID,
        ["resultItemID"]       = ResultItemID,
        ["itemName"]           = ItemName,
        ["amountPerCraft"]     = AmountPerCraft,
        ["targetCount"]        = TargetCount,
        ["completedCrafts"]    = CompletedCrafts,
        ["failedCrafts"]       = FailedCrafts,
        ["producedTotal"]      = ProducedTotal,
        ["producedHQ"]         = ProducedHQ,
        ["producedNQ"]         = ProducedNQ,
        ["startedAt"]          = StartedAtUTC.ToString("O", CultureInfo.InvariantCulture),
        ["completedAt"]        = CompletedAtUTC.ToString("O", CultureInfo.InvariantCulture),
        ["elapsedMs"]          = ElapsedMs,
        ["totalSteps"]         = TotalSteps,
        ["usedQuickSynthesis"] = UsedQuickSynthesis,
        ["manualTakeover"]     = ManualTakeover,
        ["goal"]               = Goal.ToString(),
        ["hqMaterialPolicy"]   = HQMaterialPolicy.ToString(),
        ["outcome"]            = Outcome.ToString(),
        ["error"]              = string.IsNullOrEmpty(ErrorCode) ? null : ErrorCode
    };
}

public readonly record struct CraftingConsumableOption
(
    uint   ItemID,
    uint   IconID,
    uint   ItemLevel,
    bool   IsHQ,
    int    Count,
    string Name,
    string StatSummary
);

public readonly record struct SelectedRecipeIngredientStatus
(
    uint   ItemID,
    string Name,
    int    Required,
    int    OwnedNQ,
    int    OwnedHQ
)
{
    public int OwnedTotal => OwnedNQ + OwnedHQ;
    public int Missing => Math.Max(0, Required - OwnedTotal);
}

public sealed record SelectedRecipeNoteInfo
(
    bool                             IsRecipeNoteVisible,
    bool                             IsSynthesisVisible,
    Vector2                          AddonPos,
    Vector2                          AddonSize,
    uint                             RecipeID,
    uint                             ResultItemID,
    uint                             IconID,
    string                           ItemName,
    int                              AmountResult,
    int                              MaxCraftable,
    bool                             CanHQ,
    bool                             CanQuickSynth,
    bool                             ExpertFlag,
    bool                             Collectable,
    bool                             RequiresJobSwitch,
    uint                             TargetClassJobID,
    SelectedRecipeIngredientStatus[] Ingredients
);

public interface IAutoCraftService : IOperationService
{
    bool IsAvailable { get; }

    bool IsBusy { get; }

    bool IsManualTakeoverEnabled { get; }

    OmniCraftSnapshot GetSnapshot();

    IReadOnlyList<OmniCraftResult> GetRecentResults(int maxCount = 50);

    OmniCraftResult? GetResultByOperation(string operationID);

    bool TryStart
    (
        OmniCraftRequest request,
        out string       operationID,
        out string       error
    );

    bool TryStartByItem
    (
        uint       itemID,
        int        count,
        bool       requireHQ,
        string     owner,
        out string operationID,
        out string error
    );

    bool RequestStop();

    event Action<OmniCraftResult>? SessionCompleted;
}
