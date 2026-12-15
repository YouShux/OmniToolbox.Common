using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;

namespace OmniToolbox.Data;

internal sealed partial class GameDataSnapshot
{
    private readonly Dictionary<string, byte[]> runtimePackages = new(StringComparer.Ordinal);
    private readonly HashSet<string> installedRuntimeKinds = new(StringComparer.Ordinal);
    private readonly object itemCatalogSync = new();
    private readonly object wikiItemsSync = new();
    private readonly object dungeonSourcesSync = new();
    private readonly object questTurnInsSync = new();
    private Func<string, CancellationToken, byte[]?>? runtimePackageLoader;
    private GameDataPackageIndex? runtimeIndex;
    private ItemCatalogData? itemCatalog;
    private WikiItemData? wikiItems;
    private DungeonSourceData? dungeonSources;
    private QuestTurnInData? questTurnIns;
    private bool startupCompleted;

    internal GameDataPackageIndex RuntimeIndex
    {
        get
        {
            lock (sync)
            {
                ObjectDisposedException.ThrowIf(disposed, this);
                if (runtimeIndex is not null)
                    return runtimeIndex;
                using var stream = typeof(EmbeddedData).Assembly.GetManifestResourceStream("OmniToolbox.Data.Runtime.embedded-index.json")
                    ?? throw new InvalidDataException("Game data runtime index is missing.");
                var index = JsonSerializer.Deserialize<GameDataPackageIndex>(stream, OmniToolbox.IO.OmniJson.SystemTextOptions)
                    ?? throw new InvalidDataException("Game data runtime index is empty.");
                if (index.SchemaVersion != 1 || index.GeneratorVersion != 1 ||
                    !index.Groups.ContainsKey("Supplemental") || !index.Groups.ContainsKey("Community") ||
                    !index.Packages.ContainsKey("item-catalog") || !index.Packages.ContainsKey("item-sources") ||
                    !index.Packages.ContainsKey("dungeon-sources") || !index.Packages.ContainsKey("quest-turnins"))
                    throw new InvalidDataException("Unsupported game data runtime index.");
                runtimeIndex = index;
                return index;
            }
        }
    }

    internal void InstallRuntimePackages(IReadOnlyDictionary<string, byte[]> packages)
    {
        lock (sync)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            foreach (var (kind, bytes) in packages)
            {
                if (!RuntimeIndex.Packages.ContainsKey(kind) || !runtimePackages.TryAdd(kind, bytes))
                    throw new InvalidDataException($"Duplicate or unknown runtime package: {kind}");
                installedRuntimeKinds.Add(kind);
            }
        }
    }

    internal void SetRuntimePackageLoader(Func<string, CancellationToken, byte[]?>? loader)
    {
        lock (sync)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            runtimePackageLoader = loader;
        }
    }

    private void ReleaseRuntimeData()
    {
        startupCompleted = true;
        runtimePackages.Clear();
        lock (itemCatalogSync)
            itemCatalog = null;
        lock (wikiItemsSync)
            wikiItems = null;
        lock (dungeonSourcesSync)
            dungeonSources = null;
        lock (questTurnInsSync)
            questTurnIns = null;
    }

    internal void RegisterSourceFallback(string name, Func<string> readSource)
    {
        lock (sync)
            sourceFallbacks.Add(name, readSource);
    }

    internal ItemCatalogData GetItemCatalog(CancellationToken cancellationToken = default)
    {
        lock (itemCatalogSync)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (itemCatalog is not null)
                return itemCatalog;
            ItemCatalogData loaded;
            if (RequiresSourceConversion("item-catalog"))
            {
                loaded = BuildItemCatalogFromSelected(cancellationToken);
            }
            else
            {
                try
                {
                    loaded = DecodeRuntimePackage<ItemCatalogData>("item-catalog", cancellationToken);
                }
                catch (Exception exception) when (exception is IOException or InvalidDataException or InvalidOperationException && HasSourceFallback("item-catalog"))
                {
                    loaded = BuildItemCatalogFromSelected(cancellationToken);
                }
            }
            if (!Volatile.Read(ref startupCompleted))
                itemCatalog = loaded;
            return loaded;
        }
    }

    internal WikiItemData GetWikiItems(CancellationToken cancellationToken = default)
    {
        lock (wikiItemsSync)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (wikiItems is not null)
                return wikiItems;
            WikiItemData loaded;
            if (RequiresSourceConversion("item-sources"))
            {
                loaded = GameDataPackageBuilder.BuildWikiItems(GetSelected("WikiItemSources.json").Content, cancellationToken);
            }
            else
            {
                try
                {
                    loaded = DecodeRuntimePackage<WikiItemData>("item-sources", cancellationToken);
                }
                catch (Exception exception) when (exception is IOException or InvalidDataException or InvalidOperationException && HasSourceFallback("item-sources"))
                {
                    loaded = GameDataPackageBuilder.BuildWikiItems(GetSelected("WikiItemSources.json").Content, cancellationToken);
                }
            }
            if (!Volatile.Read(ref startupCompleted))
                wikiItems = loaded;
            return loaded;
        }
    }

    internal DungeonSourceData GetDungeonSources(CancellationToken cancellationToken = default)
    {
        lock (dungeonSourcesSync)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (dungeonSources is not null)
                return dungeonSources;
            DungeonSourceData loaded;
            if (RequiresSourceConversion("dungeon-sources"))
            {
                loaded = BuildDungeonSourcesFromSelected(cancellationToken);
            }
            else
            {
                try
                {
                    loaded = DecodeRuntimePackage<DungeonSourceData>("dungeon-sources", cancellationToken);
                }
                catch (Exception exception) when (exception is IOException or InvalidDataException or InvalidOperationException && HasSourceFallback("dungeon-sources"))
                {
                    loaded = BuildDungeonSourcesFromSelected(cancellationToken);
                }
            }
            if (!Volatile.Read(ref startupCompleted))
                dungeonSources = loaded;
            return loaded;
        }
    }

    internal QuestTurnInData GetQuestTurnIns(CancellationToken cancellationToken = default)
    {
        lock (questTurnInsSync)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (questTurnIns is not null)
                return questTurnIns;
            QuestTurnInData loaded;
            if (RequiresSourceConversion("quest-turnins"))
            {
                loaded = GameDataPackageBuilder.BuildQuestTurnIns(new Dictionary<string, string>
                {
                    ["QuestTurnInItems.csv"] = GetSelected("QuestTurnInItems.csv").Content
                }, cancellationToken);
            }
            else
            {
                try
                {
                    loaded = DecodeRuntimePackage<QuestTurnInData>("quest-turnins", cancellationToken);
                }
                catch (Exception exception) when (exception is IOException or InvalidDataException or InvalidOperationException && HasSourceFallback("quest-turnins"))
                {
                    loaded = GameDataPackageBuilder.BuildQuestTurnIns(new Dictionary<string, string>
                    {
                        ["QuestTurnInItems.csv"] = GetSelected("QuestTurnInItems.csv").Content
                    }, cancellationToken);
                }
            }
            if (!Volatile.Read(ref startupCompleted))
                questTurnIns = loaded;
            return loaded;
        }
    }

    private ItemCatalogData BuildItemCatalogFromSelected(CancellationToken cancellationToken) =>
        GameDataPackageBuilder.BuildItemCatalog(new Dictionary<string, string>
        {
            ["ItemSupplement.csv"] = GetSelected("ItemSupplement.csv").Content,
            ["ItemPatch.csv"] = GetSelected("ItemPatch.csv").Content
        }, cancellationToken);

    private DungeonSourceData BuildDungeonSourcesFromSelected(CancellationToken cancellationToken)
    {
        var files = RuntimeIndex.Packages["dungeon-sources"].Inputs.ToDictionary(
            name => name, name => GetSelected(name).Content, StringComparer.Ordinal);
        return GameDataPackageBuilder.BuildDungeonSources(files, cancellationToken);
    }

    private bool HasSourceFallback(string kind)
    {
        lock (sync)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            return RuntimeIndex.Packages[kind].Inputs.All(name => selected.ContainsKey(name) || sourceFallbacks.ContainsKey(name));
        }
    }

    private T DecodeRuntimePackage<T>(string kind, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        byte[]? bytes;
        Func<string, CancellationToken, byte[]?>? loader = null;
        bool cacheInMemory;
        lock (sync)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            cacheInMemory = !startupCompleted;
            if (runtimePackages.TryGetValue(kind, out var existing))
            {
                bytes = existing;
            }
            else if (installedRuntimeKinds.Contains(kind))
            {
                bytes = null;
                loader = runtimePackageLoader;
            }
            else
            {
                bytes = ReadEmbeddedRuntimePackage(kind, cacheInMemory);
            }
        }
        if (bytes is null)
        {
            bytes = loader?.Invoke(kind, cancellationToken);
            if (bytes is null)
            {
                lock (sync)
                {
                    ObjectDisposedException.ThrowIf(disposed, this);
                    bytes = ReadEmbeddedRuntimePackage(kind, !startupCompleted);
                }
            }
        }
        return GameDataPackageCodec.Deserialize<T>(bytes, cancellationToken);
    }

    private bool RequiresSourceConversion(string kind)
    {
        lock (sync)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            return !runtimePackages.ContainsKey(kind) && !installedRuntimeKinds.Contains(kind) &&
                   RuntimeIndex.Packages[kind].Inputs.Any(selected.ContainsKey);
        }
    }

    private byte[] ReadEmbeddedRuntimePackage(string kind, bool cacheInMemory)
    {
        var package = RuntimeIndex.Packages[kind];
        using var stream = typeof(EmbeddedData).Assembly.GetManifestResourceStream("OmniToolbox.Data.Runtime." + package.Name)
            ?? throw new InvalidDataException($"Game data runtime package is missing: {kind}");
        if (stream.Length > 64 * 1024 * 1024)
            throw new InvalidDataException($"Game data runtime package is too large: {kind}");
        using var destination = new MemoryStream((int)stream.Length);
        stream.CopyTo(destination);
        var bytes = destination.ToArray();
        if (!string.Equals(Convert.ToHexString(SHA256.HashData(bytes)), package.SHA256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"Game data runtime package checksum mismatch: {kind}");
        if (cacheInMemory)
            runtimePackages.Add(kind, bytes);
        return bytes;
    }
}
