using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Dalamud.Interface.Textures;
using Dalamud.Interface.Textures.TextureWraps;
using Dalamud.Plugin;
using Dalamud.Plugin.Internal.Types.Manifest;
using OmenTools;
using OmenTools.Dalamud;
using OmenTools.OmenService;
using TreeTools.Lifecycle;

namespace OmniToolbox.UI;

internal static class PluginIconResolver
{
    private static readonly object?                                      ImageCache          =
        DalamudServices.GetInternalService("Dalamud.Interface.Internal.Windows.PluginImageCache");
    private static readonly object?                                      PluginManager       =
        DalamudServices.GetInternalService("Dalamud.Plugin.Internal.PluginManager");
    private static readonly PropertyInfo?                                AvailablePluginsProperty = PluginManager?.GetType()
        .GetProperty("AvailablePlugins", INSTANCE_MEMBER_FLAGS);
    private static readonly FieldInfo?                                   LocalPluginField    = typeof(IExposedPlugin).Assembly
        .GetType("Dalamud.Plugin.ExposedPlugin")?
        .GetField("<plugin>P", INSTANCE_MEMBER_FLAGS);
    private static readonly PropertyInfo?                                PluginFileProperty = LocalPluginField?.FieldType
        .GetProperty("DllFile", INSTANCE_MEMBER_FLAGS);
    private static readonly MethodInfo?                                  TryGetIconMethod    = ImageCache?.GetType()
        .GetMethod("TryGetIcon", INSTANCE_MEMBER_FLAGS);
    private static readonly Dictionary<(Guid ID, string Name, Version Version), ISharedImmediateTexture?> LocalTextures = [];
    private static readonly Dictionary<(string Name, string Source), CachedIcon> CachedIcons = [];
    private static readonly Dictionary<(string Source, string InternalName), string> RemoteIconURLs = [];
    private static readonly string                                       CacheDirectory      = Path.Combine(
        DalamudServices.PluginInterface.GetPluginConfigDirectory(), "TreeHouse", "MultiToolbar", "Cache", "PluginIcons");
    private static readonly FeatureLifetime                              CacheLifetime       = new();
    private static Guid?                                                 PNGContainerGUID;
    private static int                                                   RemoteIconsDirty = 1;

    static PluginIconResolver()
    {
        CacheLifetime.Add(CachedIcons.Clear);
        CacheLifetime.Add(LocalTextures.Clear);
        CacheLifetime.Add(RemoteIconURLs.Clear);
        if (AvailablePluginsProperty is not null &&
            PluginManager?.GetType().GetEvent("OnAvailablePluginsChanged", INSTANCE_MEMBER_FLAGS) is { } changedEvent)
        {
            Action handler = () => Interlocked.Exchange(ref RemoteIconsDirty, 1);
            changedEvent.AddEventHandler(PluginManager, handler);
            CacheLifetime.OnStopping(() => changedEvent.RemoveEventHandler(PluginManager, handler));
        }
    }

    private static bool IsUsableTexture([NotNullWhen(true)] IDalamudTextureWrap? texture) =>
        texture is not null &&
        texture.Handle != nint.Zero &&
        Math.Max(texture.Width, texture.Height) > 4;

    internal static IDalamudTextureWrap? GetIcon
    (
        IExposedPlugin? plugin,
        string?         internalName = null,
        string?         officialURL = null
    )
    {
        if (CacheLifetime.IsStopping)
            return null;

        if (plugin is not null)
        {
            internalName = plugin.InternalName;
            var localKey = (plugin.Manifest.WorkingPluginId, internalName, plugin.Version);
            if (!LocalTextures.TryGetValue(localKey, out var localTexture))
            {
                var path = FindLocalIconPath(plugin);
                localTexture = path is null ? null : DalamudServices.TextureProvider.GetFromFile(path);
                LocalTextures.Add(localKey, localTexture);
            }
            if (localTexture is not null)
            {
                if (localTexture.TryGetWrap(out var wrap, out var error) && IsUsableTexture(wrap))
                    return wrap;
                if (error is null && wrap is null)
                    return null;
                LocalTextures[localKey] = null;
            }
        }

        var url = officialURL;
        if (url is null && plugin is not null)
            url = GetIconURL(plugin);
        var source = url;
        if (source is null && plugin is not null)
            source = $"{plugin.Manifest.WorkingPluginId}\0{plugin.Manifest.InstalledFromUrl}\0{plugin.Manifest.Dip17Channel}\0{plugin.Version}";
        if (internalName is null || source is null)
            return null;
        var key = (internalName, source);
        if (!CachedIcons.TryGetValue(key, out var cached))
        {
            var previousVersion = plugin is not null && url is not null &&
                                  string.Equals(url, GetIconURL(plugin), StringComparison.Ordinal)
                ? plugin.Version
                : null;
            var path = CachedIcon.ResolvePath(CacheDirectory, internalName, source, previousVersion);
            cached = new(path);
            CachedIcons.Add(key, cached);
            if (File.Exists(path))
                cached.Texture = DalamudServices.TextureProvider.GetFromFile(path);
        }

        if (cached.SaveTask is { IsCompleted: true } saveTask)
        {
            cached.SaveTask = null;
            if (saveTask.IsCompletedSuccessfully && saveTask.Result)
            {
                DalamudServices.TextureSubstitution.InvalidatePaths([cached.Path]);
                cached.Texture = DalamudServices.TextureProvider.GetFromFile(cached.Path);
            }
        }
        if (cached.Texture is { } texture)
        {
            if (texture.TryGetWrap(out var wrap, out var error) && IsUsableTexture(wrap))
                return wrap;
            if (error is null && wrap is null)
                return null;
            cached.Texture = null;
        }

        IDalamudTextureWrap? resolved = null;
        if (url is not null)
            ImageHelper.Instance().TryGetImage(url, out resolved);
        else if (plugin is not null && Environment.TickCount64 >= cached.NextHostLookup &&
                 LocalPluginField?.GetValue(plugin) is { } localPlugin && TryGetIconMethod is not null)
        {
            try
            {
                object?[] arguments = [localPlugin, plugin.Manifest, plugin.IsThirdParty, null, null];
                if (TryGetIconMethod.Invoke(ImageCache, arguments) is true)
                    resolved = arguments[3] as IDalamudTextureWrap;
            }
            catch (TargetInvocationException ex)
            {
                cached.NextHostLookup = Environment.TickCount64 + 60_000;
                DLog.Debug($"Failed to read the Dalamud icon for {plugin.InternalName}", ex);
                return null;
            }
            if (!IsUsableTexture(resolved))
                cached.NextHostLookup = Environment.TickCount64 + 1_000;
        }

        if (!IsUsableTexture(resolved))
            return null;
        if (cached.SaveTask is null && Environment.TickCount64 >= cached.RetryAfter)
        {
            cached.RetryAfter = Environment.TickCount64 + 60_000;
            cached.SaveTask = SaveIconAsync(resolved, cached.Path, CacheLifetime.CancellationToken);
            CacheLifetime.Track(cached.SaveTask);
        }
        return resolved;
    }

    internal static ValueTask DisposeAsync() => CacheLifetime.DisposeAsync();

    private static string? GetIconURL(IExposedPlugin plugin)
    {
        if (!string.IsNullOrWhiteSpace(plugin.Manifest.IconUrl))
            return plugin.Manifest.IconUrl;
        if (plugin.IsDev)
            return null;

        if (Interlocked.Exchange(ref RemoteIconsDirty, 0) != 0)
        {
            RemoteIconURLs.Clear();
            try
            {
                if (AvailablePluginsProperty?.GetValue(PluginManager) is IEnumerable<IPluginManifest> manifests)
                {
                    foreach (var manifest in manifests)
                    {
                        if (!Uri.TryCreate(manifest.IconUrl, UriKind.Absolute, out var uri) ||
                            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
                            continue;

                        var repository = manifest.GetType().GetProperty("SourceRepo", INSTANCE_MEMBER_FLAGS)?.GetValue(manifest);
                        if (repository?.GetType().GetProperty("IsThirdParty", INSTANCE_MEMBER_FLAGS)?.GetValue(repository) is not bool isThirdParty)
                            continue;

                        var source = isThirdParty
                            ? repository.GetType().GetProperty("PluginMasterUrl", INSTANCE_MEMBER_FLAGS)?.GetValue(repository) as string
                            : string.Empty;
                        if (source is not null)
                            RemoteIconURLs.TryAdd((source, manifest.InternalName), uri.AbsoluteUri);
                    }
                }
            }
            catch (Exception ex) when (ex is TargetInvocationException or InvalidOperationException)
            {
                DLog.Debug("Failed to read available plugin icons", ex);
            }
        }

        var installedSource = plugin.IsThirdParty ? plugin.Manifest.InstalledFromUrl : string.Empty;
        return RemoteIconURLs.GetValueOrDefault((installedSource, plugin.InternalName));
    }

    private static async Task<bool> SaveIconAsync
    (
        IDalamudTextureWrap texture,
        string              path,
        CancellationToken   cancellationToken
    )
    {
        try
        {
            var readback = DalamudServices.TextureReadback;
            PNGContainerGUID ??= readback.GetSupportedImageEncoderInfos()
                .FirstOrDefault(codec => codec.MimeTypes.Contains("image/png", StringComparer.OrdinalIgnoreCase))?.ContainerGuid;
            if (PNGContainerGUID is not { } containerGUID)
                return false;

            Directory.CreateDirectory(CacheDirectory);
            await readback.SaveToFileAsync(texture.CreateWrapSharingLowLevelResource(), containerGUID, path,
                cancellationToken: cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return false;
        }
        catch (Exception ex)
        {
            DLog.Debug("Failed to persist a plugin icon", ex);
            return false;
        }
    }

    private static string? FindLocalIconPath(IExposedPlugin plugin)
    {
        var localPlugin = LocalPluginField?.GetValue(plugin);
        var directory = localPlugin is null ? null : (PluginFileProperty?.GetValue(localPlugin) as FileInfo)?.DirectoryName;
        if (directory is null)
            return null;
        foreach (var name in new[] { "icon.png", "icon.jpg", "icon.jpeg", "icon.webp", "icon.bmp" })
        {
            var path = Path.Combine(directory, "images", name);
            if (File.Exists(path))
                return path;
            path = Path.Combine(directory, name);
            if (File.Exists(path))
                return path;
        }
        return null;
    }

    private sealed class CachedIcon(string path)
    {
        public string Path { get; } = path;
        public ISharedImmediateTexture? Texture;
        public Task<bool>?              SaveTask;
        public long                     RetryAfter;
        public long                     NextHostLookup;

        public static string ResolvePath(string directory, string name, string source, Version? previousVersion)
        {
            static string Hash(string value) =>
                Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

            var prefix = Hash(name) + "-";
            string CachePath(string key) => System.IO.Path.Combine(directory, prefix + Hash(key) + ".png");
            var path = CachePath($"{name}\0{source}");
            if (previousVersion is null || File.Exists(path))
                return path;

            var previous = CachePath($"{name}\0{previousVersion}\0{source}");
            if (!File.Exists(previous))
                return path;
            try
            {
                File.Move(previous, path);
                return path;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return File.Exists(path) ? path : previous;
            }
        }
    }

    #region 常量

    private const BindingFlags INSTANCE_MEMBER_FLAGS =
        BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    #endregion
}
