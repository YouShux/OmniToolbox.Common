using System.Collections.Frozen;
using System.Diagnostics.CodeAnalysis;

namespace OmniToolbox.Config;

internal static class ModuleRenameMap
{
    internal static FrozenDictionary<string, string> LegacyToCurrent { get; } =
        FrozenDictionary<string, string>.Empty;

    internal static string Resolve(string moduleName) =>
        string.IsNullOrEmpty(moduleName)
            ? moduleName
            : LegacyToCurrent.GetValueOrDefault(moduleName, moduleName);

    internal static bool TryResolveLegacy(string moduleName, [NotNullWhen(true)] out string? currentName) =>
        LegacyToCurrent.TryGetValue(moduleName, out currentName);
}
