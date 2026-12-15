using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Net.Http;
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
using OmniToolbox.IO;
using TreeTools.Lifecycle;

namespace OmniToolbox.UI;

internal static class PluginIconResolver
{
    private static readonly object?                                      ImageCache               =
        DalamudServices.GetInternalService("Dalamud.Interface.Internal.Windows.PluginImageCache");
    private static readonly object?                                      PluginManager            =
        DalamudServices.GetInternalService("Dalamud.Plugin.Internal.PluginManager");
    private static readonly PropertyInfo?                                AvailablePluginsProperty = PluginManager?.GetType()
        .GetProperty("AvailablePlugins", INSTANCE_MEMBER_FLAGS);
    private static readonly PropertyInfo?                                PluginsReadyProperty     = PluginManager?.GetType()
        .GetProperty("PluginsReady", INSTANCE_MEMBER_FLAGS);
    private static readonly FieldInfo?                                   LocalPluginField         = typeof(IExposedPlugin).Assembly
        .GetType("Dalamud.Plugin.ExposedPlugin")?
        .GetField("<plugin>P", INSTANCE_MEMBER_FLAGS);
    private static readonly PropertyInfo?                                PluginFileProperty       = LocalPluginField?.FieldType
        .GetProperty("DllFile", INSTANCE_MEMBER_FLAGS);
    private static readonly MethodInfo?                                  TryGetIconMethod         = ImageCache?.GetType()
        .GetMethod("TryGetIcon", INSTANCE_MEMBER_FLAGS);
    private static readonly MethodInfo?                                  GetPluginIconURLMethod   = ImageCache?.GetType()
        .GetMethod("GetPluginIconUrl", INSTANCE_MEMBER_FLAGS);
    private static readonly byte[]                                       PNGSignature             = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
    private static readonly string[]                                     LocalIconNames           = ["icon.png", "icon.jpg", "icon.jpeg", "icon.webp", "icon.bmp"];
    private static readonly Dictionary<(Guid ID, string Name, Version Version), ISharedImmediateTexture?> LocalTextures = [];
    private static readonly Dictionary<(Guid ID, string Name, Version Version), ISharedImmediateTexture>  FastIcons     = [];
    private static readonly Dictionary<string, CachedIcon>                                                CachedIcons   = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<(string Source, string InternalName), string>                      RemoteIconURLs = [];
    private static readonly Dictionary<string, string>                                                    Prefixes       = new(StringComparer.Ordinal);
    private static readonly Dictionary<string, string>                                                    DiskFilesByPrefix = new(StringComparer.OrdinalIgnoreCase);
    private static readonly SemaphoreSlim                                                                 DownloadSemaphore = new(6, 6);
    private static readonly string                                                                        CacheDirectory    =
        OmniStoragePaths.GetCacheDirectory(DalamudServices.PluginInterface.GetPluginConfigDirectory(), "PluginIcons");
    private static readonly FeatureLifetime                                                               CacheLifetime     = new();
    private static Guid?                                                                                  PNGContainerGUID;
    private static int                                                                                    RemoteIconsDirty      = 1;
    private static int                                                                                    InstalledPluginsDirty;
    private static int                                                                                    PruneScheduled;
    private static bool                                                                                   DiskIndexed;
    private static bool                                                                                   InitialPrunePending;

    static PluginIconResolver()
    {
        CacheLifetime.Add(() =>
        {
            FastIcons.Clear();
            CachedIcons.Clear();
            LocalTextures.Clear();
            RemoteIconURLs.Clear();
            Prefixes.Clear();
            DiskFilesByPrefix.Clear();
            DiskIndexed         = false;
            InitialPrunePending = false;
        });

        if (AvailablePluginsProperty is not null &&
            PluginManager?.GetType().GetEvent("OnAvailablePluginsChanged", INSTANCE_MEMBER_FLAGS) is { } availableChanged)
        {
            Action handler = () => Interlocked.Exchange(ref RemoteIconsDirty, 1);
            availableChanged.AddEventHandler(PluginManager, handler);
            CacheLifetime.OnStopping(() => availableChanged.RemoveEventHandler(PluginManager, handler));
        }

        if (PluginManager?.GetType().GetEvent("OnInstalledPluginsChanged", INSTANCE_MEMBER_FLAGS) is { } installedChanged)
        {
            Action handler = OnInstalledPluginsChanged;
            installedChanged.AddEventHandler(PluginManager, handler);
            CacheLifetime.OnStopping(() => installedChanged.RemoveEventHandler(PluginManager, handler));
        }
        else
        {
            IDalamudPluginInterface.ActivePluginsChangedDelegate handler = _ => OnInstalledPluginsChanged();
            DalamudServices.PluginInterface.ActivePluginsChanged += handler;
            CacheLifetime.OnStopping(() => DalamudServices.PluginInterface.ActivePluginsChanged -= handler);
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

        if (Interlocked.Exchange(ref InstalledPluginsDirty, 0) != 0)
            FastIcons.Clear();

        if (plugin is not null && officialURL is null && Volatile.Read(ref RemoteIconsDirty) == 0)
        {
            var fastKey = (plugin.Manifest.WorkingPluginId, plugin.InternalName, plugin.Version);
            if (FastIcons.TryGetValue(fastKey, out var fastTexture))
            {
                if (fastTexture.TryGetWrap(out var fastWrap, out var fastError) && IsUsableTexture(fastWrap))
                    return fastWrap;
                if (fastError is null && fastWrap is null)
                    return null;
                FastIcons.Remove(fastKey);
            }
        }

        if (plugin is not null)
        {
            internalName = plugin.InternalName;
            var localKey = (plugin.Manifest.WorkingPluginId, internalName, plugin.Version);
            if (!LocalTextures.TryGetValue(localKey, out var localTexture))
            {
                var path = FindLocalIconPath(plugin);
                localTexture = path is null ? null : DalamudServices.TextureProvider.GetFromFile(path);
                LocalTextures.Add(localKey, localTexture);
                if (localTexture is not null && DiskIndexed && DiskFilesByPrefix.Remove(GetPrefix(internalName), out var obsoletePath))
                    QueueDeleteFiles([obsoletePath]);
            }
            if (localTexture is not null)
            {
                if (localTexture.TryGetWrap(out var wrap, out var error) && IsUsableTexture(wrap))
                {
                    if (officialURL is null)
                        FastIcons[localKey] = localTexture;
                    return wrap;
                }
                if (error is null && wrap is null)
                    return null;
                LocalTextures[localKey] = null;
            }
        }

        if (string.IsNullOrWhiteSpace(internalName))
            return null;

        EnsureDiskIndex();
        if (InitialPrunePending && IsPluginsReady())
        {
            InitialPrunePending = false;
            PruneUninstalledAndLocalPlugins();
        }

        var normalizedOfficialURL = TryNormalizeHTTPURL(officialURL, out var validOfficialURL) ? validOfficialURL : null;
        var url = plugin is not null ? GetIconURL(plugin) ?? normalizedOfficialURL : normalizedOfficialURL;
        var prefix = GetPrefix(internalName);
        var existingDiskPath = DiskFilesByPrefix.GetValueOrDefault(prefix);

        string targetPath;
        if (url is not null)
        {
            targetPath = BuildCachePath(prefix, $"{internalName}\0{url}");
            TryMigrateLegacyVersionCache(prefix, internalName, url, plugin?.Version, targetPath);
        }
        else if (plugin is null)
        {
            return null;
        }
        else if (existingDiskPath is not null && File.Exists(existingDiskPath))
        {
            targetPath = existingDiskPath;
        }
        else
        {
            var fallbackSource = $"{plugin.Manifest.WorkingPluginId}\0{plugin.Manifest.InstalledFromUrl}\0{plugin.Manifest.Dip17Channel}";
            targetPath = BuildCachePath(prefix, $"{internalName}\0{fallbackSource}");
        }

        if (!CachedIcons.TryGetValue(targetPath, out var cached))
        {
            cached = new(targetPath, prefix, plugin is null && officialURL is not null);
            CachedIcons.Add(targetPath, cached);
            if (File.Exists(targetPath))
            {
                cached.Texture = DalamudServices.TextureProvider.GetFromFile(targetPath);
                RecordActiveDiskPath(prefix, targetPath, scanDirectory: false);
            }
            else if (existingDiskPath is not null &&
                     !string.Equals(existingDiskPath, targetPath, StringComparison.OrdinalIgnoreCase) &&
                     File.Exists(existingDiskPath))
            {
                cached.FallbackTexture = DalamudServices.TextureProvider.GetFromFile(existingDiskPath);
            }
        }

        if (cached.SaveTask is { IsCompleted: true } saveTask)
        {
            cached.SaveTask = null;
            if (saveTask.IsCompletedSuccessfully && saveTask.Result && !cached.Evicted && File.Exists(cached.Path))
            {
                DalamudServices.TextureSubstitution.InvalidatePaths([cached.Path]);
                cached.Texture         = DalamudServices.TextureProvider.GetFromFile(cached.Path);
                cached.FallbackTexture = null;
                RecordActiveDiskPath(prefix, cached.Path, scanDirectory: true);
            }
        }

        if (cached.Texture is { } texture)
        {
            if (texture.TryGetWrap(out var wrap, out var error) && IsUsableTexture(wrap))
            {
                if (plugin is not null && officialURL is null && Volatile.Read(ref RemoteIconsDirty) == 0)
                    FastIcons[(plugin.Manifest.WorkingPluginId, plugin.InternalName, plugin.Version)] = texture;
                return wrap;
            }
            if (error is null && wrap is null)
                return null;

            cached.Texture = null;
            if (DiskFilesByPrefix.TryGetValue(prefix, out var recorded) &&
                string.Equals(recorded, cached.Path, StringComparison.OrdinalIgnoreCase))
                DiskFilesByPrefix.Remove(prefix);
            QueueDeleteFiles([cached.Path]);
        }

        if (url is not null)
        {
            if (cached.SaveTask is null && Environment.TickCount64 >= cached.RetryAfter)
            {
                cached.RetryAfter = Environment.TickCount64 + 60_000;
                cached.SaveTask   = DownloadIconAsync(url, cached, CacheLifetime.CancellationToken);
                CacheLifetime.Track(cached.SaveTask);
            }
        }
        else if (plugin is not null && cached.SaveTask is null && Environment.TickCount64 >= cached.NextHostLookup &&
                 LocalPluginField?.GetValue(plugin) is { } localPlugin && TryGetIconMethod is not null)
        {
            IDalamudTextureWrap? resolved = null;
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
                return TryGetFallbackWrap(cached);
            }

            if (IsUsableTexture(resolved))
            {
                if (Environment.TickCount64 >= cached.RetryAfter)
                {
                    cached.RetryAfter = Environment.TickCount64 + 60_000;
                    cached.SaveTask   = SaveIconAsync(resolved, cached, CacheLifetime.CancellationToken);
                    CacheLifetime.Track(cached.SaveTask);
                }
                return resolved;
            }

            cached.NextHostLookup = Environment.TickCount64 + 1_000;
        }

        return TryGetFallbackWrap(cached);
    }

    internal static ValueTask DisposeAsync() => CacheLifetime.DisposeAsync();

    private static IDalamudTextureWrap? TryGetFallbackWrap(CachedIcon cached)
    {
        if (cached.FallbackTexture is not { } fallback)
            return null;
        if (fallback.TryGetWrap(out var wrap, out var error) && IsUsableTexture(wrap))
            return wrap;
        if (error is not null)
            cached.FallbackTexture = null;
        return null;
    }

    private static void OnInstalledPluginsChanged()
    {
        Interlocked.Exchange(ref InstalledPluginsDirty, 1);
        QueuePruneOnTick();
    }

    private static void QueuePruneOnTick()
    {
        if (CacheLifetime.IsStopping || Interlocked.CompareExchange(ref PruneScheduled, 1, 0) != 0)
            return;

        _ = DalamudServices.Framework.RunOnTick(() =>
        {
            Interlocked.Exchange(ref PruneScheduled, 0);
            if (!CacheLifetime.IsStopping)
                PruneUninstalledAndLocalPlugins();
        });
    }

    private static bool IsPluginsReady()
    {
        try
        {
            return PluginsReadyProperty is null || PluginManager is null ||
                   PluginsReadyProperty.GetValue(PluginManager) is not false;
        }
        catch (Exception ex) when (ex is TargetInvocationException or InvalidOperationException)
        {
            return true;
        }
    }

    private static void EnsureDiskIndex()
    {
        if (DiskIndexed)
            return;
        DiskIndexed = true;
        if (!Directory.Exists(CacheDirectory))
            return;

        var newestByPrefix = new Dictionary<string, (string Path, DateTime LastWriteUtc)>(StringComparer.OrdinalIgnoreCase);
        var staleFiles = new List<string>();
        try
        {
            foreach (var path in Directory.EnumerateFiles(CacheDirectory))
            {
                var fileName = Path.GetFileName(path);
                if (fileName.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase))
                {
                    staleFiles.Add(path);
                    continue;
                }
                if (!TryGetCachePrefix(fileName, out var prefix))
                    continue;

                var writeTime = File.GetLastWriteTimeUtc(path);
                if (newestByPrefix.TryGetValue(prefix, out var current))
                {
                    if (writeTime > current.LastWriteUtc)
                    {
                        staleFiles.Add(current.Path);
                        newestByPrefix[prefix] = (path, writeTime);
                    }
                    else
                    {
                        staleFiles.Add(path);
                    }
                }
                else
                {
                    newestByPrefix[prefix] = (path, writeTime);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            DLog.Debug("Failed to index plugin icon cache directory", ex);
        }

        foreach (var (prefix, entry) in newestByPrefix)
            DiskFilesByPrefix[prefix] = entry.Path;

        QueueDeleteFiles(staleFiles);
        if (IsPluginsReady())
            PruneUninstalledAndLocalPlugins();
        else
            InitialPrunePending = true;
    }

    private static void PruneUninstalledAndLocalPlugins()
    {
        if (!DiskIndexed)
            EnsureDiskIndex();
        if (!IsPluginsReady())
        {
            InitialPrunePending = true;
            return;
        }

        var installed = DalamudServices.PluginInterface.InstalledPlugins.ToArray();
        // 避免启动早期尚未就绪的空快照误删已有图标缓存。
        if (installed.Length == 0)
            return;

        var installedPrefixes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var localIconPrefixes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var installedLocalKeys = new HashSet<(Guid ID, string Name, Version Version)>();
        foreach (var plugin in installed)
        {
            var prefix = GetPrefix(plugin.InternalName);
            installedPrefixes.Add(prefix);
            var localKey = (plugin.Manifest.WorkingPluginId, plugin.InternalName, plugin.Version);
            installedLocalKeys.Add(localKey);
            if (!LocalTextures.TryGetValue(localKey, out var localTexture))
            {
                var path = FindLocalIconPath(plugin);
                localTexture = path is null ? null : DalamudServices.TextureProvider.GetFromFile(path);
                LocalTextures.Add(localKey, localTexture);
            }
            if (localTexture is not null)
                localIconPrefixes.Add(prefix);
        }

        FastIcons.Clear();
        var staleLocalKeys = LocalTextures.Keys.Where(key => !installedLocalKeys.Contains(key)).ToList();
        foreach (var key in staleLocalKeys)
            LocalTextures.Remove(key);

        var retainedOfficialPrefixes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var evictedCacheKeys = new List<string>();
        foreach (var (path, entry) in CachedIcons)
        {
            if (entry.IsOfficialURL)
            {
                retainedOfficialPrefixes.Add(entry.Prefix);
                continue;
            }
            if (!installedPrefixes.Contains(entry.Prefix) || localIconPrefixes.Contains(entry.Prefix))
            {
                entry.Evicted = true;
                evictedCacheKeys.Add(path);
            }
        }
        foreach (var key in evictedCacheKeys)
            CachedIcons.Remove(key);

        var filesToDelete = new List<string>();
        var stalePrefixes = new List<string>();
        foreach (var (prefix, path) in DiskFilesByPrefix)
        {
            if (retainedOfficialPrefixes.Contains(prefix))
                continue;
            if (!installedPrefixes.Contains(prefix) || localIconPrefixes.Contains(prefix))
            {
                stalePrefixes.Add(prefix);
                filesToDelete.Add(path);
            }
        }
        foreach (var prefix in stalePrefixes)
            DiskFilesByPrefix.Remove(prefix);

        QueueDeleteFiles(filesToDelete);
    }

    private static void RecordActiveDiskPath(string prefix, string activePath, bool scanDirectory)
    {
        var previous = DiskFilesByPrefix.GetValueOrDefault(prefix);
        DiskFilesByPrefix[prefix] = activePath;
        var obsoleteKeys = CachedIcons
            .Where(pair => pair.Value.Prefix.Equals(prefix, StringComparison.OrdinalIgnoreCase) &&
                           !pair.Key.Equals(activePath, StringComparison.OrdinalIgnoreCase))
            .Select(pair => pair.Key)
            .ToList();
        foreach (var key in obsoleteKeys)
        {
            CachedIcons[key].Evicted = true;
            CachedIcons.Remove(key);
        }

        var filesToDelete = new List<string>();
        if (previous is not null && !string.Equals(previous, activePath, StringComparison.OrdinalIgnoreCase))
            filesToDelete.Add(previous);
        if (scanDirectory && Directory.Exists(CacheDirectory))
        {
            try
            {
                foreach (var path in Directory.EnumerateFiles(CacheDirectory, prefix + "*.png"))
                {
                    if (!string.Equals(path, activePath, StringComparison.OrdinalIgnoreCase) &&
                        TryGetCachePrefix(Path.GetFileName(path), out _))
                        filesToDelete.Add(path);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                DLog.Debug("Failed to enumerate stale plugin icons", ex);
            }
        }
        QueueDeleteFiles(filesToDelete);
    }

    private static void TryMigrateLegacyVersionCache
    (
        string   prefix,
        string   internalName,
        string   url,
        Version? version,
        string   targetPath
    )
    {
        if (version is null || File.Exists(targetPath))
            return;

        var legacyPath = BuildCachePath(prefix, $"{internalName}\0{version}\0{url}");
        if (!File.Exists(legacyPath))
            return;

        try
        {
            File.Move(legacyPath, targetPath, overwrite: true);
            DiskFilesByPrefix[prefix] = targetPath;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            DLog.Debug("Failed to migrate legacy versioned plugin icon", ex);
        }
    }

    private static string? GetIconURL(IExposedPlugin plugin)
    {
        if (TryNormalizeHTTPURL(plugin.Manifest.IconUrl, out var manifestURL))
            return manifestURL;
        if (plugin.IsDev)
            return null;

        if (Interlocked.Exchange(ref RemoteIconsDirty, 0) != 0)
        {
            FastIcons.Clear();
            RemoteIconURLs.Clear();
            try
            {
                if (AvailablePluginsProperty?.GetValue(PluginManager) is IEnumerable<IPluginManifest> manifests)
                {
                    foreach (var manifest in manifests)
                    {
                        if (!TryNormalizeHTTPURL(manifest.IconUrl, out var remoteURL))
                            continue;

                        var repository = manifest.GetType().GetProperty("SourceRepo", INSTANCE_MEMBER_FLAGS)?.GetValue(manifest);
                        if (repository?.GetType().GetProperty("IsThirdParty", INSTANCE_MEMBER_FLAGS)?.GetValue(repository) is not bool isThirdParty)
                            continue;

                        var source = isThirdParty
                            ? repository.GetType().GetProperty("PluginMasterUrl", INSTANCE_MEMBER_FLAGS)?.GetValue(repository) as string
                            : string.Empty;
                        if (source is not null)
                            RemoteIconURLs.TryAdd((source, manifest.InternalName), remoteURL);
                    }
                }
            }
            catch (Exception ex) when (ex is TargetInvocationException or InvalidOperationException)
            {
                DLog.Debug("Failed to read available plugin icons", ex);
            }
        }

        var installedSource = plugin.IsThirdParty ? plugin.Manifest.InstalledFromUrl : string.Empty;
        if (RemoteIconURLs.TryGetValue((installedSource, plugin.InternalName), out var url))
            return url;

        if (GetPluginIconURLMethod is not null && ImageCache is not null)
        {
            try
            {
                if (GetPluginIconURLMethod.Invoke(ImageCache, [plugin.Manifest, plugin.IsThirdParty]) is string hostURL &&
                    TryNormalizeHTTPURL(hostURL, out var normalizedHostURL))
                    return normalizedHostURL;
            }
            catch (Exception ex) when (ex is TargetInvocationException or InvalidOperationException)
            {
                DLog.Debug($"Failed to resolve host icon URL for {plugin.InternalName}", ex);
            }
        }

        return null;
    }

    private static async Task<bool> DownloadIconAsync
    (
        string            url,
        CachedIcon        cached,
        CancellationToken cancellationToken
    )
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            return false;

        await DownloadSemaphore.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            using var response = await HTTPClientHelper.Instance().Get()
                .GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode || response.Content.Headers.ContentLength > MAX_ICON_BYTES)
                return false;

            var bytes = await ReadBoundedBytesAsync(response.Content, MAX_ICON_BYTES, cancellationToken).ConfigureAwait(false);
            if (bytes is null || bytes.Length < PNGSignature.Length || cached.Evicted)
                return false;

            using var decoded = await DalamudServices.TextureProvider
                .CreateFromImageAsync(bytes, cached.Path, cancellationToken).ConfigureAwait(false);
            if (!IsUsableTexture(decoded) || cached.Evicted)
                return false;

            // 原图已是有效 PNG 时直接落盘，避免 GPU 回读和重编码放大体积。
            var saved = HasPNGSignature(bytes)
                ? await WriteAtomicBytesAsync(cached.Path, bytes, cancellationToken).ConfigureAwait(false)
                : await SaveTextureAtomicAsync(decoded, cached.Path, cancellationToken).ConfigureAwait(false);
            if (saved && cached.Evicted)
            {
                TryDeleteFile(cached.Path);
                return false;
            }
            return saved;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return false;
        }
        catch (Exception ex)
        {
            DLog.Debug($"Failed to download plugin icon: {url}", ex);
            return false;
        }
        finally
        {
            DownloadSemaphore.Release();
        }
    }

    private static async Task<bool> SaveIconAsync
    (
        IDalamudTextureWrap texture,
        CachedIcon          cached,
        CancellationToken   cancellationToken
    )
    {
        try
        {
            if (cached.Evicted)
                return false;
            var saved = await SaveTextureAtomicAsync(texture, cached.Path, cancellationToken).ConfigureAwait(false);
            if (saved && cached.Evicted)
            {
                TryDeleteFile(cached.Path);
                return false;
            }
            return saved;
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

    private static async Task<bool> SaveTextureAtomicAsync
    (
        IDalamudTextureWrap texture,
        string              path,
        CancellationToken   cancellationToken
    )
    {
        var readback = DalamudServices.TextureReadback;
        PNGContainerGUID ??= readback.GetSupportedImageEncoderInfos()
            .FirstOrDefault(codec => codec.MimeTypes.Contains("image/png", StringComparer.OrdinalIgnoreCase))?.ContainerGuid;
        if (PNGContainerGUID is not { } containerGUID)
            return false;

        Directory.CreateDirectory(CacheDirectory);
        var tempPath = Path.Combine(CacheDirectory, $".{Guid.NewGuid():N}.tmp");
        try
        {
            await readback.SaveToFileAsync(texture.CreateWrapSharingLowLevelResource(), containerGUID, tempPath,
                cancellationToken: cancellationToken).ConfigureAwait(false);
            File.Move(tempPath, path, overwrite: true);
            return true;
        }
        finally
        {
            TryDeleteFile(tempPath);
        }
    }

    private static async Task<bool> WriteAtomicBytesAsync
    (
        string            path,
        byte[]            bytes,
        CancellationToken cancellationToken
    )
    {
        Directory.CreateDirectory(CacheDirectory);
        var tempPath = Path.Combine(CacheDirectory, $".{Guid.NewGuid():N}.tmp");
        try
        {
            await File.WriteAllBytesAsync(tempPath, bytes, cancellationToken).ConfigureAwait(false);
            File.Move(tempPath, path, overwrite: true);
            return true;
        }
        finally
        {
            TryDeleteFile(tempPath);
        }
    }

    private static async Task<byte[]?> ReadBoundedBytesAsync
    (
        HttpContent       content,
        int               maxBytes,
        CancellationToken cancellationToken
    )
    {
        await using var stream = await content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var buffer = new MemoryStream();
        var chunk = new byte[16 * 1024];
        var total = 0;
        while (true)
        {
            var read = await stream.ReadAsync(chunk, cancellationToken).ConfigureAwait(false);
            if (read == 0)
                return buffer.ToArray();
            total += read;
            if (total > maxBytes)
                return null;
            buffer.Write(chunk, 0, read);
        }
    }

    private static void QueueDeleteFiles(List<string> paths)
    {
        if (paths.Count == 0 || CacheLifetime.IsStopping)
            return;

        var uniquePaths = paths.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        CacheLifetime.RunBackground(cancellationToken =>
        {
            foreach (var path in uniquePaths)
            {
                if (cancellationToken.IsCancellationRequested)
                    break;
                TryDeleteFile(path);
            }
            return Task.CompletedTask;
        });
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            DLog.Debug($"Failed to delete plugin icon cache: {path}", ex);
        }
    }

    private static string GetPrefix(string internalName)
    {
        if (!Prefixes.TryGetValue(internalName, out var prefix))
        {
            prefix = Hash(internalName) + "-";
            Prefixes.Add(internalName, prefix);
        }
        return prefix;
    }

    private static string BuildCachePath(string prefix, string key) =>
        Path.Combine(CacheDirectory, prefix + Hash(key) + ".png");

    private static string Hash(string value) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    private static bool TryGetCachePrefix(string fileName, [NotNullWhen(true)] out string? prefix)
    {
        prefix = null;
        if (fileName.Length != CACHE_FILE_NAME_LENGTH ||
            fileName[SHA256_HEX_LENGTH] != '-' ||
            !fileName.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
            return false;

        for (var index = 0; index < SHA256_HEX_LENGTH; index++)
        {
            if (!char.IsAsciiHexDigit(fileName[index]) ||
                !char.IsAsciiHexDigit(fileName[SHA256_HEX_LENGTH + 1 + index]))
                return false;
        }

        prefix = fileName[..(SHA256_HEX_LENGTH + 1)];
        return true;
    }

    private static bool HasPNGSignature(ReadOnlySpan<byte> bytes) =>
        bytes.Length >= PNGSignature.Length && bytes[..PNGSignature.Length].SequenceEqual(PNGSignature);

    private static bool TryNormalizeHTTPURL(string? raw, [NotNullWhen(true)] out string? normalized)
    {
        if (!string.IsNullOrWhiteSpace(raw) &&
            Uri.TryCreate(raw.Trim(), UriKind.Absolute, out var uri) &&
            (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
        {
            normalized = uri.AbsoluteUri;
            return true;
        }
        normalized = null;
        return false;
    }

    private static string? FindLocalIconPath(IExposedPlugin plugin)
    {
        var localPlugin = LocalPluginField?.GetValue(plugin);
        var directory = localPlugin is null ? null : (PluginFileProperty?.GetValue(localPlugin) as FileInfo)?.DirectoryName;
        if (directory is null)
            return null;
        foreach (var name in LocalIconNames)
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

    private sealed class CachedIcon(string path, string prefix, bool isOfficialURL)
    {
        public string                   Path            { get; } = path;
        public string                   Prefix          { get; } = prefix;
        public bool                     IsOfficialURL   { get; } = isOfficialURL;
        public ISharedImmediateTexture? Texture;
        public ISharedImmediateTexture? FallbackTexture;
        public Task<bool>?              SaveTask;
        public long                     RetryAfter;
        public long                     NextHostLookup;
        public volatile bool            Evicted;
    }

    #region 常量

    private const BindingFlags INSTANCE_MEMBER_FLAGS =
        BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
    private const int SHA256_HEX_LENGTH      = 64;
    private const int CACHE_FILE_NAME_LENGTH = SHA256_HEX_LENGTH + 1 + SHA256_HEX_LENGTH + 4;
    private const int MAX_ICON_BYTES         = 8 * 1024 * 1024;

    #endregion
}
