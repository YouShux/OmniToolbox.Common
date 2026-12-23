using System.IO;
using System.IO.Compression;
using System.Text;
using Newtonsoft.Json;

namespace OmniToolbox.Game.IPC;

/// <summary>
///     AutoHook v6 IPC 桥接（对应 InitialDet/AutoHook AutoHookIPC.cs 与 AH4_ 匿名预设压缩格式）。
/// </summary>
public static class AutoHookIPC
{
    public const string PluginName = "AutoHook";

    public const uint ActionCast        = 289;
    public const uint ActionQuit        = 299;
    public const uint ActionHookNormal  = 296;
    public const uint ActionPrecisionHS = 4179;
    public const uint ActionPowerfulHS  = 4103;
    public const int  AllBaitsID        = -1;

    private const string EXPORT_PREFIX_V4            = "AH4_";
    private const string IPC_SET_PLUGIN_STATE        = "AutoHook.SetPluginState";
    private const string IPC_GET_PLUGIN_STATE        = "AutoHook.GetPluginState";
    private const string IPC_GET_AUTO_START          = "AutoHook.GetAutoStartFishing";
    private const string IPC_SET_AUTO_START          = "AutoHook.SetAutoStartFishing";
    private const string IPC_CREATE_ANON_PRESET      = "AutoHook.CreateAndSelectAnonymousPreset";
    private const string IPC_DELETE_ALL_ANON_PRESETS = "AutoHook.DeleteAllAnonymousPresets";
    private const string IPC_SWAP_BAIT_BY_ID         = "AutoHook.SwapBaitById";

    public static bool IsPluginLoaded() =>
        PluginDependencies.IsLoaded(PluginName);

    public static string? GetAvailabilityFailure()
    {
        if (!IsPluginLoaded())
            return "autohook_unavailable";

        var pi = DalamudServices.PluginInterface;
        if (!pi.GetIpcSubscriber<bool>(IPC_GET_PLUGIN_STATE).HasFunction)
            return $"ipc_unavailable:{IPC_GET_PLUGIN_STATE}";
        if (!pi.GetIpcSubscriber<bool, object>(IPC_SET_PLUGIN_STATE).HasAction)
            return $"ipc_unavailable:{IPC_SET_PLUGIN_STATE}";
        if (!pi.GetIpcSubscriber<string, object>(IPC_CREATE_ANON_PRESET).HasAction)
            return $"ipc_unavailable:{IPC_CREATE_ANON_PRESET}";
        return null;
    }

    public static bool IsAvailable() =>
        GetAvailabilityFailure() is null;

    public static bool TryGetPluginState(out bool enabled)
    {
        var sub = DalamudServices.PluginInterface.GetIpcSubscriber<bool>(IPC_GET_PLUGIN_STATE);
        if (!sub.HasFunction)
        {
            enabled = false;
            return false;
        }

        enabled = sub.InvokeFunc();
        return true;
    }

    public static bool TrySetPluginState(bool enabled)
    {
        var sub = DalamudServices.PluginInterface.GetIpcSubscriber<bool, object>(IPC_SET_PLUGIN_STATE);
        if (!sub.HasAction)
            return false;

        sub.InvokeAction(enabled);
        return true;
    }

    public static bool TryGetAutoStartFishing(out bool enabled)
    {
        var sub = DalamudServices.PluginInterface.GetIpcSubscriber<bool>(IPC_GET_AUTO_START);
        if (!sub.HasFunction)
        {
            enabled = false;
            return false;
        }

        enabled = sub.InvokeFunc();
        return true;
    }

    public static bool TrySetAutoStartFishing(bool enabled)
    {
        var sub = DalamudServices.PluginInterface.GetIpcSubscriber<bool, object>(IPC_SET_AUTO_START);
        if (!sub.HasAction)
            return false;

        sub.InvokeAction(enabled);
        return true;
    }

    public static bool TryCreateAndSelectAnonymousPreset(string encodedPreset)
    {
        if (string.IsNullOrWhiteSpace(encodedPreset))
            return false;

        var sub = DalamudServices.PluginInterface.GetIpcSubscriber<string, object>(IPC_CREATE_ANON_PRESET);
        if (!sub.HasAction)
            return false;

        sub.InvokeAction(encodedPreset);
        return true;
    }

    public static bool TryDeleteAllAnonymousPresets()
    {
        var sub = DalamudServices.PluginInterface.GetIpcSubscriber<object>(IPC_DELETE_ALL_ANON_PRESETS);
        if (!sub.HasAction)
            return false;

        sub.InvokeAction();
        return true;
    }

    public static bool TrySwapBaitByID(uint baitItemID)
    {
        if (baitItemID == 0)
            return false;

        var sub = DalamudServices.PluginInterface.GetIpcSubscriber<uint, bool>(IPC_SWAP_BAIT_BY_ID);
        if (!sub.HasFunction)
            return false;

        return sub.InvokeFunc(baitItemID);
    }

    /// <summary>
    ///     构造符合 AutoHook v6 <c>CustomPresetConfig</c> 结构的 <c>AH4_</c> 匿名预设字符串（GZip + Base64）。
    /// </summary>
    public static string BuildAnonymousPreset
    (
        string presetName,
        int    baitItemID        = AllBaitsID,
        bool   enableWeak        = true,
        bool   enableStrong      = true,
        bool   enableLegendary   = true,
        uint   weakHookType      = ActionPrecisionHS,
        uint   strongHookType    = ActionPowerfulHS,
        uint   legendaryHookType = ActionPowerfulHS
    )
    {
        var payload = new
        {
            PresetName = presetName,
            ListOfBaits = new object[]
            {
                new
                {
                    Enabled  = true,
                    BaitFish = new { Id = baitItemID },
                    NormalHook = new
                    {
                        RequiredStatus    = 0u,
                        PatienceWeak      = new { HooksetEnabled = enableWeak, HooksetType = weakHookType },
                        PatienceStrong    = new { HooksetEnabled = enableStrong, HooksetType = strongHookType },
                        PatienceLegendary = new { HooksetEnabled = enableLegendary, HooksetType = legendaryHookType }
                    }
                }
            },
            AutoCastsCfg = new
            {
                EnableAll = true,
                CastLine  = new { Enabled = true }
            }
        };

        var json = JsonConvert.SerializeObject(payload);
        var bytes = Encoding.UTF8.GetBytes(json);
        using var ms = new MemoryStream();
        using (var gs = new GZipStream(ms, CompressionMode.Compress, leaveOpen: true))
            gs.Write(bytes, 0, bytes.Length);

        return EXPORT_PREFIX_V4 + Convert.ToBase64String(ms.ToArray());
    }

    public struct FishingSessionState
    {
        public bool PreviousPluginEnabled    { get; private set; }
        public bool PreviousAutoStartEnabled { get; private set; }
        public bool HasAutoStartState        { get; private set; }
        public bool Active                   { get; private set; }

        public bool Begin(string presetPayload, uint baitItemID)
        {
            if (!TryGetPluginState(out var prevEnabled))
                return false;

            PreviousPluginEnabled    = prevEnabled;
            HasAutoStartState        = TryGetAutoStartFishing(out var prevAutoStart);
            PreviousAutoStartEnabled = prevAutoStart;

            if (baitItemID != 0)
                TrySwapBaitByID(baitItemID);

            TryDeleteAllAnonymousPresets();
            if (!TryCreateAndSelectAnonymousPreset(presetPayload))
                return false;

            if (HasAutoStartState)
                TrySetAutoStartFishing(true);

            if (!TrySetPluginState(true))
                return false;

            Active = true;
            return true;
        }

        public void End()
        {
            if (!Active)
                return;

            Active = false;
            TryDeleteAllAnonymousPresets();
            if (HasAutoStartState)
                TrySetAutoStartFishing(PreviousAutoStartEnabled);
            TrySetPluginState(PreviousPluginEnabled);
        }
    }
}
