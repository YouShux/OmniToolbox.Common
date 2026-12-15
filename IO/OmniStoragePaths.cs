using System.IO;

namespace OmniToolbox.IO;

public static class OmniStoragePaths
{
    public const string CACHE_DIRECTORY_NAME = "Cache";

    public const string TREE_HOUSE_DIRECTORY_NAME = "TreeHouse";

    public const string EXPORTS_DIRECTORY_NAME = "Exports";

    public static string GetCacheDirectory(string configDirectory) =>
        Path.Combine(configDirectory, CACHE_DIRECTORY_NAME);

    public static string GetCacheDirectory
    (
        string configDirectory,
        string subDirectory
    ) =>
        Path.Combine(configDirectory, CACHE_DIRECTORY_NAME, subDirectory);

    public static string GetCachePath
    (
        string          configDirectory,
        params string[] segments
    )
    {
        var path = GetCacheDirectory(configDirectory);
        for (var index = 0; index < segments.Length; index++)
            path = Path.Combine(path, segments[index]);
        return path;
    }

    public static string GetTreeHouseDirectory(string configDirectory) =>
        Path.Combine(configDirectory, TREE_HOUSE_DIRECTORY_NAME);

    public static string GetTreeHouseModuleDirectory
    (
        string configDirectory,
        string moduleName
    ) =>
        Path.Combine(configDirectory, TREE_HOUSE_DIRECTORY_NAME, moduleName);

    public static string GetTreeHouseModuleExportsDirectory
    (
        string configDirectory,
        string moduleName
    ) =>
        Path.Combine(configDirectory, TREE_HOUSE_DIRECTORY_NAME, moduleName, EXPORTS_DIRECTORY_NAME);
}
