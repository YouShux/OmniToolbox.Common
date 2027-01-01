using System.Collections.Frozen;
using System.Text;
using System.Threading;
using Lumina.Data;
using Lumina.Excel.Sheets;
using OmenTools.Info.Game.ItemSource.Models;
using OmenTools.Interop.Game.Lumina;
using OmenTools.OmenService;
using OmniToolbox.UI;

namespace OmniToolbox.Collections;

/// <summary>
///     识别只能在首次获取后再次购买或取回的商店来源，并统一多处获取途径的排序口径。
/// </summary>
public static class ItemSourceOrdering
{
    // 1006004-1006006: 失物管理人; 1025913-1025924: 住宅区古董商。
    private static readonly FrozenSet<uint> RepurchaseNPCIDs = new uint[]
    {
        1006004, 1006005, 1006006,
        1025913, 1025914, 1025915, 1025916,
        1025917, 1025918, 1025919, 1025920,
        1025921, 1025922, 1025923, 1025924
    }.ToFrozenSet();

    // 再次购入相关的 TopicSelect（其名称和子 GilShop 均属于重复获取途径）。
    private static readonly uint[] RepurchaseTopicSelectIDs =
    [
        3276839, 3276840, 3276848, 3276849, 3276953
    ];

    // 守护者装备交易 TopicSelect：其子 GilShop 均为再次购买各特职装备。
    private static readonly uint[] RepurchaseChildGilShopTopicIDs =
    [
        3276815, 3276816, 3276891
    ];

    // 直接挂在古董商上的再次购买任务报酬 GilShop。
    private static readonly uint[] ExtraRepurchaseGilShopIDs =
    [
        262920, 263134
    ];

    private static readonly Lock ShopNameLock = new();
    private static FrozenSet<string> cachedShopNames = FrozenSet<string>.Empty;
    private static long cachedShopNameRevision = -1;

    /// <summary>
    ///     规范化用于界面展示的商店名：在非日文客户端下将国服/国际服 EXD 遗留未汉化的日文商店名转为本地化文案，
    ///     隐藏默认占位名“アイテムの購入”并去除空行与重复行；原生菜单匹配逻辑仍保留原始 ShopName。
    /// </summary>
    public static string FormatDisplayShopName(string? rawShopName, string emptyFallback = "-")
    {
        var isJapaneseClient = GameState.ClientLanguage == Language.Japanese;
        var normalized = NormalizeShopNameForDisplay(
            rawShopName,
            isJapaneseClient,
            static key => OmniLoc.Get(key));
        return string.IsNullOrEmpty(normalized) ? emptyFallback : normalized;
    }

    internal static string NormalizeShopNameForDisplay
    (
        string?              rawShopName,
        bool                 isJapaneseClient,
        Func<string, string> localize
    )
    {
        if (string.IsNullOrWhiteSpace(rawShopName))
            return string.Empty;

        var parts = rawShopName.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length == 0)
            return string.Empty;

        List<string>? kept = null;
        for (var i = 0; i < parts.Length; i++)
        {
            var line = NormalizeShopNameLine(parts[i], isJapaneseClient, localize);
            if (string.IsNullOrEmpty(line))
                continue;

            kept ??= new List<string>(parts.Length);
            if (!kept.Contains(line, StringComparer.Ordinal))
                kept.Add(line);
        }

        if (kept is null || kept.Count == 0)
            return string.Empty;

        return kept.Count == 1 ? kept[0] : string.Join('\n', kept);
    }

    private static string NormalizeShopNameLine
    (
        string               line,
        bool                 isJapaneseClient,
        Func<string, string> localize
    )
    {
        if (isJapaneseClient)
            return line;

        return line switch
        {
            "アイテムの購入"                 => string.Empty,
            "シーズナルイベント報酬の購入"     => localize("ItemSource.ShopName.SeasonalPurchase"),
            "シーズナルイベント報酬の交換"     => localize("ItemSource.ShopName.SeasonalExchange"),
            "コメンデーションクリスタルの取引" => localize("ItemSource.ShopName.CommendationCrystal"),
            _                                => line
        };
    }

    /// <summary>
    ///     清理游戏 EXD 文本中内嵌的私用区图标字符（如任务名前缀的 \uE0BE 图标），避免在常规 ImGui 提示中显示乱码符号。
    /// </summary>
    public static string SanitizeGameDisplayText(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return string.Empty;

        var hasPua = false;
        for (var i = 0; i < raw.Length; i++)
        {
            if (raw[i] is >= '\uE000' and <= '\uF8FF')
            {
                hasPua = true;
                break;
            }
        }

        if (!hasPua)
            return raw.Trim();

        var sb = new StringBuilder(raw.Length);
        for (var i = 0; i < raw.Length; i++)
        {
            var ch = raw[i];
            if (ch is >= '\uE000' and <= '\uF8FF')
                continue;
            sb.Append(ch);
        }

        return sb.ToString().Trim();
    }

    public static bool IsRepurchaseVendor(ShopNPCInfos vendor) =>
        IsRepurchaseVendor(vendor.ID, vendor.ShopName);

    public static bool IsRepurchaseVendor
    (
        uint    npcID,
        string? shopName
    ) =>
        RepurchaseNPCIDs.Contains(npcID) ||
        IsRepurchaseShopText(shopName, GetRepurchaseShopNames());

    public static bool IsRepurchaseSource(in CollectionSource source) =>
        source.Category == CollectionSourceCategory.Shop &&
        (RepurchaseNPCIDs.Contains(source.SourceID) ||
         IsRepurchaseShopText(source.Detail, GetRepurchaseShopNames()));

    public static ShopNPCInfos[] SortVendors
    (
        IReadOnlyList<ShopNPCInfos>      vendors,
        bool                             sortByTeleportCost,
        IReadOnlyDictionary<uint, uint>? teleportCosts
    )
    {
        if (vendors.Count <= 1)
        {
            return vendors.ToArray();
        }

        if (sortByTeleportCost && teleportCosts is { Count: > 0 })
        {
            return vendors
                .OrderBy(IsRepurchaseVendor)
                .ThenBy(npc => npc.Location is { } loc && teleportCosts.TryGetValue(loc.TerritoryID, out var cost)
                    ? cost
                    : uint.MaxValue)
                .ThenBy(static npc => npc.Location?.TerritoryID ?? uint.MaxValue)
                .ThenBy(static npc => npc.Name, StringComparer.Ordinal)
                .ToArray();
        }

        return vendors
            .OrderBy(IsRepurchaseVendor)
            .ToArray();
    }

    internal static bool IsRepurchaseShopText
    (
        string?             text,
        IReadOnlySet<string> localizedShopNames
    )
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        // WikiItemSources 固定使用简体中文文本，非简中客户端下仍需匹配中文关键词。
        if (text.Contains("再次购买", StringComparison.Ordinal) ||
            text.Contains("再次购入", StringComparison.Ordinal))
        {
            return true;
        }

        if (localizedShopNames.Count == 0)
        {
            return false;
        }

        var textSpan = text.AsSpan();
        foreach (var lineRange in textSpan.SplitAny('\n', '\r'))
        {
            var trimmedLine = textSpan[lineRange].Trim();
            if (trimmedLine.IsEmpty)
            {
                continue;
            }

            foreach (var segmentRange in trimmedLine.Split(" | "))
            {
                var candidate = StripShopPrefix(trimmedLine[segmentRange].Trim());
                if (!candidate.IsEmpty && localizedShopNames.Contains(candidate.ToString()))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static ReadOnlySpan<char> StripShopPrefix(ReadOnlySpan<char> value)
    {
        if (value.StartsWith("商店：", StringComparison.Ordinal) ||
            value.StartsWith("商店:", StringComparison.Ordinal))
        {
            return value[3..].Trim();
        }

        return value;
    }

    private static FrozenSet<string> GetRepurchaseShopNames()
    {
        var revision = OmniLoc.Revision;
        if (Volatile.Read(ref cachedShopNameRevision) == revision)
        {
            return Volatile.Read(ref cachedShopNames);
        }

        lock (ShopNameLock)
        {
            if (cachedShopNameRevision == revision)
            {
                return cachedShopNames;
            }

            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var topicID in RepurchaseTopicSelectIDs)
            {
                if (!LuminaGetter.TryGetRow<TopicSelect>(topicID, out var topic))
                {
                    continue;
                }

                AddName(names, topic.Name.ToString());
                AddTopicGilShopNames(names, topic);
            }

            foreach (var topicID in RepurchaseChildGilShopTopicIDs)
            {
                if (LuminaGetter.TryGetRow<TopicSelect>(topicID, out var topic))
                {
                    AddTopicGilShopNames(names, topic);
                }
            }

            foreach (var gilShopID in ExtraRepurchaseGilShopIDs)
            {
                if (LuminaGetter.TryGetRow<GilShop>(gilShopID, out var gilShop))
                {
                    AddName(names, gilShop.Name.ToString());
                }
            }

            var frozen = names.ToFrozenSet(StringComparer.Ordinal);
            Volatile.Write(ref cachedShopNames, frozen);
            Volatile.Write(ref cachedShopNameRevision, revision);
            return frozen;
        }
    }

    private static void AddTopicGilShopNames
    (
        HashSet<string> names,
        TopicSelect     topic
    )
    {
        foreach (var shopRef in topic.Shop)
        {
            var rowID = shopRef.RowId;
            if (rowID != 0 && LuminaGetter.TryGetRow<GilShop>(rowID, out var gilShop))
            {
                AddName(names, gilShop.Name.ToString());
            }
        }
    }

    private static void AddName
    (
        HashSet<string> names,
        string?         value
    )
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return;
        }

        names.Add(value.Trim());
    }
}
