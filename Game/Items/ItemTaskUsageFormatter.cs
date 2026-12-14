using System.Text;
using OmniToolbox.UI;

namespace OmniToolbox.Items;

public static class ItemTaskUsageFormatter
{
    public static string GetKindLabel(in ItemTaskUsage usage) =>
        usage.Kind == ItemTaskUsageKind.Leve && usage.IsLargeScale
            ? OmniLoc.Get("ItemInfo.TaskUsage.Kind.LargeScaleLeve")
            : GetKindLabel(usage.Kind);

    public static string GetKindLabel(ItemTaskUsageKind kind) => OmniLoc.Get(kind switch
    {
        ItemTaskUsageKind.MainScenarioQuest  => "ItemInfo.TaskUsage.Kind.MainScenarioQuest",
        ItemTaskUsageKind.ChroniclesQuest    => "ItemInfo.TaskUsage.Kind.ChroniclesQuest",
        ItemTaskUsageKind.SideQuest          => "ItemInfo.TaskUsage.Kind.SideQuest",
        ItemTaskUsageKind.TribalDelivery     => "ItemInfo.TaskUsage.Kind.TribalDelivery",
        ItemTaskUsageKind.ClassQuest         => "ItemInfo.TaskUsage.Kind.ClassQuest",
        ItemTaskUsageKind.OtherQuest         => "ItemInfo.TaskUsage.Kind.OtherQuest",
        ItemTaskUsageKind.Leve               => "ItemInfo.TaskUsage.Kind.Leve",
        ItemTaskUsageKind.GrandCompanySupply => "ItemInfo.TaskUsage.Kind.GrandCompanySupply",
        ItemTaskUsageKind.CustomDelivery     => "ItemInfo.TaskUsage.Kind.CustomDelivery",
        ItemTaskUsageKind.IshgardRestoration => "ItemInfo.TaskUsage.Kind.IshgardRestoration",
        ItemTaskUsageKind.Collectable        => "ItemInfo.TaskUsage.Kind.Collectable",
        ItemTaskUsageKind.CompanyCraft       => "ItemInfo.TaskUsage.Kind.CompanyCraft",
        _                                    => "ItemInfo.TaskUsage.Kind.OtherQuest"
    });

    public static string GetStatusLabel(ItemTaskUsageStatus status) => OmniLoc.Get(status switch
    {
        ItemTaskUsageStatus.TodaySupply => "ItemInfo.TaskUsage.Status.TodaySupply",
        ItemTaskUsageStatus.InProgress  => "ItemInfo.TaskUsage.Status.InProgress",
        ItemTaskUsageStatus.Available   => "ItemInfo.TaskUsage.Status.Available",
        ItemTaskUsageStatus.Completed   => "ItemInfo.TaskUsage.Status.Completed",
        _                               => "ItemInfo.TaskUsage.Status.Repeatable"
    });

    public static string FormatRequirement(in ItemTaskUsage usage)
    {
        var sb = new StringBuilder(32);
        if (usage.Quantity > 0)
        {
            sb.Append('×').Append(usage.Quantity);
            if (usage.TurnInRounds > 1)
            {
                sb.Append('(')
                  .Append(string.Format(OmniLoc.Get("ItemInfo.TaskUsage.Rounds"), usage.TurnInRounds))
                  .Append(')');
            }
        }

        if (usage.RequiresHQ)
        {
            if (sb.Length > 0) sb.Append(' ');
            sb.Append("HQ");
        }

        if (usage.MinCollectability > 0)
        {
            if (sb.Length > 0) sb.Append(' ');
            sb.Append(string.Format(OmniLoc.Get("ItemInfo.TaskUsage.Collectability"), usage.MinCollectability));
        }

        return sb.Length > 0 ? sb.ToString() : "-";
    }

    public static string FormatCompactEntry
    (
        in ItemTaskUsage    usage,
        ItemTaskUsageStatus status
    )
    {
        var sb = new StringBuilder(48);
        if (status == ItemTaskUsageStatus.TodaySupply)
        {
            sb.Append(GetStatusLabel(ItemTaskUsageStatus.TodaySupply));
            if (usage.JobOrCategory.Length > 0)
                sb.Append('(').Append(usage.JobOrCategory).Append(')');
            if (usage.Quantity > 0)
                sb.Append(" ×").Append(usage.Quantity);
            return sb.ToString();
        }

        sb.Append(GetKindLabel(usage));
        switch (usage.Kind)
        {
            case ItemTaskUsageKind.GrandCompanySupply:
                if (usage.JobOrCategory.Length > 0)
                {
                    sb.Append('(').Append(usage.JobOrCategory);
                    if (usage.Level > 0) sb.Append(" Lv.").Append(usage.Level);
                    sb.Append(')');
                }
                if (usage.Quantity > 0)
                    sb.Append(" ×").Append(usage.Quantity);
                break;

            case ItemTaskUsageKind.Leve:
                if (usage.JobOrCategory.Length > 0 || usage.Level > 0)
                {
                    sb.Append('(');
                    if (usage.JobOrCategory.Length > 0) sb.Append(usage.JobOrCategory);
                    if (usage.Level > 0)
                    {
                        if (usage.JobOrCategory.Length > 0) sb.Append(' ');
                        sb.Append("Lv.").Append(usage.Level);
                    }
                    sb.Append(')');
                }
                if (usage.Quantity > 0)
                {
                    sb.Append(" ×").Append(usage.Quantity);
                    if (usage.TurnInRounds > 1)
                    {
                        sb.Append('(')
                          .Append(string.Format(OmniLoc.Get("ItemInfo.TaskUsage.Rounds"), usage.TurnInRounds))
                          .Append(')');
                    }
                }
                break;

            case ItemTaskUsageKind.MainScenarioQuest:
            case ItemTaskUsageKind.ChroniclesQuest:
            case ItemTaskUsageKind.SideQuest:
            case ItemTaskUsageKind.ClassQuest:
            case ItemTaskUsageKind.OtherQuest:
            case ItemTaskUsageKind.TribalDelivery:
                if (usage.Name.Length > 0)
                    sb.Append('「').Append(usage.Name).Append('」');
                if (usage.Quantity > 0)
                    sb.Append(" ×").Append(usage.Quantity);
                if (usage.RequiresHQ)
                    sb.Append(" HQ");
                break;

            case ItemTaskUsageKind.CustomDelivery:
            case ItemTaskUsageKind.CompanyCraft:
                if (usage.Name.Length > 0)
                    sb.Append('(').Append(usage.Name).Append(')');
                if (usage.Quantity > 0)
                    sb.Append(" ×").Append(usage.Quantity);
                break;

            case ItemTaskUsageKind.IshgardRestoration:
            case ItemTaskUsageKind.Collectable:
                if (usage.JobOrCategory.Length > 0 || usage.Level > 0)
                {
                    sb.Append('(');
                    if (usage.JobOrCategory.Length > 0) sb.Append(usage.JobOrCategory);
                    if (usage.Level > 0)
                    {
                        if (usage.JobOrCategory.Length > 0) sb.Append(' ');
                        sb.Append("Lv.").Append(usage.Level);
                    }
                    sb.Append(')');
                }
                else if (usage.Name.Length > 0)
                {
                    sb.Append('(').Append(usage.Name).Append(')');
                }
                break;
        }

        if (status == ItemTaskUsageStatus.Completed)
        {
            if (sb.Length > 0 && sb[^1] is not ('」' or ')'))
                sb.Append(' ');
            sb.Append('(').Append(GetStatusLabel(ItemTaskUsageStatus.Completed)).Append(')');
        }

        return sb.ToString();
    }

    /// <summary>
    /// 供 Tooltip / 悬浮窗使用：优先返回未完成/可重复用途与已完成的理符用途（降权灰显）；若全部一次性任务均已完成，则兜底返回已完成条目，避免与物品信息窗口脱节。
    /// </summary>
    public static List<(ItemTaskUsage Usage, ItemTaskUsageStatus Status)> CollectTooltipUsages
    (
        uint                  itemID,
        ItemTaskUsageKindMask allowedKinds = ItemTaskUsageKindMask.All
    )
    {
        if (allowedKinds == ItemTaskUsageKindMask.None)
            return [];

        var active = CollectSortedUsages(itemID, excludeCompleted: true, allowedKinds, keepCompletedLeves: true);
        if (active.Count > 0)
            return active;

        return CollectSortedUsages(itemID, excludeCompleted: false, allowedKinds);
    }

    public static List<(ItemTaskUsage Usage, ItemTaskUsageStatus Status)> CollectSortedUsages
    (
        uint                  itemID,
        bool                  excludeCompleted,
        ItemTaskUsageKindMask allowedKinds = ItemTaskUsageKindMask.All,
        bool                  keepCompletedLeves = false
    )
    {
        if (allowedKinds == ItemTaskUsageKindMask.None)
            return [];

        var raw = ItemTaskUsageService.GetUsages(itemID);
        if (raw.Count == 0)
            return [];

        var result = new List<(ItemTaskUsage Usage, ItemTaskUsageStatus Status)>(raw.Count);
        for (var index = 0; index < raw.Count; index++)
        {
            var usage = raw[index];
            if (!allowedKinds.Includes(usage.Kind))
                continue;

            var status = ItemTaskUsageService.GetLiveStatus(itemID, usage);
            if (excludeCompleted &&
                status == ItemTaskUsageStatus.Completed &&
                (!keepCompletedLeves || usage.Kind != ItemTaskUsageKind.Leve))
            {
                continue;
            }

            result.Add((usage, status));
        }

        result.Sort(static (left, right) =>
        {
            var p = ItemTaskUsageService.GetDisplayPriority(left.Usage, left.Status)
                .CompareTo(ItemTaskUsageService.GetDisplayPriority(right.Usage, right.Status));
            if (p != 0) return p;

            var lvl = left.Usage.Level.CompareTo(right.Usage.Level);
            if (lvl != 0) return lvl;

            return string.Compare(left.Usage.Name, right.Usage.Name, StringComparison.Ordinal);
        });
        return result;
    }
}
