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
using OmenTools.Dalamud;
using OmenTools.OmenService;
using OmniToolbox.IO;
using TreeTools.Dalamud;
using TreeTools.IO;
using TreeTools.Lifecycle;

namespace OmniToolbox.Interface.Icons;

internal static class PluginIconResolver
{
    private static readonly object?        ImageCache               = TryGetInternalService("Dalamud.Interface.Internal.Windows.PluginImageCache");
    private static readonly object?        PluginManager            = TryGetInternalService("Dalamud.Plugin.Internal.PluginManager");
    private static readonly PropertyInfo?  AvailablePluginsProperty = TryGetProperty(PluginManager?.GetType(), "AvailablePlugins");
    private static readonly PropertyInfo?  PluginsReadyProperty     = TryGetProperty(PluginManager?.GetType(), "PluginsReady");
    private static readonly FieldInfo?     LocalPluginField         = TryGetField(
        typeof(IExposedPlugin).Assembly.GetType("Dalamud.Plugin.ExposedPlugin"), "<plugin>P");
    private static readonly PropertyInfo?  PluginFileProperty       = TryGetProperty(LocalPluginField?.FieldType, "DllFile");
    private static readonly MethodInfo?    TryGetIconMethod         = ResolveTryGetIconMethod(ImageCache?.GetType(), LocalPluginField?.FieldType);
    private static readonly (MethodInfo? Method, ConstructorInfo? SourceCtor) HostIconURLResolver =
        ResolveGetPluginIconURLMethod(ImageCache?.GetType());
    private static readonly MethodInfo?    GetPluginIconURLMethod   = HostIconURLResolver.Method;
    private static readonly ConstructorInfo? PluginImageSourceCtor  = HostIconURLResolver.SourceCtor;
    private static readonly byte[]                                                     PNGSignature           = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
    private static readonly string[]                                                   LocalIconNames         = ["icon.png", "icon.jpg", "icon.jpeg", "icon.webp", "icon.bmp"];
    private static readonly Dictionary<LocalPluginKey, ISharedImmediateTexture?>       LocalTextures          = [];
    private static readonly HashSet<LocalPluginKey>                                    LocalProbesInFlight    = [];
    private static readonly Dictionary<IconSlotKey, ResolvedIconSlot>                  ResolvedSlots          = [];
    private static readonly Dictionary<string, CachedIcon>                             CachedIcons            = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, string>                                 Prefixes               = new(StringComparer.Ordinal);
    private static readonly Dictionary<string, string>                                 DiskFilesByPrefix      = new(StringComparer.OrdinalIgnoreCase);
    private static readonly List<(LocalPluginKey Key, string Prefix, string? Path)>    PendingLocalProbes     = [];
    private static readonly object                                                     PendingLock            = new();
    private static readonly SemaphoreSlim                                              DownloadSemaphore      = new(6, 6);
    private static readonly string                                                     CacheDirectory         =
        OmniStoragePaths.GetCacheDirectory(DalamudServices.PluginInterface.GetPluginConfigDirectory(), "PluginIcons");
    private static readonly FeatureLifetime                                            CacheLifetime          = new();
    private static Dictionary<(string Source, string InternalName), string>            RemoteIconURLs         = [];
    private static DiskIndexResult?                                                    PendingDiskIndex;
    private static PruneResult?                                                        PendingPrune;
    private static Dictionary<(string Source, string InternalName), string>?           PendingRemoteIconURLs;
    private static bool                                                                PendingRemoteRetry;
    private static Type?                                                               SourceRepoOwnerType;
    private static PropertyInfo?                                                       SourceRepoProperty;
    private static Type?                                                               RepositoryOwnerType;
    private static PropertyInfo?                                                       PluginMasterURLProperty;
    private static Guid?                                                               PNGContainerGUID;
    private static int                                                                 HasPendingWork;
    private static int                                                                 DiskIndexState;
    private static int                                                                 RemoteIconsDirty       = 1;
    private static int                                                                 RemoteRefreshInFlight;
    private static int                                                                 InstalledPluginsDirty;
    private static int                                                                 PruneScheduled;
    private static int                                                                 PruneInFlight;
    private static long                                                                NextRemoteRefreshTick;
    private static bool                                                                InitialPrunePending;
    private static bool                                                                PrunePending;

    static PluginIconResolver()
    {
        CacheLifetime.Add(() =>
        {
            ResolvedSlots.Clear();
            CachedIcons.Clear();
            LocalTextures.Clear();
            LocalProbesInFlight.Clear();
            RemoteIconURLs = [];
            Prefixes.Clear();
            DiskFilesByPrefix.Clear();
            lock (PendingLock)
            {
                PendingDiskIndex      = null;
                PendingPrune          = null;
                PendingRemoteIconURLs = null;
                PendingRemoteRetry    = false;
                PendingLocalProbes.Clear();
            }
            Interlocked.Exchange(ref HasPendingWork, 0);
            Interlocked.Exchange(ref DiskIndexState, 0);
            Interlocked.Exchange(ref RemoteIconsDirty, 1);
            Interlocked.Exchange(ref RemoteRefreshInFlight, 0);
            Interlocked.Exchange(ref InstalledPluginsDirty, 0);
            Interlocked.Exchange(ref PruneScheduled, 0);
            Interlocked.Exchange(ref PruneInFlight, 0);
            NextRemoteRefreshTick = 0;
            InitialPrunePending   = false;
            PrunePending          = false;
        });

        if (AvailablePluginsProperty is not null &&
            TryGetEvent(PluginManager?.GetType(), "OnAvailablePluginsChanged") is { } availableChanged)
        {
            Action handler = () =>
            {
                Interlocked.Exchange(ref RemoteIconsDirty, 1);
                Interlocked.Exchange(ref InstalledPluginsDirty, 1);
            };
            TrySubscribeEvent(PluginManager!, availableChanged, handler);
        }

        if (TryGetEvent(PluginManager?.GetType(), "OnInstalledPluginsChanged") is not { } installedChanged ||
            !TrySubscribeEvent(PluginManager!, installedChanged, OnInstalledPluginsChanged))
        {
            IDalamudPluginInterface.ActivePluginsChangedDelegate handler = _ => OnInstalledPluginsChanged();
            DalamudServices.PluginInterface.ActivePluginsChanged += handler;
            CacheLifetime.OnStopping(() => DalamudServices.PluginInterface.ActivePluginsChanged -= handler);
        }
    }

    private static object? TryGetInternalService(string fullTypeName)
    {
        try
        {
            return DalamudPluginInternals.GetInternalService(fullTypeName);
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static PropertyInfo? TryGetProperty(Type? type, string name)
    {
        try
        {
            return type?.GetProperty(name, INSTANCE_MEMBER_FLAGS);
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static FieldInfo? TryGetField(Type? type, string name)
    {
        try
        {
            return type?.GetField(name, INSTANCE_MEMBER_FLAGS);
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static EventInfo? TryGetEvent(Type? type, string name)
    {
        try
        {
            return type?.GetEvent(name, INSTANCE_MEMBER_FLAGS);
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static bool TrySubscribeEvent(object target, EventInfo eventInfo, Action handler)
    {
        try
        {
            if (eventInfo.EventHandlerType != typeof(Action))
                return false;
            eventInfo.AddEventHandler(target, handler);
            CacheLifetime.OnStopping(() => eventInfo.RemoveEventHandler(target, handler));
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static MethodInfo? ResolveTryGetIconMethod(Type? cacheType, Type? localPluginType)
    {
        if (cacheType is null || localPluginType is null)
            return null;

        try
        {
            MethodInfo? legacyFiveArg = null;
            foreach (var method in cacheType.GetMethods(INSTANCE_MEMBER_FLAGS))
            {
                if (!string.Equals(method.Name, "TryGetIcon", StringComparison.Ordinal) ||
                    method.IsGenericMethod ||
                    method.ReturnType != typeof(bool))
                    continue;

                var parameters = method.GetParameters();
                if (parameters.Length == 4 &&
                    parameters[0].ParameterType == localPluginType &&
                    parameters[1].ParameterType == typeof(IPluginManifest) &&
                    parameters[2].IsOut &&
                    parameters[3].IsOut)
                    return method;

                if (parameters.Length == 5 &&
                    parameters[0].ParameterType == localPluginType &&
                    parameters[1].ParameterType == typeof(IPluginManifest) &&
                    parameters[2].ParameterType == typeof(bool) &&
                    parameters[3].IsOut &&
                    parameters[4].IsOut)
                    legacyFiveArg = method;
            }

            return legacyFiveArg;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static (MethodInfo? Method, ConstructorInfo? SourceCtor) ResolveGetPluginIconURLMethod(Type? cacheType)
    {
        if (cacheType is null)
            return default;

        try
        {
            MethodInfo? legacyOneArg = null;
            MethodInfo? legacyTwoArg = null;
            foreach (var method in cacheType.GetMethods(INSTANCE_MEMBER_FLAGS | BindingFlags.Static))
            {
                if (!string.Equals(method.Name, "GetPluginIconUrl", StringComparison.Ordinal) ||
                    method.IsGenericMethod ||
                    method.ReturnType != typeof(string))
                    continue;

                var parameters = method.GetParameters();
                if (parameters.Length == 1 &&
                    parameters[0].ParameterType.IsByRef &&
                    parameters[0].ParameterType.GetElementType() is { IsValueType: true } sourceType)
                {
                    var ctor = sourceType.GetConstructor(
                        INSTANCE_MEMBER_FLAGS,
                        null,
                        [
                            typeof(string),
                            typeof(string),
                            typeof(string),
                            typeof(IReadOnlyList<string>),
                            typeof(string),
                            typeof(string)
                        ],
                        null);
                    if (ctor is not null)
                        return (method, ctor);
                }

                if (parameters.Length == 1 && parameters[0].ParameterType.IsAssignableFrom(typeof(IPluginManifest)))
                    legacyOneArg = method;
                else if (parameters.Length == 2 &&
                         parameters[0].ParameterType.IsAssignableFrom(typeof(IPluginManifest)) &&
                         parameters[1].ParameterType == typeof(bool))
                    legacyTwoArg = method;
            }

            return (legacyTwoArg ?? legacyOneArg, null);
        }
        catch (Exception)
        {
            return default;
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

        if (Volatile.Read(ref HasPendingWork) != 0)
            ApplyPendingWork();

        if (Interlocked.Exchange(ref InstalledPluginsDirty, 0) != 0)
            ResolvedSlots.Clear();

        if (InitialPrunePending && Volatile.Read(ref DiskIndexState) == 2 && IsPluginsReady())
        {
            InitialPrunePending = false;
            StartPruneOnMainThread();
        }

        var resolvedName = plugin?.InternalName ?? internalName;
        if (string.IsNullOrWhiteSpace(resolvedName))
            return null;

        var slotKey = plugin is not null
            ? new IconSlotKey(plugin.Manifest.WorkingPluginId, resolvedName, plugin.Version, officialURL)
            : new IconSlotKey(Guid.Empty, resolvedName, null, officialURL);

        if (ResolvedSlots.TryGetValue(slotKey, out var existingSlot))
        {
            if (TryResolveFromSlot(slotKey, existingSlot, plugin, out var cachedWrap))
                return cachedWrap;
        }

        if (Volatile.Read(ref DiskIndexState) != 2)
        {
            StartDiskIndexIfNeeded();
            if (plugin is not null)
            {
                var earlyLocalKey = new LocalPluginKey(plugin.Manifest.WorkingPluginId, resolvedName, plugin.Version);
                if (LocalTextures.TryGetValue(earlyLocalKey, out var earlyLocal) && earlyLocal is not null)
                {
                    TryResolveLocalTexture(slotKey, earlyLocalKey, earlyLocal, out var earlyWrap);
                    return earlyWrap;
                }
            }
            return null;
        }

        if (plugin is not null)
        {
            var localKey = new LocalPluginKey(plugin.Manifest.WorkingPluginId, resolvedName, plugin.Version);
            if (!LocalTextures.TryGetValue(localKey, out var localTexture))
            {
                var directory = GetPluginDirectory(plugin);
                if (directory is null)
                {
                    LocalTextures.Add(localKey, null);
                }
                else
                {
                    QueueLocalIconProbe(localKey, GetPrefix(resolvedName), directory);
                    return null;
                }
            }
            if (localTexture is not null)
            {
                if (TryResolveLocalTexture(slotKey, localKey, localTexture, out var localWrap))
                    return localWrap;
            }
        }

        var normalizedOfficialURL = TryNormalizeHTTPURL(officialURL, out var validOfficialURL) ? validOfficialURL : null;
        var waitingForRemote = false;
        var url = plugin is not null ? GetIconURL(plugin, out waitingForRemote) ?? normalizedOfficialURL : normalizedOfficialURL;
        var prefix = GetPrefix(resolvedName);
        var existingDiskPath = DiskFilesByPrefix.GetValueOrDefault(prefix);

        string targetPath;
        string? legacyMigrationSource = null;
        if (url is not null)
        {
            targetPath = BuildCachePath(prefix, $"{resolvedName}\0{url}");
            if (existingDiskPath is not null &&
                !string.Equals(existingDiskPath, targetPath, StringComparison.OrdinalIgnoreCase) &&
                plugin?.Version is { } version)
            {
                var legacyPath = BuildCachePath(prefix, $"{resolvedName}\0{version}\0{url}");
                if (string.Equals(existingDiskPath, legacyPath, StringComparison.OrdinalIgnoreCase))
                    legacyMigrationSource = existingDiskPath;
            }
        }
        else if (plugin is null)
        {
            ResolvedSlots[slotKey] = new();
            return null;
        }
        else if (existingDiskPath is not null)
        {
            targetPath = existingDiskPath;
        }
        else
        {
            var fallbackSource = $"{plugin.Manifest.WorkingPluginId}\0{plugin.Manifest.InstalledFromUrl}\0{plugin.Manifest.Dip17Channel}";
            targetPath = BuildCachePath(prefix, $"{resolvedName}\0{fallbackSource}");
        }

        if (!CachedIcons.TryGetValue(targetPath, out var cached))
        {
            cached = new(targetPath, prefix, plugin is null && officialURL is not null);
            CachedIcons.Add(targetPath, cached);
            if (existingDiskPath is not null &&
                string.Equals(existingDiskPath, targetPath, StringComparison.OrdinalIgnoreCase))
            {
                cached.Texture = DalamudServices.TextureProvider.GetFromFile(targetPath);
                RecordActiveDiskPath(prefix, targetPath, scanDirectory: false);
            }
            else if (existingDiskPath is not null)
            {
                cached.FallbackTexture = DalamudServices.TextureProvider.GetFromFile(existingDiskPath);
                if (legacyMigrationSource is not null)
                {
                    cached.SaveTask = MigrateLegacyIconAsync(legacyMigrationSource, targetPath, cached, CacheLifetime.CancellationToken);
                    CacheLifetime.Track(cached.SaveTask);
                }
            }
        }

        var slot = new ResolvedIconSlot
        {
            Cached           = cached,
            URL              = url,
            WaitingForRemote = waitingForRemote
        };
        ResolvedSlots[slotKey] = slot;
        return ResolveFromCachedIcon(cached, url, waitingForRemote, plugin);
    }

    internal static ValueTask DisposeAsync() => CacheLifetime.DisposeAsync();

    private static bool TryResolveFromSlot
    (
        IconSlotKey              slotKey,
        ResolvedIconSlot         slot,
        IExposedPlugin?          plugin,
        out IDalamudTextureWrap? wrap
    )
    {
        if (slot.LocalTexture is { } localTexture)
        {
            if (localTexture.TryGetWrap(out var localWrap, out var localError) && IsUsableTexture(localWrap))
            {
                wrap = localWrap;
                return true;
            }
            if (localError is null && localWrap is null)
            {
                wrap = null;
                return true;
            }
            if (plugin is not null)
                LocalTextures[new LocalPluginKey(plugin.Manifest.WorkingPluginId, plugin.InternalName, plugin.Version)] = null;
            ResolvedSlots.Remove(slotKey);
            wrap = null;
            return false;
        }

        if (slot.Cached is { } cached)
        {
            if (cached.Evicted)
            {
                ResolvedSlots.Remove(slotKey);
                wrap = null;
                return false;
            }
            wrap = ResolveFromCachedIcon(cached, slot.URL, slot.WaitingForRemote, plugin);
            return true;
        }

        wrap = null;
        return true;
    }

    private static bool TryResolveLocalTexture
    (
        IconSlotKey              slotKey,
        LocalPluginKey           localKey,
        ISharedImmediateTexture  localTexture,
        out IDalamudTextureWrap? wrap
    )
    {
        if (localTexture.TryGetWrap(out var localWrap, out var error) && IsUsableTexture(localWrap))
        {
            ResolvedSlots[slotKey] = new() { LocalTexture = localTexture };
            wrap                   = localWrap;
            return true;
        }
        if (error is null && localWrap is null)
        {
            ResolvedSlots[slotKey] = new() { LocalTexture = localTexture };
            wrap                   = null;
            return true;
        }
        LocalTextures[localKey] = null;
        wrap                    = null;
        return false;
    }

    private static IDalamudTextureWrap? ResolveFromCachedIcon
    (
        CachedIcon      cached,
        string?         url,
        bool            waitingForRemote,
        IExposedPlugin? plugin
    )
    {
        if (cached.SaveTask is { IsCompleted: true } saveTask)
        {
            cached.SaveTask = null;
            if (saveTask.IsCompletedSuccessfully && saveTask.Result && !cached.Evicted)
            {
                DalamudServices.TextureSubstitution.InvalidatePaths([cached.Path]);
                cached.Texture         = DalamudServices.TextureProvider.GetFromFile(cached.Path);
                cached.FallbackTexture = null;
                RecordActiveDiskPath(cached.Prefix, cached.Path, scanDirectory: true);
            }
        }

        if (cached.Texture is { } texture)
        {
            if (texture.TryGetWrap(out var wrap, out var error) && IsUsableTexture(wrap))
                return wrap;
            if (error is null && wrap is null)
                return null;

            cached.Texture = null;
            if (DiskFilesByPrefix.TryGetValue(cached.Prefix, out var recorded) &&
                string.Equals(recorded, cached.Path, StringComparison.OrdinalIgnoreCase))
                DiskFilesByPrefix.Remove(cached.Prefix);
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
        else if (plugin is not null && !waitingForRemote && cached.SaveTask is null &&
                 Environment.TickCount64 >= cached.NextHostLookup &&
                 LocalPluginField?.GetValue(plugin) is { } localPlugin && TryGetIconMethod is not null)
        {
            IDalamudTextureWrap? resolved = null;
            try
            {
                object?[] arguments = TryGetIconMethod.GetParameters().Length switch
                {
                    4 => [localPlugin, plugin.Manifest, null, null],
                    5 => [localPlugin, plugin.Manifest, false, null, null],
                    _ => []
                };
                if (arguments.Length > 0 && TryGetIconMethod.Invoke(ImageCache, arguments) is true)
                    resolved = arguments[^2] as IDalamudTextureWrap;
            }
            catch (Exception ex) when (ex is TargetInvocationException or TargetParameterCountException or ArgumentException)
            {
                cached.HostLookupBackoffMilliseconds = 60_000;
                cached.NextHostLookup                = Environment.TickCount64 + 60_000;
                DLog.Debug($"Failed to read the Dalamud icon for {plugin.InternalName}", ex);
                return TryGetFallbackWrap(cached);
            }

            if (IsUsableTexture(resolved))
            {
                cached.HostLookupBackoffMilliseconds = HOST_LOOKUP_INITIAL_BACKOFF_MS;
                if (Environment.TickCount64 >= cached.RetryAfter)
                {
                    cached.RetryAfter = Environment.TickCount64 + 60_000;
                    cached.SaveTask   = SaveIconAsync(resolved, cached, CacheLifetime.CancellationToken);
                    CacheLifetime.Track(cached.SaveTask);
                }
                return resolved;
            }

            var delay = cached.HostLookupBackoffMilliseconds;
            cached.NextHostLookup                = Environment.TickCount64 + delay;
            cached.HostLookupBackoffMilliseconds = Math.Min(delay * 2, 60_000);
        }

        return TryGetFallbackWrap(cached);
    }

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
            if (CacheLifetime.IsStopping)
                return;
            if (Volatile.Read(ref HasPendingWork) != 0)
                ApplyPendingWork();
            StartPruneOnMainThread();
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

    private static InstalledPluginSnapshot[] CaptureInstalledPluginsSnapshot()
    {
        var installed = DalamudServices.PluginInterface.InstalledPlugins;
        var snapshots = new List<InstalledPluginSnapshot>();
        foreach (var plugin in installed)
        {
            var key = new LocalPluginKey(plugin.Manifest.WorkingPluginId, plugin.InternalName, plugin.Version);
            snapshots.Add(new(key, GetPrefix(plugin.InternalName), GetPluginDirectory(plugin)));
        }
        return snapshots.ToArray();
    }

    private static void StartDiskIndexIfNeeded()
    {
        if (CacheLifetime.IsStopping || Interlocked.CompareExchange(ref DiskIndexState, 1, 0) != 0)
            return;

        var snapshots = IsPluginsReady() ? CaptureInstalledPluginsSnapshot() : null;
        CacheLifetime.RunBackground(cancellationToken =>
        {
            var diskFiles = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            PruneResult? pruneResult = null;
            try
            {
                if (Directory.Exists(CacheDirectory))
                {
                    var newestByPrefix = new Dictionary<string, (string Path, DateTime LastWriteUtc)>(StringComparer.OrdinalIgnoreCase);
                    var staleFiles = new List<string>();
                    try
                    {
                        foreach (var path in Directory.EnumerateFiles(CacheDirectory))
                        {
                            if (cancellationToken.IsCancellationRequested)
                                return Task.CompletedTask;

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
                        diskFiles[prefix] = entry.Path;

                    foreach (var stale in staleFiles)
                    {
                        if (cancellationToken.IsCancellationRequested)
                            return Task.CompletedTask;
                        TryDeleteFile(stale);
                    }
                }

                if (snapshots is { Length: > 0 })
                    pruneResult = BuildPruneResultInBackground(snapshots, diskFiles, cancellationToken);
            }
            finally
            {
                if (cancellationToken.IsCancellationRequested)
                {
                    Interlocked.CompareExchange(ref DiskIndexState, 0, 1);
                }
                else
                {
                    lock (PendingLock)
                        PendingDiskIndex = new(diskFiles, pruneResult);
                    Interlocked.Exchange(ref HasPendingWork, 1);
                }
            }
            return Task.CompletedTask;
        });
    }

    private static void StartPruneOnMainThread()
    {
        if (CacheLifetime.IsStopping)
            return;
        if (Volatile.Read(ref DiskIndexState) != 2)
        {
            PrunePending = true;
            StartDiskIndexIfNeeded();
            return;
        }
        if (!IsPluginsReady())
        {
            InitialPrunePending = true;
            return;
        }
        if (Interlocked.CompareExchange(ref PruneInFlight, 1, 0) != 0)
        {
            PrunePending = true;
            return;
        }

        var snapshots = CaptureInstalledPluginsSnapshot();
        // 避免启动早期尚未就绪的空快照误删已有图标缓存。
        if (snapshots.Length == 0)
        {
            Interlocked.Exchange(ref PruneInFlight, 0);
            return;
        }

        CacheLifetime.RunBackground(cancellationToken =>
        {
            try
            {
                var result = BuildPruneResultInBackground(snapshots, null, cancellationToken);
                if (!cancellationToken.IsCancellationRequested && result is not null)
                {
                    lock (PendingLock)
                        PendingPrune = result;
                    Interlocked.Exchange(ref HasPendingWork, 1);
                    _ = DalamudServices.Framework.RunOnTick(() =>
                    {
                        if (!CacheLifetime.IsStopping && Volatile.Read(ref HasPendingWork) != 0)
                            ApplyPendingWork();
                    });
                }
            }
            finally
            {
                Interlocked.Exchange(ref PruneInFlight, 0);
            }
            return Task.CompletedTask;
        });
    }

    private static PruneResult? BuildPruneResultInBackground
    (
        InstalledPluginSnapshot[]   snapshots,
        Dictionary<string, string>? indexedDiskFiles,
        CancellationToken           cancellationToken
    )
    {
        var installedPrefixes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var localIconPrefixes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var installedLocalKeys = new HashSet<LocalPluginKey>();
        var localPaths = new Dictionary<LocalPluginKey, string?>();

        foreach (var snapshot in snapshots)
        {
            if (cancellationToken.IsCancellationRequested)
                return null;

            installedPrefixes.Add(snapshot.Prefix);
            installedLocalKeys.Add(snapshot.Key);
            if (!localPaths.TryGetValue(snapshot.Key, out var path))
            {
                path = FindLocalIconPath(snapshot.Directory);
                localPaths.Add(snapshot.Key, path);
            }
            if (path is not null)
                localIconPrefixes.Add(snapshot.Prefix);
        }

        if (indexedDiskFiles is not null && indexedDiskFiles.Count > 0)
        {
            var stalePrefixes = new List<string>();
            foreach (var (prefix, path) in indexedDiskFiles)
            {
                if (cancellationToken.IsCancellationRequested)
                    return null;
                if (!installedPrefixes.Contains(prefix) || localIconPrefixes.Contains(prefix))
                {
                    stalePrefixes.Add(prefix);
                    TryDeleteFile(path);
                }
            }
            foreach (var prefix in stalePrefixes)
                indexedDiskFiles.Remove(prefix);
        }

        return new(localPaths, installedPrefixes, localIconPrefixes, installedLocalKeys);
    }

    private static void QueueLocalIconProbe
    (
        LocalPluginKey localKey,
        string         prefix,
        string         directory
    )
    {
        if (CacheLifetime.IsStopping || !LocalProbesInFlight.Add(localKey))
            return;

        CacheLifetime.RunBackground(cancellationToken =>
        {
            var path = FindLocalIconPath(directory);
            if (cancellationToken.IsCancellationRequested)
                return Task.CompletedTask;

            lock (PendingLock)
                PendingLocalProbes.Add((localKey, prefix, path));
            Interlocked.Exchange(ref HasPendingWork, 1);
            return Task.CompletedTask;
        });
    }

    private static void ApplyPendingWork()
    {
        DiskIndexResult? diskIndex;
        PruneResult? prune;
        Dictionary<(string Source, string InternalName), string>? remoteURLs;
        bool remoteRetry;
        (LocalPluginKey Key, string Prefix, string? Path)[]? localProbes = null;

        lock (PendingLock)
        {
            Interlocked.Exchange(ref HasPendingWork, 0);
            diskIndex             = PendingDiskIndex;
            PendingDiskIndex      = null;
            prune                 = PendingPrune;
            PendingPrune          = null;
            remoteURLs            = PendingRemoteIconURLs;
            PendingRemoteIconURLs = null;
            remoteRetry           = PendingRemoteRetry;
            PendingRemoteRetry    = false;
            if (PendingLocalProbes.Count > 0)
            {
                localProbes = PendingLocalProbes.ToArray();
                PendingLocalProbes.Clear();
            }
        }

        var invalidateSlots = false;

        if (diskIndex is not null)
        {
            foreach (var (prefix, path) in diskIndex.DiskFiles)
                DiskFilesByPrefix.TryAdd(prefix, path);

            if (diskIndex.Prune is not null)
                ApplyPruneResult(diskIndex.Prune);
            else
                InitialPrunePending = true;

            Interlocked.Exchange(ref DiskIndexState, 2);
            invalidateSlots = true;
        }

        if (prune is not null)
        {
            ApplyPruneResult(prune);
            invalidateSlots = true;
        }

        if (localProbes is not null)
        {
            List<string>? obsoleteFiles = null;
            foreach (var (key, prefix, path) in localProbes)
            {
                LocalProbesInFlight.Remove(key);
                var texture = path is null ? null : DalamudServices.TextureProvider.GetFromFile(path);
                LocalTextures[key] = texture;
                if (texture is not null && Volatile.Read(ref DiskIndexState) == 2 &&
                    DiskFilesByPrefix.Remove(prefix, out var obsoletePath))
                {
                    obsoleteFiles ??= [];
                    obsoleteFiles.Add(obsoletePath);
                }
            }
            if (obsoleteFiles is not null)
                QueueDeleteFiles(obsoleteFiles);
            invalidateSlots = true;
        }

        if (remoteURLs is not null)
        {
            RemoteIconURLs = remoteURLs;
            foreach (var entry in CachedIcons.Values)
            {
                if (entry.Texture is null)
                {
                    entry.NextHostLookup                = 0;
                    entry.HostLookupBackoffMilliseconds = HOST_LOOKUP_INITIAL_BACKOFF_MS;
                }
            }
            invalidateSlots = true;
        }
        else if (remoteRetry)
        {
            invalidateSlots = true;
        }

        if (invalidateSlots)
            ResolvedSlots.Clear();

        if (PrunePending && Volatile.Read(ref DiskIndexState) == 2 && Volatile.Read(ref PruneInFlight) == 0)
        {
            PrunePending = false;
            StartPruneOnMainThread();
        }
    }

    private static void ApplyPruneResult(PruneResult prune)
    {
        foreach (var (localKey, path) in prune.LocalPaths)
        {
            LocalProbesInFlight.Remove(localKey);
            if (!LocalTextures.ContainsKey(localKey))
                LocalTextures.Add(localKey, path is null ? null : DalamudServices.TextureProvider.GetFromFile(path));
        }

        var staleLocalKeys = LocalTextures.Keys.Where(key => !prune.InstalledLocalKeys.Contains(key)).ToList();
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
            if (!prune.InstalledPrefixes.Contains(entry.Prefix) || prune.LocalIconPrefixes.Contains(entry.Prefix))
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
            if (!prune.InstalledPrefixes.Contains(prefix) || prune.LocalIconPrefixes.Contains(prefix))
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

        if (previous is not null && !string.Equals(previous, activePath, StringComparison.OrdinalIgnoreCase))
            QueueDeleteFiles([previous]);
        if (scanDirectory)
            QueueCleanupPrefixFiles(prefix, activePath);
    }

    private static void QueueCleanupPrefixFiles(string prefix, string activePath)
    {
        if (CacheLifetime.IsStopping)
            return;

        CacheLifetime.RunBackground(cancellationToken =>
        {
            if (!Directory.Exists(CacheDirectory))
                return Task.CompletedTask;

            try
            {
                foreach (var path in Directory.EnumerateFiles(CacheDirectory, prefix + "*.png"))
                {
                    if (cancellationToken.IsCancellationRequested)
                        break;
                    if (!string.Equals(path, activePath, StringComparison.OrdinalIgnoreCase) &&
                        TryGetCachePrefix(Path.GetFileName(path), out _))
                        TryDeleteFile(path);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                DLog.Debug("Failed to enumerate stale plugin icons", ex);
            }
            return Task.CompletedTask;
        });
    }

    private static Task<bool> MigrateLegacyIconAsync
    (
        string            legacyPath,
        string            targetPath,
        CachedIcon        cached,
        CancellationToken cancellationToken
    ) => Task.Run(() =>
    {
        if (cancellationToken.IsCancellationRequested || cached.Evicted)
            return false;

        try
        {
            if (File.Exists(targetPath))
                return true;
            if (!File.Exists(legacyPath))
                return false;
            File.Move(legacyPath, targetPath, overwrite: true);
            return !cached.Evicted;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            DLog.Debug("Failed to migrate legacy versioned plugin icon", ex);
            return false;
        }
    }, cancellationToken);

    private static string? GetIconURL(IExposedPlugin plugin, out bool waitingForRemote)
    {
        waitingForRemote = false;
        if (TryNormalizeHTTPURL(plugin.Manifest.IconUrl, out var manifestURL))
            return manifestURL;
        if (plugin.IsDev)
            return null;

        var installedSource = plugin.Manifest.InstalledFromUrl;
        if (Volatile.Read(ref RemoteIconsDirty) != 0 || Volatile.Read(ref RemoteRefreshInFlight) != 0)
        {
            StartRemoteIconRefreshIfNeeded();
            if (RemoteIconURLs.TryGetValue((installedSource, plugin.InternalName), out var pendingURL))
                return pendingURL;
            if (Volatile.Read(ref RemoteRefreshInFlight) != 0)
            {
                waitingForRemote = true;
                return null;
            }
        }

        if (RemoteIconURLs.TryGetValue((installedSource, plugin.InternalName), out var url))
            return url;

        if (GetPluginIconURLMethod is not null && ImageCache is not null)
        {
            try
            {
                object?[] arguments;
                if (PluginImageSourceCtor is not null)
                {
                    var source = PluginImageSourceCtor.Invoke([
                        plugin.Manifest.WorkingPluginId.ToString(),
                        plugin.InternalName,
                        plugin.Manifest.IconUrl,
                        plugin.Manifest.ImageUrls,
                        plugin.Manifest.Dip17Channel,
                        null
                    ]);
                    arguments = [source];
                }
                else
                {
                    arguments = GetPluginIconURLMethod.GetParameters().Length switch
                    {
                        1 => [plugin.Manifest],
                        2 => [plugin.Manifest, !string.IsNullOrEmpty(installedSource)],
                        _ => []
                    };
                }

                var target = GetPluginIconURLMethod.IsStatic ? null : ImageCache;
                if (arguments.Length > 0 && GetPluginIconURLMethod.Invoke(target, arguments) is string hostURL &&
                    TryNormalizeHTTPURL(hostURL, out var normalizedHostURL))
                    return normalizedHostURL;
            }
            catch (Exception ex) when (ex is TargetInvocationException or TargetParameterCountException or InvalidOperationException or ArgumentException)
            {
                DLog.Debug($"Failed to resolve host icon URL for {plugin.InternalName}", ex);
            }
        }

        return null;
    }

    private static void StartRemoteIconRefreshIfNeeded()
    {
        if (CacheLifetime.IsStopping)
            return;
        if (AvailablePluginsProperty is null || PluginManager is null)
        {
            Interlocked.Exchange(ref RemoteIconsDirty, 0);
            return;
        }
        if (Environment.TickCount64 < Volatile.Read(ref NextRemoteRefreshTick))
            return;
        if (Interlocked.CompareExchange(ref RemoteRefreshInFlight, 1, 0) != 0)
            return;

        Interlocked.Exchange(ref RemoteIconsDirty, 0);
        CacheLifetime.RunBackground(cancellationToken =>
        {
            Dictionary<(string Source, string InternalName), string>? nextURLs = null;
            var retry = false;
            try
            {
                var map = new Dictionary<(string Source, string InternalName), string>();
                if (AvailablePluginsProperty.GetValue(PluginManager) is IEnumerable<IPluginManifest> manifests)
                {
                    foreach (var manifest in manifests)
                    {
                        if (cancellationToken.IsCancellationRequested)
                            return Task.CompletedTask;
                        if (!TryNormalizeHTTPURL(manifest.IconUrl, out var remoteURL))
                            continue;

                        var repository = GetSourceRepoProperty(manifest)?.GetValue(manifest);
                        if (repository is null)
                            continue;

                        var pluginMasterURLProp = GetPluginMasterURLProperty(repository);
                        var source = pluginMasterURLProp?.GetValue(repository) as string ?? string.Empty;
                        map.TryAdd((source, manifest.InternalName), remoteURL);
                    }
                }
                nextURLs = map;
            }
            catch (Exception ex) when (ex is TargetInvocationException or InvalidOperationException)
            {
                Volatile.Write(ref NextRemoteRefreshTick, Environment.TickCount64 + 1_000);
                Interlocked.Exchange(ref RemoteIconsDirty, 1);
                retry = true;
                DLog.Debug("Failed to read available plugin icons", ex);
            }
            finally
            {
                Interlocked.Exchange(ref RemoteRefreshInFlight, 0);
                if (!cancellationToken.IsCancellationRequested && (nextURLs is not null || retry))
                {
                    lock (PendingLock)
                    {
                        if (nextURLs is not null)
                            PendingRemoteIconURLs = nextURLs;
                        if (retry)
                            PendingRemoteRetry = true;
                    }
                    Interlocked.Exchange(ref HasPendingWork, 1);
                }
            }
            return Task.CompletedTask;
        });
    }

    private static PropertyInfo? GetSourceRepoProperty(IPluginManifest manifest)
    {
        var manifestType = manifest.GetType();
        if (SourceRepoOwnerType != manifestType)
        {
            SourceRepoProperty  = manifestType.GetProperty("SourceRepo", INSTANCE_MEMBER_FLAGS);
            SourceRepoOwnerType = manifestType;
        }
        return SourceRepoProperty;
    }

    private static PropertyInfo? GetPluginMasterURLProperty(object repository)
    {
        var repositoryType = repository.GetType();
        if (RepositoryOwnerType != repositoryType)
        {
            PluginMasterURLProperty = repositoryType.GetProperty("PluginMasterUrl", INSTANCE_MEMBER_FLAGS);
            RepositoryOwnerType     = repositoryType;
        }
        return PluginMasterURLProperty;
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
        if (!AtomicFile.TryDelete(path))
            DLog.Debug($"Failed to delete plugin icon cache: {path}");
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

    private static string? GetPluginDirectory(IExposedPlugin plugin)
    {
        var localPlugin = LocalPluginField?.GetValue(plugin);
        return localPlugin is null ? null : (PluginFileProperty?.GetValue(localPlugin) as FileInfo)?.DirectoryName;
    }

    private static string? FindLocalIconPath(string? directory)
    {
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

    private readonly record struct LocalPluginKey(Guid ID, string Name, Version Version);

    private readonly struct IconSlotKey : IEquatable<IconSlotKey>
    {
        private readonly Guid     workingPluginID;
        private readonly string   internalName;
        private readonly Version? version;
        private readonly string?  officialURL;

        public IconSlotKey
        (
            Guid     workingPluginID,
            string   internalName,
            Version? version,
            string?  officialURL
        )
        {
            this.workingPluginID = workingPluginID;
            this.internalName    = internalName;
            this.version         = version;
            this.officialURL     = officialURL;
        }

        public bool Equals(IconSlotKey other) =>
            workingPluginID == other.workingPluginID &&
            string.Equals(internalName, other.internalName, StringComparison.Ordinal) &&
            Equals(version, other.version) &&
            string.Equals(officialURL, other.officialURL, StringComparison.Ordinal);

        public override bool Equals(object? obj) => obj is IconSlotKey other && Equals(other);

        public override int GetHashCode() => HashCode.Combine(workingPluginID, internalName, version, officialURL);
    }

    private readonly record struct InstalledPluginSnapshot
    (
        LocalPluginKey Key,
        string         Prefix,
        string?        Directory
    );

    private sealed class ResolvedIconSlot
    {
        public ISharedImmediateTexture? LocalTexture;
        public CachedIcon?              Cached;
        public string?                  URL;
        public bool                     WaitingForRemote;
    }

    private sealed class DiskIndexResult
    (
        Dictionary<string, string> diskFiles,
        PruneResult?               prune
    )
    {
        public Dictionary<string, string> DiskFiles { get; } = diskFiles;
        public PruneResult?               Prune     { get; } = prune;
    }

    private sealed class PruneResult
    (
        Dictionary<LocalPluginKey, string?> localPaths,
        HashSet<string>                     installedPrefixes,
        HashSet<string>                     localIconPrefixes,
        HashSet<LocalPluginKey>             installedLocalKeys
    )
    {
        public Dictionary<LocalPluginKey, string?> LocalPaths         { get; } = localPaths;
        public HashSet<string>                     InstalledPrefixes  { get; } = installedPrefixes;
        public HashSet<string>                     LocalIconPrefixes  { get; } = localIconPrefixes;
        public HashSet<LocalPluginKey>             InstalledLocalKeys { get; } = installedLocalKeys;
    }

    private sealed class CachedIcon(string path, string prefix, bool isOfficialURL)
    {
        public string                   Path                          { get; } = path;
        public string                   Prefix                        { get; } = prefix;
        public bool                     IsOfficialURL                 { get; } = isOfficialURL;
        public ISharedImmediateTexture? Texture;
        public ISharedImmediateTexture? FallbackTexture;
        public Task<bool>?              SaveTask;
        public long                     RetryAfter;
        public long                     NextHostLookup;
        public int                      HostLookupBackoffMilliseconds = HOST_LOOKUP_INITIAL_BACKOFF_MS;
        public volatile bool            Evicted;
    }

    #region 常量

    private const BindingFlags INSTANCE_MEMBER_FLAGS =
        BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
    private const int SHA256_HEX_LENGTH               = 64;
    private const int CACHE_FILE_NAME_LENGTH          = SHA256_HEX_LENGTH + 1 + SHA256_HEX_LENGTH + 4;
    private const int MAX_ICON_BYTES                  = 8 * 1024 * 1024;
    private const int HOST_LOOKUP_INITIAL_BACKOFF_MS  = 2_000;

    #endregion
}
