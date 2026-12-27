using System.Collections.Concurrent;
using System.Collections.Frozen;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Text;
using System.Threading;
using OmniToolbox.Collections;
using OmniToolbox.Commands;
using OmniToolbox.Common.Module.Abstractions;
using OmniToolbox.Config;

namespace OmniToolbox.UI;

public static class OmniLoc
{
    private static readonly object                                           Sync             = new();
    private static readonly ConcurrentDictionary<string, ModuleRegistration> Modules          = new(StringComparer.Ordinal);
    private static FrozenDictionary<string, TextSource>                      Texts;
    private static TextSource[]                                              OfficialSources;
    private static long                                                      ResourceRevision;
    private static int                                                       Language;

    static OmniLoc()
    {
        var texts = new Dictionary<string, TextSource>(StringComparer.Ordinal);
        OfficialSources = ReadResources(typeof(OmniLoc).Assembly).ToArray();
        foreach (var source in OfficialSources)
            foreach (var key in source.SimplifiedChineseKeys)
                texts.Add(key, source);
        Texts = texts.ToFrozenDictionary(StringComparer.Ordinal);
    }

    /// <summary>
    /// 获取词条或语言设置发生变化后的递增版本，用于使显示与搜索缓存失效。
    /// </summary>
    public static long Revision => Interlocked.Read(ref ResourceRevision);

    public static UILanguage CurrentLanguage => (UILanguage)Volatile.Read(ref Language);

    /// <summary>
    /// 在语言、词条注册或模块词条替换完成后通知订阅者。
    /// </summary>
    public static event Action? Changed;

    /// <summary>
    /// 切换共用界面语言，不重新创建或启停模块。
    /// </summary>
    internal static void ApplyLanguage(UILanguage value)
    {
        if (!Enum.IsDefined(value))
            throw new ArgumentOutOfRangeException(nameof(value), value, null);
        if (!IsComplete(value))
            throw new InvalidOperationException(Get("Localization.LanguageIncomplete"));
        foreach (var source in OfficialSources)
            source.SetActiveLanguage(value);
        if (Interlocked.Exchange(ref Language, (int)value) != (int)value)
        {
            Controls.TerritoryCatalog.ClearCache();
            NotifyChanged();
        }
    }

    public static bool IsComplete(UILanguage value)
    {
        UILanguages.GetCode(value);
        return OfficialSources.All(source => source.IsComplete(value));
    }

    public static string Get(string key) => Get(key, CurrentLanguage);

    public static string Get
    (
        string     key,
        UILanguage value
    ) => TryGet(key, value, out var text)
        ? text : throw new KeyNotFoundException($"Official localization key is not registered: {key}");

    /// <summary>
    /// 查询模块自带词条。模块之间的同名键相互隔离，未译语言回退简体或繁体。
    /// </summary>
    public static string Get
    (
        OmniModuleBase owner,
        string         key
    ) => Get(owner, key, CurrentLanguage);

    /// <summary>
    /// 按指定语言查询模块自带词条，未译语言回退简繁；回退词库也缺少该键时明确报错。
    /// </summary>
    public static string Get
    (
        OmniModuleBase owner,
        string         key,
        UILanguage     value
    ) =>
        TryGet(owner, key, value, out var text) ? text
            : throw new KeyNotFoundException($"Module localization key is not registered: {owner.ModuleName}/{key}");

    public static bool TryGet
    (
        OmniModuleBase owner,
        string         key,
        out string     text
    ) =>
        TryGet(owner, key, CurrentLanguage, out text);

    public static bool TryGet
    (
        OmniModuleBase owner,
        string         key,
        UILanguage     value,
        out string     text
    )
    {
        ArgumentNullException.ThrowIfNull(owner);
        if (owner.LocalizationRegistration is { } registration && (registration.IsReadable || owner.IsDisposing))
        {
            var language = registration.Source.IsComplete(value) ? value : GetModuleFallbackLanguage(value);
            if (registration.Source.TryGet(key, language, out text))
            {
                text = OmniCommandCatalog.FormatDisplayText(text, language);
                return true;
            }
        }
        text = string.Empty;
        return false;
    }

    /// <summary>
    /// 尝试按指定语言获取公共词条，能够区分缺失词条与内容恰好等于键名的词条。
    /// </summary>
    public static bool TryGet
    (
        string     key,
        UILanguage value,
        out string text
    )
    {
        if (Volatile.Read(ref Texts).TryGetValue(key, out var source) && source.TryGet(key, value, out text))
        {
            text = OmniCommandCatalog.FormatDisplayText(text, value);
            return true;
        }
        text = string.Empty;
        return false;
    }

    public static string Get(ItemAvailability availability) => Get(availability switch
    {
        ItemAvailability.Obtainable => "Status.Obtainable",
        ItemAvailability.Purchasable => "Status.Purchasable",
        ItemAvailability.Unobtainable => "Status.Unobtainable",
        _ => throw new ArgumentOutOfRangeException(nameof(availability), availability, null)
    });

    /// <summary>
    /// 为候选模块复用已验证的冻结词库，检查命令引用，不立即改变当前生效词条。
    /// </summary>
    internal static ModuleRegistration PrepareModule(OmniModuleBase owner)
    {
        ArgumentNullException.ThrowIfNull(owner);
        var texts = owner.Localization
            ?? throw new InvalidDataException($"Module localization is required: {owner.ModuleName}");
        if (owner.Info.Commands is { } commands)
            foreach (var command in commands)
                if (!texts.Source.HasKey(command.DescriptionKey, UILanguage.SimplifiedChinese))
                    throw new InvalidDataException($"Module command localization is missing: {owner.ModuleName}/{command.DescriptionKey}");
        var registration = new ModuleRegistration(owner.ModuleName, texts.Source);
        owner.LocalizationRegistration = registration;
        return registration;
    }

    /// <summary>
    /// 注册正式加载的模块词条，返回由宿主在卸载时释放的登记对象。
    /// </summary>
    internal static ModuleRegistration RegisterModule(OmniModuleBase owner)
    {
        var registration = PrepareModule(owner);
        registration.Activate();
        registration.Commit();
        return registration;
    }

    internal static TextSource GetOfficialTexts(IReadOnlyDictionary<string, string> resourceKeys)
    {
        ArgumentNullException.ThrowIfNull(resourceKeys);
        if (resourceKeys.Count == 0)
            throw new InvalidDataException("Localization catalog is empty.");
        var official = Volatile.Read(ref Texts);
        var identityKeys = new List<string>(resourceKeys.Count);
        Dictionary<string, string>? aliasedKeys = null;
        var completeMask = 0u;
        foreach (var language in UILanguages.All)
            completeMask |= 1u << (int)language;

        foreach (var (key, resourceID) in resourceKeys)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(key);
            if (!official.TryGetValue(resourceID, out var source))
                throw new KeyNotFoundException($"Official localization key is not registered: {resourceID}");
            completeMask &= source.GetKeyLanguageMask(resourceID);
            if (string.Equals(key, resourceID, StringComparison.Ordinal))
                identityKeys.Add(key);
            else
                (aliasedKeys ??= new(StringComparer.Ordinal)).Add(key, resourceID);
        }

        return new OfficialAliasTextSource(
            identityKeys.Count == 0 ? FrozenSet<string>.Empty : identityKeys.ToFrozenSet(StringComparer.Ordinal),
            aliasedKeys is null ? null : aliasedKeys.ToFrozenDictionary(StringComparer.Ordinal),
            completeMask);
    }

    private static IReadOnlyList<TextSource> ReadResources(Assembly assembly) =>
        ReadResources(assembly.GetManifestResourceNames(), name => assembly.GetManifestResourceStream(name)
            ?? throw new InvalidDataException($"Missing localization resource: {name}"));

    internal static IReadOnlyList<TextSource> ReadResources
    (
        IReadOnlyCollection<string> resourceNames,
        Func<string, Stream>        openResource
    )
    {
        var bundles = new List<string>();
        var groups = new Dictionary<string, Dictionary<UILanguage, string>>(StringComparer.Ordinal);
        foreach (var name in resourceNames.Where(static name => name.StartsWith(RESOURCE_PREFIX, StringComparison.Ordinal)))
        {
            if (name.EndsWith(COMPILED_BUNDLE_SUFFIX, StringComparison.Ordinal))
            {
                bundles.Add(name);
                continue;
            }
            var language = UILanguages.All.Where(language => name.EndsWith("." + UILanguages.GetResourceName(language), StringComparison.Ordinal)).ToArray();
            if (language.Length != 1)
                throw new InvalidDataException($"Unexpected localization resource: {name}");
            var prefix = name[..^(UILanguages.GetResourceName(language[0]).Length + 1)];
            if (!groups.TryGetValue(prefix, out var files))
                groups.Add(prefix, files = new());
            files.Add(language[0], name);
        }
        if (bundles.Count == 0 && groups.Count == 0)
            throw new InvalidDataException("Official localization resources are required.");
        List<TextSource> result = [];
        foreach (var name in bundles.OrderBy(static item => item, StringComparer.Ordinal))
        {
            var bundleName = name;
            result.Add(ReadCompiledBundle(() => openResource(bundleName)));
        }
        foreach (var files in groups.OrderBy(static pair => pair.Key, StringComparer.Ordinal).Select(static pair => pair.Value))
        {
            if (!files.ContainsKey(UILanguage.SimplifiedChinese) || !files.ContainsKey(UILanguage.TraditionalChinese))
                throw new InvalidDataException("Simplified and Traditional localization resources are required.");
            var catalogs = new Dictionary<UILanguage, IReadOnlyDictionary<string, string>>();
            foreach (var (language, name) in files)
            {
                using var stream = openResource(name);
                catalogs.Add(language, XliffResourceParser.Parse(stream, language));
            }
            result.Add(TextSource.Create(catalogs));
        }
        return result;
    }

    private static CompiledBundleTextSource ReadCompiledBundle(Func<Stream> openBundle)
    {
        var initialLanguage = CurrentLanguage;
        using var compressedStream = openBundle();
        var (keyToIndex, keyLanguageMasks, completeLanguages, activeTexts) =
            ParseCompiledBundleInitial(compressedStream, initialLanguage);
        return new(
            openBundle,
            keyToIndex,
            keyLanguageMasks,
            completeLanguages,
            initialLanguage,
            activeTexts,
            new string?[UILanguages.All.Count][]);
    }

    private static (
        FrozenDictionary<string, int> KeyToIndex,
        byte[] KeyLanguageMasks,
        FrozenSet<UILanguage> CompleteLanguages,
        string?[] ActiveTexts) ParseCompiledBundleInitial
    (
        Stream     compressedStream,
        UILanguage initialLanguage
    )
    {
        using var decompressed = new MemoryStream();
        using (var brotli = new BrotliStream(compressedStream, CompressionMode.Decompress, leaveOpen: true))
        {
            var buffer = new byte[65536];
            int read;
            while ((read = brotli.Read(buffer, 0, buffer.Length)) > 0)
            {
                if (decompressed.Length + read > MAX_COMPILED_BUNDLE_BYTES)
                    throw new InvalidDataException("Compiled localization bundle is too large.");
                decompressed.Write(buffer, 0, read);
            }
        }

        decompressed.Position = 0;
        try
        {
            using var reader = new BinaryReader(decompressed, Encoding.UTF8, leaveOpen: true);
            var magic = reader.ReadBytes(4);
            if (magic.Length != 4 || magic[0] != (byte)'O' || magic[1] != (byte)'L' || magic[2] != (byte)'O' || magic[3] != (byte)'C')
                throw new InvalidDataException("Invalid compiled localization bundle header.");
            if (reader.ReadByte() != 1)
                throw new InvalidDataException("Unsupported compiled localization bundle version.");

            var keyCount = reader.Read7BitEncodedInt();
            if (keyCount is <= 0 or > MAX_LOCALIZATION_KEYS)
                throw new InvalidDataException("Invalid compiled localization key count.");

            var keyToIndex = new Dictionary<string, int>(keyCount, StringComparer.Ordinal);
            for (var index = 0; index < keyCount; index++)
                keyToIndex.Add(reader.ReadString(), index);

            var languageCount = reader.Read7BitEncodedInt();
            if (languageCount is < 2 or > 16)
                throw new InvalidDataException("Invalid compiled localization language count.");

            var keyLanguageMasks = new byte[keyCount];
            var activeTexts = new string?[keyCount];
            var validCounts = new int[UILanguages.All.Count];
            var seenLanguages = new HashSet<UILanguage>();
            var rawBuffer = decompressed.GetBuffer();

            for (var langIndex = 0; langIndex < languageCount; langIndex++)
            {
                var language = (UILanguage)reader.ReadByte();
                if (!Enum.IsDefined(language) || !seenLanguages.Add(language))
                    throw new InvalidDataException("Invalid or duplicate language in compiled localization bundle.");
                var entryCount = reader.Read7BitEncodedInt();
                if (entryCount < 0 || entryCount > keyCount)
                    throw new InvalidDataException("Invalid compiled localization entry count.");
                var mode = reader.ReadByte();
                var keep = language == initialLanguage;
                var bit = (byte)(1 << (int)language);
                var validCount = 0;

                if (mode == 0)
                {
                    if (entryCount != keyCount)
                        throw new InvalidDataException("Dense compiled localization catalog count mismatch.");
                    for (var index = 0; index < keyCount; index++)
                    {
                        if (keep)
                        {
                            var text = reader.ReadString();
                            if (!string.IsNullOrWhiteSpace(text))
                            {
                                activeTexts[index] = text;
                                keyLanguageMasks[index] |= bit;
                                validCount++;
                            }
                        }
                        else if (ReadAndSkipHasNonWhiteSpaceUtf8(reader, rawBuffer))
                        {
                            keyLanguageMasks[index] |= bit;
                            validCount++;
                        }
                    }
                }
                else if (mode == 1)
                {
                    for (var index = 0; index < entryCount; index++)
                    {
                        var keyIndex = reader.Read7BitEncodedInt();
                        if ((uint)keyIndex >= (uint)keyCount)
                            throw new InvalidDataException("Compiled localization key index out of range.");
                        if (keep)
                        {
                            var text = reader.ReadString();
                            if (!string.IsNullOrWhiteSpace(text))
                            {
                                activeTexts[keyIndex] = text;
                                keyLanguageMasks[keyIndex] |= bit;
                                validCount++;
                            }
                        }
                        else if (ReadAndSkipHasNonWhiteSpaceUtf8(reader, rawBuffer))
                        {
                            keyLanguageMasks[keyIndex] |= bit;
                            validCount++;
                        }
                    }
                }
                else
                {
                    throw new InvalidDataException("Unsupported compiled localization storage mode.");
                }

                if ((uint)(int)language < (uint)validCounts.Length)
                    validCounts[(int)language] = validCount;
            }

            if (decompressed.Position != decompressed.Length)
                throw new InvalidDataException("Unexpected trailing data in compiled localization bundle.");
            if (!seenLanguages.Contains(UILanguage.SimplifiedChinese) || !seenLanguages.Contains(UILanguage.TraditionalChinese))
                throw new InvalidDataException("Localization requires Simplified and Traditional source catalogs.");

            var sourceCount = validCounts[(int)UILanguage.SimplifiedChinese];
            var completeLanguages = UILanguages.All
                .Where(language => (uint)(int)language < (uint)validCounts.Length && validCounts[(int)language] == sourceCount)
                .ToFrozenSet();

            return (keyToIndex.ToFrozenDictionary(StringComparer.Ordinal), keyLanguageMasks, completeLanguages, activeTexts);
        }
        catch (EndOfStreamException exception)
        {
            throw new InvalidDataException("Truncated compiled localization bundle.", exception);
        }
    }

    private static bool ReadAndSkipHasNonWhiteSpaceUtf8
    (
        BinaryReader reader,
        byte[]       rawBuffer
    )
    {
        var byteLength = reader.Read7BitEncodedInt();
        var start = reader.BaseStream.Position;
        if (byteLength < 0 || start + byteLength > reader.BaseStream.Length)
            throw new EndOfStreamException("Compiled localization string exceeds bundle length.");
        reader.BaseStream.Position = start + byteLength;
        if (byteLength == 0)
            return false;

        var span = rawBuffer.AsSpan((int)start, byteLength);
        while (!span.IsEmpty)
        {
            var b = span[0];
            if (b < 0x80)
            {
                if (!char.IsWhiteSpace((char)b))
                    return true;
                span = span[1..];
                continue;
            }

            if (Rune.DecodeFromUtf8(span, out var rune, out var consumed) != System.Buffers.OperationStatus.Done || consumed <= 0)
                return true;
            if (!Rune.IsWhiteSpace(rune))
                return true;
            span = span[consumed..];
        }

        return false;
    }

    private static string?[] ParseCompiledBundleLanguage
    (
        Stream     compressedStream,
        UILanguage targetLanguage,
        int        expectedKeyCount
    )
    {
        using var decompressed = new MemoryStream();
        using (var brotli = new BrotliStream(compressedStream, CompressionMode.Decompress, leaveOpen: true))
        {
            var buffer = new byte[65536];
            int read;
            while ((read = brotli.Read(buffer, 0, buffer.Length)) > 0)
            {
                if (decompressed.Length + read > MAX_COMPILED_BUNDLE_BYTES)
                    throw new InvalidDataException("Compiled localization bundle is too large.");
                decompressed.Write(buffer, 0, read);
            }
        }

        decompressed.Position = 0;
        try
        {
            using var reader = new BinaryReader(decompressed, Encoding.UTF8, leaveOpen: true);
            var magic = reader.ReadBytes(4);
            if (magic.Length != 4 || magic[0] != (byte)'O' || magic[1] != (byte)'L' || magic[2] != (byte)'O' || magic[3] != (byte)'C')
                throw new InvalidDataException("Invalid compiled localization bundle header.");
            if (reader.ReadByte() != 1)
                throw new InvalidDataException("Unsupported compiled localization bundle version.");

            var keyCount = reader.Read7BitEncodedInt();
            if (keyCount != expectedKeyCount)
                throw new InvalidDataException("Compiled localization key count mismatch.");
            for (var index = 0; index < keyCount; index++)
                SkipBinaryString(reader);

            var languageCount = reader.Read7BitEncodedInt();
            if (languageCount is < 2 or > 16)
                throw new InvalidDataException("Invalid compiled localization language count.");
            var texts = new string?[keyCount];
            for (var langIndex = 0; langIndex < languageCount; langIndex++)
            {
                var language = (UILanguage)reader.ReadByte();
                var entryCount = reader.Read7BitEncodedInt();
                if (entryCount < 0 || entryCount > keyCount)
                    throw new InvalidDataException("Invalid compiled localization entry count.");
                var mode = reader.ReadByte();
                var keep = language == targetLanguage;
                if (mode == 0)
                {
                    if (entryCount != keyCount)
                        throw new InvalidDataException("Dense compiled localization catalog count mismatch.");
                    for (var index = 0; index < keyCount; index++)
                    {
                        if (keep)
                        {
                            var text = reader.ReadString();
                            if (!string.IsNullOrWhiteSpace(text))
                                texts[index] = text;
                        }
                        else
                        {
                            SkipBinaryString(reader);
                        }
                    }
                }
                else if (mode == 1)
                {
                    for (var index = 0; index < entryCount; index++)
                    {
                        var keyIndex = reader.Read7BitEncodedInt();
                        if ((uint)keyIndex >= (uint)keyCount)
                            throw new InvalidDataException("Compiled localization key index out of range.");
                        if (keep)
                        {
                            var text = reader.ReadString();
                            if (!string.IsNullOrWhiteSpace(text))
                                texts[keyIndex] = text;
                        }
                        else
                        {
                            SkipBinaryString(reader);
                        }
                    }
                }
                else
                {
                    throw new InvalidDataException("Unsupported compiled localization storage mode.");
                }

                if (keep)
                    return texts;
            }

            return texts;
        }
        catch (EndOfStreamException exception)
        {
            throw new InvalidDataException("Compiled localization bundle is truncated.", exception);
        }
    }

    private static void SkipBinaryString(BinaryReader reader)
    {
        var byteLength = reader.Read7BitEncodedInt();
        if (byteLength < 0 || reader.BaseStream.Position + byteLength > reader.BaseStream.Length)
            throw new EndOfStreamException("Compiled localization string exceeds bundle length.");
        reader.BaseStream.Position += byteLength;
    }

    private static (string[] Keys, Dictionary<UILanguage, IReadOnlyDictionary<string, string>> Catalogs) ParseCompiledBundle
    (
        Stream compressedStream
    )
    {
        using var decompressed = new MemoryStream();
        using (var brotli = new BrotliStream(compressedStream, CompressionMode.Decompress, leaveOpen: true))
        {
            var buffer = new byte[65536];
            int read;
            while ((read = brotli.Read(buffer, 0, buffer.Length)) > 0)
            {
                if (decompressed.Length + read > MAX_COMPILED_BUNDLE_BYTES)
                    throw new InvalidDataException("Compiled localization bundle is too large.");
                decompressed.Write(buffer, 0, read);
            }
        }

        decompressed.Position = 0;
        try
        {
            using var reader = new BinaryReader(decompressed, Encoding.UTF8, leaveOpen: true);
            var magic = reader.ReadBytes(4);
            if (magic.Length != 4 || magic[0] != (byte)'O' || magic[1] != (byte)'L' || magic[2] != (byte)'O' || magic[3] != (byte)'C')
                throw new InvalidDataException("Invalid compiled localization bundle header.");
            if (reader.ReadByte() != 1)
                throw new InvalidDataException("Unsupported compiled localization bundle version.");

            var keyCount = reader.Read7BitEncodedInt();
            if (keyCount is <= 0 or > MAX_LOCALIZATION_KEYS)
                throw new InvalidDataException("Invalid compiled localization key count.");
            var keys = new string[keyCount];
            for (var index = 0; index < keyCount; index++)
                keys[index] = reader.ReadString();

            var languageCount = reader.Read7BitEncodedInt();
            if (languageCount is < 2 or > 16)
                throw new InvalidDataException("Invalid compiled localization language count.");
            var catalogs = new Dictionary<UILanguage, IReadOnlyDictionary<string, string>>(languageCount);
            var seenLanguages = new HashSet<UILanguage>();
            for (var langIndex = 0; langIndex < languageCount; langIndex++)
            {
                var language = (UILanguage)reader.ReadByte();
                if (!Enum.IsDefined(language) || !seenLanguages.Add(language))
                    throw new InvalidDataException("Invalid or duplicate language in compiled localization bundle.");
                var entryCount = reader.Read7BitEncodedInt();
                if (entryCount < 0 || entryCount > keyCount)
                    throw new InvalidDataException("Invalid compiled localization entry count.");
                var mode = reader.ReadByte();
                var entries = new Dictionary<string, string>(entryCount, StringComparer.Ordinal);
                if (mode == 0)
                {
                    if (entryCount != keyCount)
                        throw new InvalidDataException("Dense compiled localization catalog count mismatch.");
                    for (var index = 0; index < keyCount; index++)
                        entries.Add(keys[index], reader.ReadString());
                }
                else if (mode == 1)
                {
                    for (var index = 0; index < entryCount; index++)
                    {
                        var keyIndex = reader.Read7BitEncodedInt();
                        if ((uint)keyIndex >= (uint)keyCount)
                            throw new InvalidDataException("Compiled localization key index out of range.");
                        entries.Add(keys[keyIndex], reader.ReadString());
                    }
                }
                else
                {
                    throw new InvalidDataException("Unsupported compiled localization storage mode.");
                }
                catalogs.Add(language, entries);
            }

            if (decompressed.Position != decompressed.Length)
                throw new InvalidDataException("Unexpected trailing data in compiled localization bundle.");
            return (keys, catalogs);
        }
        catch (EndOfStreamException exception)
        {
            throw new InvalidDataException("Truncated compiled localization bundle.", exception);
        }
    }

    private static void NotifyChanged()
    {
        Interlocked.Increment(ref ResourceRevision);
        if (Changed is not { } handlers)
            return;
        foreach (var subscriber in handlers.GetInvocationList().Cast<Action>())
        {
            try
            {
                subscriber();
            }
            catch (Exception exception)
            {
                Trace.TraceError($"Localization change subscriber failed: {exception}");
            }
        }
    }

    private static UILanguage GetModuleFallbackLanguage(UILanguage language) =>
        language == UILanguage.TraditionalChinese
            ? UILanguage.TraditionalChinese
            : UILanguage.SimplifiedChinese;

    /// <summary>
    /// 一次模块词条登记。候选激活后可回滚，提交后卸载只撤回当前登记。
    /// </summary>
    internal sealed class ModuleRegistration : IDisposable
    {
        private readonly string     moduleName;
        private ModuleRegistration? previous;
        private volatile bool       activated;
        private volatile bool       disposed;

        internal ModuleRegistration
        (
            string     moduleName,
            TextSource source
        )
        {
            this.moduleName = moduleName;
            Source          = source;
        }

        internal TextSource Source { get; }

        internal bool IsReadable => activated && !disposed;

        /// <summary>
        /// 发布本次登记并保留前一代，便于候选模块启用失败后回滚。
        /// </summary>
        public void Activate()
        {
            bool changed;
            lock (Sync)
            {
                ObjectDisposedException.ThrowIf(disposed, this);
                if (activated)
                    return;
                previous            = Modules.GetValueOrDefault(moduleName);
                Modules[moduleName] = this;
                activated           = true;
                changed             = true;
            }
            if (changed)
                NotifyChanged();
        }

        /// <summary>
        /// 确认候选替换成功，后续释放不再恢复前一代。
        /// </summary>
        public void Commit()
        {
            lock (Sync)
            {
                ObjectDisposedException.ThrowIf(disposed, this);
                if (!activated)
                    throw new InvalidOperationException("Module localization must be activated before commit.");
                previous = null;
            }
        }

        /// <summary>
        /// 释放当前登记；旧代次不会撤销已替换它的新登记。
        /// </summary>
        public void Dispose()
        {
            var changed = false;
            lock (Sync)
            {
                if (disposed)
                    return;
                disposed = true;
                if (Modules.TryGetValue(moduleName, out var current) && ReferenceEquals(current, this))
                {
                    changed = true;
                    if (previous is { disposed: false })
                        Modules[moduleName] = previous;
                    else
                        Modules.TryRemove(moduleName, out _);
                }
                previous = null;
            }
            if (changed)
                NotifyChanged();
        }
    }

    internal abstract class TextSource
    {
        internal static TextSource Create(IReadOnlyDictionary<UILanguage, IReadOnlyDictionary<string, string>> catalogs) =>
            new CatalogTextSource(catalogs);

        internal abstract IEnumerable<string> SimplifiedChineseKeys { get; }

        internal abstract IReadOnlyDictionary<UILanguage, IReadOnlyDictionary<string, string>> Catalogs { get; }

        internal abstract bool IsComplete(UILanguage value);

        internal abstract bool HasKey(string key, UILanguage value);

        internal abstract uint GetKeyLanguageMask(string key);

        internal abstract bool TryGet(string key, UILanguage value, out string text);

        internal virtual void SetActiveLanguage(UILanguage value) { }
    }

    private sealed class CatalogTextSource : TextSource
    {
        internal CatalogTextSource(IReadOnlyDictionary<UILanguage, IReadOnlyDictionary<string, string>> catalogs)
        {
            if (catalogs.Keys.Any(language => !Enum.IsDefined(language)) ||
                !catalogs.ContainsKey(UILanguage.SimplifiedChinese) || !catalogs.ContainsKey(UILanguage.TraditionalChinese))
                throw new InvalidDataException("Localization requires Simplified and Traditional source catalogs.");
            var copied = new Dictionary<UILanguage, IReadOnlyDictionary<string, string>>();
            foreach (var language in UILanguages.All)
            {
                var required = language is UILanguage.SimplifiedChinese or UILanguage.TraditionalChinese;
                var texts = catalogs.TryGetValue(language, out var entries) ? entries : FrozenDictionary<string, string>.Empty;
                copied.Add(language, XliffResourceParser.CopyTexts(texts, !required));
            }
            var source = copied[UILanguage.SimplifiedChinese];
            foreach (var language in UILanguages.All.Where(static language => language != UILanguage.SimplifiedChinese))
                XliffResourceParser.ValidateTranslation(source, copied[language], language == UILanguage.TraditionalChinese);
            Catalogs          = copied.ToFrozenDictionary();
            CompleteLanguages = copied.Where(pair => pair.Value.Count == source.Count && pair.Value.Values.All(static text => !string.IsNullOrWhiteSpace(text)))
                .Select(static pair => pair.Key).ToFrozenSet();
        }

        internal override IEnumerable<string> SimplifiedChineseKeys => Catalogs[UILanguage.SimplifiedChinese].Keys;

        internal override IReadOnlyDictionary<UILanguage, IReadOnlyDictionary<string, string>> Catalogs { get; }

        private FrozenSet<UILanguage> CompleteLanguages { get; }

        internal override bool IsComplete(UILanguage value)
        {
            UILanguages.GetCode(value);
            return CompleteLanguages.Contains(value);
        }

        internal override bool HasKey(string key, UILanguage value)
        {
            UILanguages.GetCode(value);
            return Catalogs[value].TryGetValue(key, out var translated) && !string.IsNullOrWhiteSpace(translated);
        }

        internal override uint GetKeyLanguageMask(string key)
        {
            uint mask = 0;
            foreach (var language in UILanguages.All)
                if (Catalogs[language].TryGetValue(key, out var text) && !string.IsNullOrWhiteSpace(text))
                    mask |= 1u << (int)language;
            return mask;
        }

        internal override bool TryGet(string key, UILanguage value, out string text)
        {
            UILanguages.GetCode(value);
            if (Catalogs[value].TryGetValue(key, out var translated) && !string.IsNullOrWhiteSpace(translated))
            {
                text = translated;
                return true;
            }
            text = string.Empty;
            return false;
        }
    }

    private sealed class CompiledBundleTextSource : TextSource
    {
        private const int MAX_CROSS_LANGUAGE_HOT_CACHE = 4096;
        private const int NON_ACTIVE_STRONG_LEASE_MS   = 2_000;

        private readonly object                                                   loadSync = new();
        private readonly Func<Stream>                                             openBundle;
        private readonly FrozenDictionary<string, int>                            keyToIndex;
        private readonly byte[]                                                   keyLanguageMasks;
        private readonly FrozenSet<UILanguage>                                    completeLanguages;
        private readonly WeakReference<string?[]>?[]                              nonActiveCaches;
        private readonly string?[]?[]                                             nonActiveStrong;
        private readonly ConcurrentDictionary<(int Index, UILanguage Language), string> crossLanguageHotCache = new();
        private Timer?                                                            nonActiveReleaseTimer;
        private volatile ActiveCatalog                                            active;

        internal CompiledBundleTextSource
        (
            Func<Stream>                  openBundle,
            FrozenDictionary<string, int> keyToIndex,
            byte[]                        keyLanguageMasks,
            FrozenSet<UILanguage>         completeLanguages,
            UILanguage                    initialLanguage,
            string?[]                     initialTexts,
            string?[]?[]                  initialNonActiveStrong
        )
        {
            this.openBundle        = openBundle;
            this.keyToIndex        = keyToIndex;
            this.keyLanguageMasks  = keyLanguageMasks;
            this.completeLanguages = completeLanguages;
            nonActiveCaches        = new WeakReference<string?[]>?[initialNonActiveStrong.Length];
            nonActiveStrong        = new string?[initialNonActiveStrong.Length][];
            active                 = new(initialLanguage, initialTexts);

            var hasInitialNonActive = false;
            for (var slot = 0; slot < initialNonActiveStrong.Length; slot++)
            {
                if (initialNonActiveStrong[slot] is not { } texts)
                    continue;
                nonActiveCaches[slot] = new WeakReference<string?[]>(texts);
                nonActiveStrong[slot] = texts;
                hasInitialNonActive   = true;
            }
            if (hasInitialNonActive)
                ArmNonActiveReleaseTimerLocked();
        }

        internal override IEnumerable<string> SimplifiedChineseKeys => keyToIndex.Keys;

        internal override IReadOnlyDictionary<UILanguage, IReadOnlyDictionary<string, string>> Catalogs =>
            BuildMaterializedCatalogs();

        internal override bool IsComplete(UILanguage value)
        {
            UILanguages.GetCode(value);
            return completeLanguages.Contains(value);
        }

        internal override bool HasKey(string key, UILanguage value)
        {
            UILanguages.GetCode(value);
            return keyToIndex.TryGetValue(key, out var index) && (keyLanguageMasks[index] & (1 << (int)value)) != 0;
        }

        internal override uint GetKeyLanguageMask(string key) =>
            keyToIndex.TryGetValue(key, out var index) ? keyLanguageMasks[index] : 0u;

        internal override void SetActiveLanguage(UILanguage value)
        {
            if (active.Language == value)
                return;
            lock (loadSync)
            {
                if (active.Language == value)
                    return;
                var previous = active;
                var previousSlot = (int)previous.Language;
                if ((uint)previousSlot < (uint)nonActiveCaches.Length)
                {
                    Volatile.Write(ref nonActiveCaches[previousSlot], new WeakReference<string?[]>(previous.Texts));
                    Volatile.Write(ref nonActiveStrong[previousSlot], previous.Texts);
                    ArmNonActiveReleaseTimerLocked();
                }

                var nextSlot = (int)value;
                string?[]? reused = null;
                if ((uint)nextSlot < (uint)nonActiveCaches.Length)
                {
                    reused = Volatile.Read(ref nonActiveStrong[nextSlot]);
                    Volatile.Write(ref nonActiveStrong[nextSlot], null);
                    if (reused is null &&
                        Volatile.Read(ref nonActiveCaches[nextSlot]) is { } cachedRef &&
                        cachedRef.TryGetTarget(out var cachedTexts))
                    {
                        reused = cachedTexts;
                    }
                }
                active = new(value, reused ?? LoadLanguageTexts(value));
            }
        }

        internal override bool TryGet(string key, UILanguage value, out string text)
        {
            UILanguages.GetCode(value);
            if (!keyToIndex.TryGetValue(key, out var index) || (keyLanguageMasks[index] & (1 << (int)value)) == 0)
            {
                text = string.Empty;
                return false;
            }

            var current = active;
            if (current.Language == value)
            {
                var translated = current.Texts[index];
                if (!string.IsNullOrWhiteSpace(translated))
                {
                    text = translated;
                    return true;
                }
                text = string.Empty;
                return false;
            }

            var cacheKey = (index, value);
            if (crossLanguageHotCache.TryGetValue(cacheKey, out var hot))
            {
                text = hot;
                return true;
            }

            var onDemand = GetOrLoadNonActiveLanguageTexts(value)[index];
            if (!string.IsNullOrWhiteSpace(onDemand))
            {
                if (crossLanguageHotCache.Count < MAX_CROSS_LANGUAGE_HOT_CACHE)
                    crossLanguageHotCache.TryAdd(cacheKey, onDemand);
                text = onDemand;
                return true;
            }
            text = string.Empty;
            return false;
        }

        private string?[] GetOrLoadNonActiveLanguageTexts(UILanguage language)
        {
            var slot = (int)language;
            if ((uint)slot < (uint)nonActiveStrong.Length)
            {
                if (Volatile.Read(ref nonActiveStrong[slot]) is { } strongCached)
                    return strongCached;
                if (Volatile.Read(ref nonActiveCaches[slot]) is { } existing &&
                    existing.TryGetTarget(out var cached))
                {
                    return cached;
                }
            }

            lock (loadSync)
            {
                if (active.Language == language)
                    return active.Texts;
                if ((uint)slot < (uint)nonActiveStrong.Length)
                {
                    if (nonActiveStrong[slot] is { } lockedStrong)
                        return lockedStrong;
                    if (nonActiveCaches[slot] is { } lockedExisting &&
                        lockedExisting.TryGetTarget(out var lockedCached))
                    {
                        Volatile.Write(ref nonActiveStrong[slot], lockedCached);
                        ArmNonActiveReleaseTimerLocked();
                        return lockedCached;
                    }
                }

                var loaded = LoadLanguageTexts(language);
                if ((uint)slot < (uint)nonActiveStrong.Length)
                {
                    Volatile.Write(ref nonActiveCaches[slot], new WeakReference<string?[]>(loaded));
                    Volatile.Write(ref nonActiveStrong[slot], loaded);
                    ArmNonActiveReleaseTimerLocked();
                }
                return loaded;
            }
        }

        private void ArmNonActiveReleaseTimerLocked()
        {
            if (nonActiveReleaseTimer is null)
            {
                nonActiveReleaseTimer = new Timer(ReleaseNonActiveStrong, null, NON_ACTIVE_STRONG_LEASE_MS, Timeout.Infinite);
                return;
            }
            nonActiveReleaseTimer.Change(NON_ACTIVE_STRONG_LEASE_MS, Timeout.Infinite);
        }

        private void ReleaseNonActiveStrong(object? _)
        {
            lock (loadSync)
            {
                Array.Clear(nonActiveStrong);
                nonActiveReleaseTimer?.Dispose();
                nonActiveReleaseTimer = null;
            }
        }

        private string?[] LoadLanguageTexts(UILanguage language)
        {
            using var stream = openBundle();
            return ParseCompiledBundleLanguage(stream, language, keyToIndex.Count);
        }

        private IReadOnlyDictionary<UILanguage, IReadOnlyDictionary<string, string>> BuildMaterializedCatalogs()
        {
            using var stream = openBundle();
            var (_, catalogs) = ParseCompiledBundle(stream);
            var result = new Dictionary<UILanguage, IReadOnlyDictionary<string, string>>(UILanguages.All.Count);
            foreach (var language in UILanguages.All)
            {
                result.Add(language, catalogs.TryGetValue(language, out var entries)
                    ? entries
                    : FrozenDictionary<string, string>.Empty);
            }
            return result;
        }

        private sealed class ActiveCatalog(UILanguage language, string?[] texts)
        {
            internal UILanguage Language { get; } = language;
            internal string?[] Texts { get; } = texts;
        }
    }

    private sealed class OfficialAliasTextSource : TextSource
    {
        private readonly FrozenSet<string>                  identityKeys;
        private readonly FrozenDictionary<string, string>?  aliasedKeys;
        private readonly uint                               completeMask;

        internal OfficialAliasTextSource
        (
            FrozenSet<string>                 identityKeys,
            FrozenDictionary<string, string>? aliasedKeys,
            uint                              completeMask
        )
        {
            this.identityKeys = identityKeys;
            this.aliasedKeys  = aliasedKeys;
            this.completeMask = completeMask;
        }

        internal override IEnumerable<string> SimplifiedChineseKeys =>
            aliasedKeys is null ? identityKeys : identityKeys.Concat(aliasedKeys.Keys);

        internal override IReadOnlyDictionary<UILanguage, IReadOnlyDictionary<string, string>> Catalogs =>
            BuildMaterializedCatalogs();

        internal override bool IsComplete(UILanguage value)
        {
            UILanguages.GetCode(value);
            return (completeMask & (1u << (int)value)) != 0;
        }

        internal override bool HasKey(string key, UILanguage value)
        {
            UILanguages.GetCode(value);
            if (!TryMapKey(key, out var resourceID))
                return false;
            return Volatile.Read(ref Texts).TryGetValue(resourceID, out var source) && source.HasKey(resourceID, value);
        }

        internal override uint GetKeyLanguageMask(string key) =>
            TryMapKey(key, out var resourceID) && Volatile.Read(ref Texts).TryGetValue(resourceID, out var source)
                ? source.GetKeyLanguageMask(resourceID)
                : 0u;

        internal override bool TryGet(string key, UILanguage value, out string text)
        {
            UILanguages.GetCode(value);
            if (TryMapKey(key, out var resourceID) &&
                Volatile.Read(ref Texts).TryGetValue(resourceID, out var source) &&
                source.TryGet(resourceID, value, out text))
            {
                return true;
            }
            text = string.Empty;
            return false;
        }

        private bool TryMapKey(string key, out string resourceID)
        {
            if (identityKeys.Contains(key))
            {
                resourceID = key;
                return true;
            }
            if (aliasedKeys is not null && aliasedKeys.TryGetValue(key, out var mapped))
            {
                resourceID = mapped;
                return true;
            }
            resourceID = string.Empty;
            return false;
        }

        private IReadOnlyDictionary<UILanguage, IReadOnlyDictionary<string, string>> BuildMaterializedCatalogs()
        {
            var official = Volatile.Read(ref Texts);
            var result = new Dictionary<UILanguage, IReadOnlyDictionary<string, string>>(UILanguages.All.Count);
            foreach (var language in UILanguages.All)
            {
                var dict = new Dictionary<string, string>(identityKeys.Count + (aliasedKeys?.Count ?? 0), StringComparer.Ordinal);
                foreach (var key in identityKeys)
                    if (official.TryGetValue(key, out var source) && source.TryGet(key, language, out var text))
                        dict.Add(key, text);
                if (aliasedKeys is not null)
                    foreach (var (key, resourceID) in aliasedKeys)
                        if (official.TryGetValue(resourceID, out var source) && source.TryGet(resourceID, language, out var text))
                            dict.Add(key, text);
                result.Add(language, dict);
            }
            return result;
        }
    }

    #region 常量

    private const string RESOURCE_PREFIX = "OmniToolbox.Localization.";
    private const string COMPILED_BUNDLE_SUFFIX = ".locbr";
    private const int MAX_COMPILED_BUNDLE_BYTES = 32 * 1024 * 1024;
    private const int MAX_LOCALIZATION_KEYS = 200_000;

    #endregion
}
