using System.Collections.Frozen;
using System.Diagnostics.CodeAnalysis;

namespace OmniToolbox.Config;

internal static class ModuleRenameMap
{
    internal static FrozenDictionary<string, string> LegacyToCurrent { get; } =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["VoidPurchase"] = "VoidMarketBoard",
            ["AutoBoboFarm"] = "AutoChocoboCommend",
            ["DeepDungeonMode"] = "DeepDungeonInvulnerability",
            ["AutoDeleteDeepDungeonSave"] = "QuickDeleteDeepDungeonSave",
            ["AutoRecommendedGear"] = "RecommendedGearEnhancement",
            ["EquipmentRepairNoAnimation"] = "EquipmentRepairAnimationLockRemoval",
            ["MateriaMeldingNoAnimation"] = "MateriaMeldingAnimationLockRemoval",
            ["ObsAutoRecording"] = "OBSAutoRecording"
        }.ToFrozenDictionary(StringComparer.Ordinal);

    internal static string Resolve(string moduleName) =>
        string.IsNullOrEmpty(moduleName)
            ? moduleName
            : LegacyToCurrent.GetValueOrDefault(moduleName, moduleName);

    internal static bool TryResolveLegacy(string moduleName, [NotNullWhen(true)] out string? currentName) =>
        LegacyToCurrent.TryGetValue(moduleName, out currentName);
}
