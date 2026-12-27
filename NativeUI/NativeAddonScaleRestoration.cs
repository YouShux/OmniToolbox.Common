using System.Collections;
using System.IO;
using System.Reflection;
using AddonToolkit;
using AddonToolkit.BaseTypes;
using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Game.Addon.Lifecycle.AddonArgTypes;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace OmniToolbox.NativeUI;

public sealed class NativeAddonScaleRestoration : IDisposable
{
    private static readonly FieldInfo?               AddonConfigFileField   =
        typeof(AddonToolkitLibrary).GetField("AddonConfigFile", BindingFlags.Static | BindingFlags.NonPublic);
    private static readonly PropertyInfo?            CreatedAddonsProperty  =
        typeof(NativeAddon).GetProperty("CreatedAddons", BindingFlags.Static | BindingFlags.NonPublic);
    private static readonly Func<NativeAddon, bool>? IsOverlayAddonGetter   =
        typeof(NativeAddon).GetProperty("IsOverlayAddon", BindingFlags.Instance | BindingFlags.NonPublic)
            ?.GetMethod?.CreateDelegate<Func<NativeAddon, bool>>();

    private readonly IDictionary              addonConfigs;
    private readonly FieldInfo                scaleField;
    private readonly IEnumerable<NativeAddon> nativeAddons;
    private readonly IAddonLifecycle          addonLifecycle;
    private readonly Func<string, bool>       ownsAddon;
    private bool                              disposed;

    private NativeAddonScaleRestoration
    (
        IDictionary              addonConfigs,
        FieldInfo                scaleField,
        IEnumerable<NativeAddon> nativeAddons,
        IAddonLifecycle          addonLifecycle,
        Func<string, bool>       ownsAddon
    )
    {
        this.addonConfigs   = addonConfigs;
        this.scaleField     = scaleField;
        this.nativeAddons   = nativeAddons;
        this.addonLifecycle = addonLifecycle;
        this.ownsAddon      = ownsAddon;
        addonLifecycle.RegisterListener(AddonEvent.PreSetup, OnPreSetup);
        try
        {
            addonLifecycle.RegisterListener(AddonEvent.PostSetup, OnPostSetup);
        }
        catch
        {
            addonLifecycle.UnregisterListener(OnPreSetup);
            throw;
        }
    }

    /// <summary>在 AddonToolkit 读取配置前，将旧版 KamiToolKit 子目录中的窗口位置/缩放配置迁至插件配置根目录并清理残留。</summary>
    public static void MigrateLegacyConfigFile(string pluginConfigDirectory)
    {
        if (string.IsNullOrWhiteSpace(pluginConfigDirectory))
            return;

        var targetPath = Path.Combine(pluginConfigDirectory, "addonconfig.json");
        var legacyDirectory = Path.Combine(pluginConfigDirectory, "KamiToolKit");
        var legacyPath = Path.Combine(legacyDirectory, "addonconfig.json");
        if (!File.Exists(legacyPath))
            return;

        try
        {
            Directory.CreateDirectory(pluginConfigDirectory);
            if (!File.Exists(targetPath))
                File.Move(legacyPath, targetPath);
            else
                File.Delete(legacyPath);

            if (Directory.Exists(legacyDirectory) &&
                (File.GetAttributes(legacyDirectory) & FileAttributes.ReparsePoint) == 0 &&
                !Directory.EnumerateFileSystemEntries(legacyDirectory).Any())
                Directory.Delete(legacyDirectory);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    public static NativeAddonScaleRestoration? Create
    (
        IAddonLifecycle    addonLifecycle,
        Func<string, bool> ownsAddon,
        Action<Exception>? errorReporter = null
    )
    {
        ArgumentNullException.ThrowIfNull(addonLifecycle);
        ArgumentNullException.ThrowIfNull(ownsAddon);
        try
        {
            var configFileField = AddonConfigFileField
                                  ?? throw new MissingFieldException(typeof(AddonToolkitLibrary).FullName, "AddonConfigFile");
            var configFile = configFileField.GetValue(null)
                             ?? throw new InvalidOperationException("AddonToolkit 窗口配置尚未初始化。");
            var configsField = configFile.GetType().GetField("AddonConfigs")
                               ?? throw new MissingFieldException(configFile.GetType().FullName, "AddonConfigs");
            var configs = configsField.GetValue(configFile) as IDictionary
                          ?? throw new InvalidOperationException("AddonToolkit 窗口配置集合不可用。");
            var configType = configsField.FieldType.GetGenericArguments()[1];
            var scale = configType.GetField("Scale")
                        ?? throw new MissingFieldException(configType.FullName, "Scale");
            var addonsProperty = CreatedAddonsProperty
                                 ?? throw new MissingMemberException(typeof(NativeAddon).FullName, "CreatedAddons");
            var addons = addonsProperty.GetValue(null) as IEnumerable<NativeAddon>
                         ?? throw new InvalidOperationException("AddonToolkit 原生窗口列表尚未初始化。");
            return new(configs, scale, addons, addonLifecycle, ownsAddon);
        }
        catch (Exception exception)
        {
            errorReporter?.Invoke(exception);
            return null;
        }
    }

    private unsafe void OnPreSetup
    (
        AddonEvent type,
        AddonArgs  args
    )
    {
        if (disposed || !ownsAddon(args.AddonName))
            return;

        try
        {
            var addon = (AtkUnitBase*)args.Addon.Address;
            if (ShouldSkipScaleRestoration(addon))
                return;

            // AddonToolkit 在首次打开（无配置项）或配置为 100% 时会跳过 SetScale，导致独立窗口未同步游戏全局 UI 缩放；
            // 此处先补回全局缩放，后续贴附窗口在 OnSetup 中同步宿主缩放时仍可覆盖。
            var config = addonConfigs[args.AddonName];
            if (config is null || (scaleField.GetValue(config) is float savedScale && MathF.Abs(savedScale - 1f) < 0.0001f))
                addon->SetScale(1f, true);
        }
        catch (Exception)
        {
            Dispose();
        }
    }

    private unsafe bool ShouldSkipScaleRestoration(AtkUnitBase* addon)
    {
        foreach (var window in nativeAddons)
        {
            if ((AtkUnitBase*)window == addon)
                return window.IgnoreGlobalScale || IsOverlayAddonGetter?.Invoke(window) == true;
        }

        return false;
    }

    private unsafe void OnPostSetup
    (
        AddonEvent type,
        AddonArgs  args
    )
    {
        if (disposed || !ownsAddon(args.AddonName))
            return;

        var addon = (AtkUnitBase*)args.Addon.Address;
        foreach (var window in nativeAddons)
        {
            if ((AtkUnitBase*)window != addon)
                continue;
            addon->EnableTitleBarContextMenu = window.EnableContextMenu;
            addon->DisableUserScaling        = window.DisableScaleContextOption;
            return;
        }
    }

    public void Dispose()
    {
        if (disposed)
            return;
        disposed = true;
        List<Exception>? errors = null;
        try
        {
            addonLifecycle.UnregisterListener(OnPreSetup);
        }
        catch (Exception exception)
        {
            (errors ??= []).Add(exception);
        }
        try
        {
            addonLifecycle.UnregisterListener(OnPostSetup);
        }
        catch (Exception exception)
        {
            (errors ??= []).Add(exception);
        }
        if (errors is not null)
            throw new AggregateException("原生窗口缩放辅助事件解绑失败。", errors);
    }
}
