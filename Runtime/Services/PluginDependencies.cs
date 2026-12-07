using Dalamud.Plugin;
using OmenTools.Dalamud;
using OmniToolbox.UI;
using TreeTools.Automation.Combat;

namespace OmniToolbox.Host;

public static class PluginDependencies
{
    internal const string AE_ASSIST_PLUGIN = "AEAssistV3";
    internal const string PROME_ROTATION_PLUGIN = "PromeRotation";
    internal const string RSR_PLUGIN = "RotationSolver";
    internal const string LAZY_LOOT_PLUGIN = "LazyLoot";
    internal const string ROTATION_CONFLICT_KEY = "Requirements.Rotation.Conflict";
    internal const string AUTO_SWITCH_VNAVMESH_REQUIRED_CODE = "autoswitch_vnavmesh_required";

    private static Func<bool>? autoSwitchVnavmeshEnabled;

    internal static void SetAutoSwitchVnavmeshChecker(Func<bool>? checker) =>
        autoSwitchVnavmeshEnabled = checker;

    [System.Reflection.Obfuscation(Feature = "renaming", Exclude = true)]
    public static bool IsAutoSwitchVnavmeshEnabled() =>
        autoSwitchVnavmeshEnabled?.Invoke() == true;

    public static string? GetAutoSwitchVnavmeshFailure() =>
        IsAutoSwitchVnavmeshEnabled() ? null : AUTO_SWITCH_VNAVMESH_REQUIRED_CODE;

    internal static bool IsLoaded(string internalName) =>
        DalamudServices.PluginInterface.InstalledPlugins.Any(plugin => plugin.IsLoaded &&
            string.Equals(plugin.InternalName, internalName, StringComparison.OrdinalIgnoreCase));

    internal static bool IsAutoDutyCN(IExposedPlugin plugin) =>
        string.Equals(plugin.InternalName, "AutoDuty", StringComparison.OrdinalIgnoreCase) &&
        string.Equals(plugin.Name, "AutoDuty CN", StringComparison.OrdinalIgnoreCase);

    public static bool IsAutoDutyCNEnabled() =>
        DalamudServices.PluginInterface.InstalledPlugins.Any(static plugin => plugin.IsLoaded && IsAutoDutyCN(plugin));

    internal static string? GetVnavmeshFailure()
    {
        if (!vnavmeshIPC.IsPluginEnabled())
        {
            if (DalamudServices.PluginInterface.InstalledPlugins.Any(static plugin =>
                    plugin.IsLoaded && IsOriginalVnavmesh(plugin)))
                return "vnavmesh_original_enabled";
            return "vnavmesh_unavailable";
        }
        const string isReady = "vnavmesh.Nav.IsReady";
        return DalamudServices.PluginInterface.GetIpcSubscriber<bool>(isReady).HasFunction
            ? null : $"navigation_ipc_unavailable:{isReady}";
    }

    internal static string? DescribeFailure(string failure)
    {
        if (failure.Length == 0) return null;
        var separator = failure.IndexOf(':');
        var code = separator < 0 ? failure : failure[..separator];
        var key = code switch
        {
            "rotation_conflict" => ROTATION_CONFLICT_KEY,
            "bossmod_original_enabled" => "Requirements.Warning.OriginalBossMod",
            "autopath_disabled" => "Common.Status.AutoPathDisabled",
            _ => $"Requirements.Failure.{code}"
        };
        if (!OmniLoc.TryGet(key, OmniLoc.CurrentLanguage, out var message)) return null;
        return separator < 0 ? message : string.Format(message, failure[(separator + 1)..]);
    }

    internal static CombatRotationProvider? GetRotationProvider(string internalName) => internalName switch
    {
        AE_ASSIST_PLUGIN => CombatRotationProvider.AEAssist,
        PROME_ROTATION_PLUGIN => CombatRotationProvider.PromeRotation,
        RSR_PLUGIN => CombatRotationProvider.RotationSolverReborn,
        _ => null
    };

    internal static CombatRotationProvider? GetLoadedRotation(IEnumerable<IExposedPlugin> plugins, out bool conflict)
    {
        conflict = false;
        CombatRotationProvider? loaded = null;
        foreach (var plugin in plugins)
        {
            if (!plugin.IsLoaded || GetRotationProvider(plugin.InternalName) is not { } provider)
                continue;
            if (loaded is { } previous && previous != provider)
            {
                conflict = true;
                return null;
            }
            loaded = provider;
        }
        return loaded;
    }

    public static bool IsVnavmeshCN(IExposedPlugin plugin) =>
        string.Equals(plugin.InternalName, vnavmeshIPC.INTERNAL_NAME, StringComparison.OrdinalIgnoreCase) &&
        (string.Equals(plugin.Name, "vnavmesh CN", StringComparison.OrdinalIgnoreCase) ||
         plugin.Manifest.Author.Contains("AtmoOmen", StringComparison.OrdinalIgnoreCase));

    public static bool IsOriginalVnavmesh(IExposedPlugin plugin) =>
        string.Equals(plugin.InternalName, vnavmeshIPC.INTERNAL_NAME, StringComparison.OrdinalIgnoreCase) &&
        !IsVnavmeshCN(plugin);

    internal static bool IsOriginalBossModEnabled(IEnumerable<IExposedPlugin> plugins) =>
        plugins.Any(static plugin => plugin.IsLoaded &&
            string.Equals(plugin.InternalName, BossModIPC.INTERNAL_NAME, StringComparison.OrdinalIgnoreCase));

    public static bool IsBossModRebornEnabled()
    {
        var plugins = DalamudServices.PluginInterface.InstalledPlugins;
        return !IsOriginalBossModEnabled(plugins) &&
               plugins.Any(static plugin => plugin.IsLoaded &&
                   string.Equals(plugin.InternalName, BossModIPC.REBORN_INTERNAL_NAME, StringComparison.OrdinalIgnoreCase));
    }
}
