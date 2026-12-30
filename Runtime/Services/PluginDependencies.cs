using Dalamud.Plugin;
using OmenTools.Dalamud;
using TreeTools.Dalamud;
using OmniToolbox.UI;
using TreeTools.Automation.Combat;

namespace OmniToolbox.Host;

public static class PluginDependencies
{
    internal const string AE_ASSIST_PLUGIN = CombatPluginDependencies.AE_ASSIST_PLUGIN;
    internal const string PROME_ROTATION_PLUGIN = CombatPluginDependencies.PROME_ROTATION_PLUGIN;
    internal const string RSR_PLUGIN = CombatPluginDependencies.RSR_PLUGIN;
    internal const string LAZY_LOOT_PLUGIN = "LazyLoot";
    internal const string ROTATION_CONFLICT_KEY = "Requirements.Rotation.Conflict";
    internal const string AUTO_TALK_SKIP_REQUIRED_CODE = "autotalk_skip_required";
    internal const string AUTO_QUEST_ITEM_REQUIRED_CODE = "autoquest_item_required";
    internal const string BETTER_TELEPORT_MANAGEMENT_REQUIRED_CODE = "teleport_management_required";
    internal const string AUTO_REPAIR_REQUIRED_CODE = "autorepair_required";

    private static Func<bool>? autoTalkSkipEnabled;
    private static Func<bool>? autoQuestItemEnabled;
    private static Func<bool>? betterTeleportManagementEnabled;
    private static Func<bool>? autoRepairEnabled;

    internal static void SetAutoTalkSkipChecker(Func<bool>? checker) =>
        autoTalkSkipEnabled = checker;

    internal static void SetAutoQuestItemChecker(Func<bool>? checker) =>
        autoQuestItemEnabled = checker;

    internal static void SetBetterTeleportManagementChecker(Func<bool>? checker) =>
        betterTeleportManagementEnabled = checker;

    internal static void SetAutoRepairChecker(Func<bool>? checker) =>
        autoRepairEnabled = checker;

    // 兼容已发布云模块通过反射绑定该入口。
    public static bool IsAutoSwitchVnavmeshEnabled() => true;

    public static bool IsAutoTalkSkipEnabled() =>
        autoTalkSkipEnabled?.Invoke() == true;

    public static string? GetAutoTalkSkipFailure() =>
        IsAutoTalkSkipEnabled() ? null : AUTO_TALK_SKIP_REQUIRED_CODE;

    public static bool IsAutoQuestItemEnabled() =>
        autoQuestItemEnabled?.Invoke() == true;

    public static string? GetAutoQuestItemFailure() =>
        IsAutoQuestItemEnabled() ? null : AUTO_QUEST_ITEM_REQUIRED_CODE;

    public static bool IsBetterTeleportManagementEnabled() =>
        betterTeleportManagementEnabled?.Invoke() == true;

    public static string? GetBetterTeleportManagementFailure() =>
        IsBetterTeleportManagementEnabled() ? null : BETTER_TELEPORT_MANAGEMENT_REQUIRED_CODE;

    public static bool IsAutoRepairEnabled() =>
        autoRepairEnabled?.Invoke() == true;

    public static string? GetAutoRepairFailure() =>
        IsAutoRepairEnabled() ? null : AUTO_REPAIR_REQUIRED_CODE;

    public static string? GetAutomationPrerequisiteFailure
    (
        bool requireAutoTalkSkip             = false,
        bool requireAutoQuestItem            = false,
        bool requireBetterTeleportManagement = false,
        bool requireAutoRepair               = false
    ) =>
        (requireBetterTeleportManagement ? GetBetterTeleportManagementFailure() : null) ??
        (requireAutoTalkSkip ? GetAutoTalkSkipFailure() : null) ??
        (requireAutoQuestItem ? GetAutoQuestItemFailure() : null) ??
        (requireAutoRepair ? GetAutoRepairFailure() : null);

    public static bool IsAutomationPrerequisiteFailure(string? code) =>
        code is AUTO_TALK_SKIP_REQUIRED_CODE or AUTO_QUEST_ITEM_REQUIRED_CODE or
            BETTER_TELEPORT_MANAGEMENT_REQUIRED_CODE or AUTO_REPAIR_REQUIRED_CODE;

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
        if (!NavexNavigation.IsPluginEnabled())
            return "vnavmesh_unavailable";

        const string IS_READY = "Navex.Nav.IsReady";
        return DalamudServices.PluginInterface.GetIpcSubscriber<bool>(IS_READY).HasFunction
            ? null : $"navigation_ipc_unavailable:{IS_READY}";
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

    internal static CombatRotationProvider? GetRotationProvider(string internalName) =>
        CombatPluginDependencies.GetRotationProvider(internalName);

    internal static CombatRotationProvider? GetLoadedRotation(IEnumerable<IExposedPlugin> plugins, out bool conflict) =>
        CombatPluginDependencies.GetLoadedRotation(plugins, out conflict);

    internal static bool IsOriginalBossModEnabled(IEnumerable<IExposedPlugin> plugins) =>
        CombatPluginDependencies.IsOriginalBossModEnabled(plugins);

    public static bool IsBossModRebornEnabled() =>
        CombatPluginDependencies.IsBossModRebornEnabled(DalamudServices.PluginInterface.InstalledPlugins);
}
