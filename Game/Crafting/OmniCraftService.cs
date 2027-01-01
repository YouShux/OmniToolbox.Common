using OmniToolbox.Equipment;
using OmniToolbox.Game.Crafting.SirenCraft;
using OmniToolbox.Operations;

namespace OmniToolbox.Game.Crafting;

public static class OmniCraftService
{
    private const int MAX_RECENT_RESULTS = 50;
    private const int MAX_OP_RESULTS     = 128;

    private static readonly object                              HistoryLock        = new();
    private static readonly LinkedList<OmniCraftResult>         RecentHistory      = new();
    private static readonly Dictionary<string, OmniCraftResult> ResultsByOperation = new(StringComparer.Ordinal);
    private static readonly Queue<string>                       ResultOpOrder      = new();

    private static OmniCraftRunner?                  current;
    private static Func<IAutoRepairService?>?        autoRepairProvider;
    private static Func<IMateriaExtractionService?>? materiaExtractionProvider;
    private static bool                              manualTakeoverEnabled;

    public static OmniCraftDefaults Defaults { get; } = new();

    public static OmniCraftRunner Current
    {
        get
        {
            if (current is not null)
                return current;

            current = new OmniCraftRunner(Defaults);
            current.AttachMaintenanceServices(autoRepairProvider, materiaExtractionProvider);
            current.SetManualTakeoverEnabled(manualTakeoverEnabled);
            current.OperationChanged += OnRunnerOperationChanged;
            current.SessionCompleted += OnRunnerSessionCompleted;
            return current;
        }
    }

    public static bool IsBusy => current?.IsBusy == true;

    public static bool IsYieldingToMaintenance => current?.IsYieldingToMaintenance == true;

    public static bool IsAvailable => !DalamudServices.IsUnloading;

    public static bool IsManualTakeoverEnabled => manualTakeoverEnabled;

    public static OperationSnapshot? LatestOperation => current?.LatestOperation;

    public static event Action<OperationSnapshot>? OperationChanged;

    public static event Action<OmniCraftResult>? SessionCompleted;

    public static void AttachMaintenanceServices
    (
        Func<IAutoRepairService?>?        repairProvider,
        Func<IMateriaExtractionService?>? extractionProvider
    )
    {
        autoRepairProvider        = repairProvider;
        materiaExtractionProvider = extractionProvider;
        current?.AttachMaintenanceServices(repairProvider, extractionProvider);
    }

    public static void SetManualTakeoverEnabled(bool enabled)
    {
        manualTakeoverEnabled            = enabled;
        Defaults.AutoTakeoverManualCraft = enabled;
        if (enabled)
            Current.SetManualTakeoverEnabled(true);
        else
            current?.SetManualTakeoverEnabled(false);
    }

    public static OmniCraftSnapshot GetSnapshot() =>
        current is not null
            ? current.GetSnapshot()
            : new OmniCraftSnapshot(
                false,
                false,
                false,
                string.Empty,
                string.Empty,
                0,
                0,
                string.Empty,
                0,
                0,
                0,
                0,
                0,
                0,
                0,
                string.Empty,
                0f,
                0);

    public static OperationSnapshot? GetOperation(string operationID) =>
        current?.GetOperation(operationID);

    public static OmniCraftResult? GetResultByOperation(string operationID)
    {
        if (string.IsNullOrEmpty(operationID))
            return null;
        lock (HistoryLock)
            return ResultsByOperation.GetValueOrDefault(operationID);
    }

    public static IReadOnlyList<OmniCraftResult> GetRecentResults(int maxCount = MAX_RECENT_RESULTS)
    {
        var limit = Math.Clamp(maxCount, 1, MAX_RECENT_RESULTS);
        lock (HistoryLock)
        {
            var count = Math.Min(limit, RecentHistory.Count);
            if (count == 0)
                return [];

            var list = new List<OmniCraftResult>(count);
            var node = RecentHistory.First;
            while (node is not null && list.Count < count)
            {
                list.Add(node.Value);
                node = node.Next;
            }

            return list;
        }
    }

    public static bool TryStart(OmniCraftRequest request, out string error) =>
        Current.TryStart(request, out _, out error);

    public static bool TryStart
    (
        OmniCraftRequest request,
        out string       operationID,
        out string       error
    ) => Current.TryStart(request, out operationID, out error);

    public static bool TryStartByItem
    (
        uint       itemID,
        int        count,
        bool       requireHQ,
        string     owner,
        out string operationID,
        out string error
    )
    {
        operationID = string.Empty;
        if (!OmniCraftGameReader.TryFindRecipeForItem(itemID, out var recipeID))
        {
            error = "recipe_unavailable";
            return false;
        }

        return Current.TryStart(new OmniCraftRequest
        {
            RecipeID  = recipeID,
            Count     = Math.Max(1, count),
            Goal      = requireHQ ? CraftGoal.Top : null,
            RequireHQ = requireHQ,
            Owner     = owner
        }, out operationID, out error);
    }

    public static bool RequestStop()
    {
        if (current is not { IsBusy: true })
            return false;
        current.RequestStop();
        return true;
    }

    public static bool CancelOperation(string operationID) =>
        current?.CancelOperation(operationID) == true;

    public static bool Interrupt()
    {
        if (current is not { IsBusy: true })
            return false;
        current.RequestStop();
        return true;
    }

    public static bool TryReadSelectedRecipeNote(out SelectedRecipeNoteInfo info) =>
        OmniCraftGameReader.TryReadSelectedRecipeNote(SirenCraftEngine.Instance.Data, out info);

    public static List<CraftingConsumableOption> ListInventoryCraftingConsumables(bool isPotion) =>
        OmniCraftGameReader.ListInventoryCraftingConsumables(isPotion);

    public static string GetItemName(uint itemID) =>
        OmniCraftGameReader.GetItemName(itemID);

    public static uint GetItemIconID(uint itemID) =>
        OmniCraftGameReader.GetItemIconID(itemID);

    public static bool TryFindRecipeForItem(uint itemID, out uint recipeID) =>
        OmniCraftGameReader.TryFindRecipeForItem(itemID, out recipeID);

    public static int GetMaxCraftable(uint recipeID) =>
        OmniCraftGameReader.GetMaxCraftable(recipeID);

    public static bool TryEvaluateRecipePreview
    (
        int                   recipeID,
        CraftGoal             goal,
        CraftHQMaterialPolicy hqPolicy,
        CraftSpecialistPolicy specialistPolicy,
        out float             chance,
        out bool              statsSufficient
    ) => Current.TryEvaluateRecipePreview(recipeID, goal, hqPolicy, specialistPolicy, out chance, out statsSufficient);

    public static void Shutdown()
    {
        autoRepairProvider        = null;
        materiaExtractionProvider = null;
        manualTakeoverEnabled     = false;
        if (current is null)
            return;
        current.OperationChanged -= OnRunnerOperationChanged;
        current.SessionCompleted -= OnRunnerSessionCompleted;
        current.Dispose();
        current = null;
    }

    private static void OnRunnerOperationChanged(OperationSnapshot snapshot) =>
        OperationChanged?.Invoke(snapshot);

    private static void OnRunnerSessionCompleted(OmniCraftResult result)
    {
        lock (HistoryLock)
        {
            RecentHistory.AddFirst(result);
            while (RecentHistory.Count > MAX_RECENT_RESULTS)
                RecentHistory.RemoveLast();

            if (!string.IsNullOrEmpty(result.OperationID))
            {
                ResultsByOperation[result.OperationID] = result;
                ResultOpOrder.Enqueue(result.OperationID);
                while (ResultOpOrder.Count > MAX_OP_RESULTS)
                    ResultsByOperation.Remove(ResultOpOrder.Dequeue());
            }
        }

        SessionCompleted?.Invoke(result);
    }
}
