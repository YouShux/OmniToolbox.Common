namespace OmniToolbox.Game.IPC;

public static class ArtisanIPC
{
    public const string PluginName = "Artisan";

    private const string IPC_IS_BUSY          = "Artisan.IsBusy";
    private const string IPC_CRAFT_ITEM       = "Artisan.CraftItem";
    private const string IPC_GET_STOP_REQUEST = "Artisan.GetStopRequest";
    private const string IPC_SET_STOP_REQUEST = "Artisan.SetStopRequest";

    public static bool IsPluginLoaded() =>
        PluginDependencies.IsLoaded(PluginName);

    public static string? GetAvailabilityFailure(bool requireCraftItem = true)
    {
        if (!IsPluginLoaded())
            return "artisan_unavailable";

        var pluginInterface = DalamudServices.PluginInterface;
        if (!pluginInterface.GetIpcSubscriber<bool>(IPC_IS_BUSY).HasFunction)
            return $"ipc_unavailable:{IPC_IS_BUSY}";
        if (requireCraftItem && !pluginInterface.GetIpcSubscriber<ushort, int, object>(IPC_CRAFT_ITEM).HasAction)
            return $"ipc_unavailable:{IPC_CRAFT_ITEM}";
        if (!pluginInterface.GetIpcSubscriber<bool>(IPC_GET_STOP_REQUEST).HasFunction)
            return $"ipc_unavailable:{IPC_GET_STOP_REQUEST}";
        if (!pluginInterface.GetIpcSubscriber<bool, object>(IPC_SET_STOP_REQUEST).HasAction)
            return $"ipc_unavailable:{IPC_SET_STOP_REQUEST}";
        return null;
    }

    public static bool IsAvailable(bool requireCraftItem = true) =>
        GetAvailabilityFailure(requireCraftItem) is null;

    public static bool TryGetIsBusy(out bool isBusy)
    {
        var subscriber = DalamudServices.PluginInterface.GetIpcSubscriber<bool>(IPC_IS_BUSY);
        if (!subscriber.HasFunction)
        {
            isBusy = false;
            return false;
        }

        isBusy = subscriber.InvokeFunc();
        return true;
    }

    public static bool IsBusy() =>
        TryGetIsBusy(out var isBusy) && isBusy;

    public static bool IsBusyOrUnknown() =>
        TryGetIsBusy(out var isBusy) ? isBusy : IsPluginLoaded();

    public static bool TryGetStopRequest(out bool stopRequested)
    {
        var subscriber = DalamudServices.PluginInterface.GetIpcSubscriber<bool>(IPC_GET_STOP_REQUEST);
        if (!subscriber.HasFunction)
        {
            stopRequested = false;
            return false;
        }

        stopRequested = subscriber.InvokeFunc();
        return true;
    }

    public static bool GetStopRequest() =>
        TryGetStopRequest(out var stopRequested) && stopRequested;

    public static bool TrySetStopRequest(bool value)
    {
        var subscriber = DalamudServices.PluginInterface.GetIpcSubscriber<bool, object>(IPC_SET_STOP_REQUEST);
        if (!subscriber.HasAction)
            return false;

        subscriber.InvokeAction(value);
        return true;
    }

    public static bool TryCraftItem
    (
        ushort recipeID,
        int    amount
    )
    {
        var subscriber = DalamudServices.PluginInterface.GetIpcSubscriber<ushort, int, object>(IPC_CRAFT_ITEM);
        if (!subscriber.HasAction)
            return false;

        subscriber.InvokeAction(recipeID, amount);
        return true;
    }

    public struct StopRequestState
    {
        public bool PreviousStop { get; private set; }
        public bool StopRequested { get; private set; }
        public bool ShouldRestore { get; private set; }

        public bool CaptureAndClear()
        {
            if (!TryGetStopRequest(out var previous) || !TrySetStopRequest(false))
                return false;

            PreviousStop  = previous;
            StopRequested = false;
            ShouldRestore = false;
            return true;
        }

        public bool RequestStop()
        {
            if (TryGetStopRequest(out var current) && !current && TrySetStopRequest(true))
                ShouldRestore = true;

            StopRequested = true;
            return ShouldRestore;
        }

        public void Restore()
        {
            if (ShouldRestore && TryGetStopRequest(out var current) && current)
                TrySetStopRequest(PreviousStop);

            ShouldRestore = false;
            StopRequested = false;
        }
    }
}
