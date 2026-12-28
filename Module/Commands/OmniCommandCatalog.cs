using System.Collections.Frozen;
using System.Globalization;
using System.Text.RegularExpressions;
using System.Threading;
using OmniToolbox.Common.Module.Abstractions;
using OmniToolbox.Config;
using OmniToolbox.UI;

namespace OmniToolbox.Commands;

public static class OmniCommandCatalog
{
    private static readonly object                                  DefinitionsSync    = new();
    private static readonly Regex                                   CommandTextPattern = new(@"(?<prefix>/omni[ \t]+)(?<name>\S+)(?:(?<argSpace>[ \t]+)(?<arg>(?!/omni\b)\S+))?",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static IReadOnlyList<OmniCommandDefinition>?            definitions;
    private static FrozenDictionary<string, OmniCommandDefinition>? aliases;
    private static CommandDisplayMode                               DisplayMode;

    public static void SetDisplayMode(CommandDisplayMode value) => DisplayMode = value;

    public static IReadOnlyList<OmniCommandDefinition> Definitions
    {
        get
        {
            lock (DefinitionsSync)
                return definitions ?? BuiltInDefinitions;
        }
    }

    public static void RegisterAdditionalDefinitions(IEnumerable<OmniCommandDefinition> additionalDefinitions)
    {
        ArgumentNullException.ThrowIfNull(additionalDefinitions);
        lock (DefinitionsSync)
        {
            var current = definitions ?? BuiltInDefinitions;
            var existing = new HashSet<string>(current.Select(static item => item.Name), StringComparer.OrdinalIgnoreCase);
            var merged = new List<OmniCommandDefinition>(current);
            var added = false;
            foreach (var definition in additionalDefinitions)
            {
                if (existing.Add(definition.Name))
                {
                    merged.Add(definition);
                    added = true;
                }
            }

            if (!added)
                return;

            Volatile.Write(ref definitions, Array.AsReadOnly(merged.ToArray()));
            Volatile.Write(ref aliases, null);
        }
    }

    private static FrozenDictionary<string, OmniCommandDefinition> CreateAliases(IReadOnlyList<OmniCommandDefinition> source)
    {
        return source.SelectMany(definition =>
            UILanguages.All.Where(OmniLoc.IsComplete)
                .Select(language => KeyValuePair.Create(OmniLoc.Get(definition.NameKey, language), definition))
                .Prepend(KeyValuePair.Create(definition.Name, definition)))
            .DistinctBy(entry => entry.Key, StringComparer.OrdinalIgnoreCase)
            .ToFrozenDictionary(entry => entry.Key, entry => entry.Value, StringComparer.OrdinalIgnoreCase);
    }

    private static FrozenDictionary<string, OmniCommandDefinition> GetAliases()
    {
        lock (DefinitionsSync)
        {
            return aliases ??= CreateAliases(definitions ?? BuiltInDefinitions);
        }
    }

    public static OmniCommandDefinition? Find(string token) => GetAliases().GetValueOrDefault(token);

    public static (string Name, string Arguments) Split(string arguments)
    {
        var text = arguments.TrimStart();
        var end = 0;
        while (end < text.Length && !char.IsWhiteSpace(text[end])) end++;
        return (text[..end], text[end..].TrimStart());
    }

    public static bool TryParseScenarioDestination
    (
        string   arguments,
        out uint territoryID
    )
    {
        var text = arguments.Trim();
        territoryID = text.ToLowerInvariant() switch
        {
            "bozja" or "南方博兹雅战线" or "南方博茲雅戰線" => 920,
            "zadnor" or "扎杜诺尔高原" or "扎杜諾爾高原" => 975,
            _ => 0
        };
        return territoryID != 0 || uint.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out territoryID)
            && territoryID != 0;
    }

    public static string Format
    (
        string canonicalName,
        string arguments = ""
    )
    {
        var definition = Find(canonicalName) ?? throw new ArgumentException("Unknown Omni command.", nameof(canonicalName));
        return arguments.Length == 0 ? $"/omni {definition.Name}" : $"/omni {definition.Name} {arguments}";
    }

    public static string FormatModule
    (
        string moduleName,
        string arguments = ""
    )
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(moduleName);
        if (moduleName.Any(char.IsWhiteSpace)) throw new ArgumentException("Module command names cannot contain whitespace.", nameof(moduleName));
        return arguments.Length == 0 ? $"/omni {moduleName}" : $"/omni {moduleName} {arguments}";
    }

    public static string FormatDisplayText
    (
        string      text,
        UILanguage? language = null
    )
    {
        if (!text.Contains("/omni", StringComparison.OrdinalIgnoreCase))
            return text;

        return CommandTextPattern.Replace(text, match =>
        {
            var definition = Find(match.Groups["name"].Value);
            if (definition is null)
                return match.Value;

            var name = definition.Name;
            var arg = match.Groups["arg"].Value;
            if (DisplayMode == CommandDisplayMode.Chinese)
            {
                var targetLanguage = language ?? ChineseDisplayLanguage();
                name = OmniLoc.Get(definition.NameKey, targetLanguage);
                if (arg.Length != 0)
                    arg = FormatChineseArgument(definition.Name, arg, targetLanguage == UILanguage.TraditionalChinese);
            }
            return arg.Length == 0
                ? $"{match.Groups["prefix"].Value}{name}"
                : $"{match.Groups["prefix"].Value}{name}{match.Groups["argSpace"].Value}{arg}";
        });
    }

    public static string FormatModuleDisplayText(string text, OmniModuleBase module)
    {
        if (DisplayMode != CommandDisplayMode.Chinese)
            return FormatDisplayText(text);

        var language = ChineseDisplayLanguage();
        var isTraditional = language == UILanguage.TraditionalChinese;
        var moduleTitle = OmniLoc.Get(module, "Title", language);
        return CommandTextPattern.Replace(text, match =>
        {
            if (!string.Equals(match.Groups["name"].Value, module.ModuleName, StringComparison.OrdinalIgnoreCase))
                return FormatDisplayText(match.Value, language);

            var arg = match.Groups["arg"].Value;
            if (arg.Length == 0)
                return $"{match.Groups["prefix"].Value}{moduleTitle}";

            var formattedArg = FormatChineseArgument(module.ModuleName, arg, isTraditional);
            return $"{match.Groups["prefix"].Value}{moduleTitle}{match.Groups["argSpace"].Value}{formattedArg}";
        });
    }

    private static string FormatChineseArgument
    (
        string canonicalCommand,
        string argument,
        bool   isTraditional
    ) => canonicalCommand switch
    {
        "bts" => argument.ToLowerInvariant() switch
        {
            "anemos" => isTraditional ? "常風之地" : "常风之地",
            "pagos" => isTraditional ? "恆冰之地" : "恒冰之地",
            "pyros" => isTraditional ? "湧火之地" : "涌火之地",
            "hydatos" => isTraditional ? "豐水之地" : "丰水之地",
            "gangos" => "甘戈斯",
            "bozja" => isTraditional ? "南方博茲雅戰線" : "南方博兹雅战线",
            "zadnor" => isTraditional ? "扎杜諾爾高原" : "扎杜诺尔高原",
            "phantomvillage" => "幻境村",
            "southhorn" => isTraditional ? "新月島南部" : "新月岛南部",
            "northhorn" => isTraditional ? "新月島北部" : "新月岛北部",
            "firmament" => "天穹街",
            "diadem" => isTraditional ? "雲冠群島" : "云冠群岛",
            "island" => isTraditional ? "無名島" : "无名岛",
            "sinus" => isTraditional ? "憧憬灣" : "憧憬湾",
            "phaenna" => "法恩娜行星",
            "oizys" => "俄匊斯行星",
            "auxesia" => isTraditional ? "奧克塞西亞行星" : "奥克塞西亚行星",
            _ => argument
        },
        "FriendListInDuty" => argument.ToLowerInvariant() switch
        {
            "open" => isTraditional ? "打開" : "打开",
            "refresh" => "刷新",
            _ => argument
        },
        "island" => argument.ToLowerInvariant() switch
        {
            "enter" => isTraditional ? "進入" : "进入",
            "[enter]" => isTraditional ? "[進入]" : "[进入]",
            _ => argument
        },
        "specialscenario" => argument.ToLowerInvariant() switch
        {
            "bozja" => isTraditional ? "南方博茲雅戰線" : "南方博兹雅战线",
            "zadnor" => isTraditional ? "扎杜諾爾高原" : "扎杜诺尔高原",
            _ => argument
        },
        "switchvnav" => argument.ToLowerInvariant() switch
        {
            "original" => "原版",
            "[navex|original]" => "[navex|原版]",
            _ => argument
        },
        "waymark" => argument.ToLowerInvariant() switch
        {
            "place" => isTraditional ? "應用" : "应用",
            "collect" => "收集",
            "clear" => "清空",
            "auto" => isTraditional ? "自動" : "自动",
            "[place|collect|clear|auto]" => isTraditional ? "[應用|收集|清空|自動]" : "[应用|收集|清空|自动]",
            _ => argument
        },
        _ => argument
    };

    private static UILanguage ChineseDisplayLanguage() =>
        OmniLoc.CurrentLanguage == UILanguage.TraditionalChinese
            ? UILanguage.TraditionalChinese
            : UILanguage.SimplifiedChinese;

    public static IReadOnlyDictionary<string, string> CreateTexts()
    {
        var texts = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["Command.worldtravel.OpenDescription"] = "打开跨界传送窗口"
        };
        foreach (var definition in Definitions)
        {
            texts.Add(definition.NameKey, definition.ChineseName);
            texts.Add(definition.DescriptionKey, definition.Description);
            texts.Add(definition.UsageKey, Format(definition.Name, definition.Parameters));
        }
        return texts;
    }

    public static string GetHelp() => GetHelp(false);

    public static string GetHelp(bool forCommandInfo)
    {
        var description = OmniLoc.Get("Command.Main.Description");
        var lines = new List<string> { forCommandInfo ? description : $"/omni → {description}" };
        var definitions = forCommandInfo
            ? CommandInfoOrder.Select(name => Definitions.First(definition => definition.Name == name))
            : Definitions;
        foreach (var definition in definitions)
        {
            if (forCommandInfo && definition.Name == "on")
            {
                var actions = DisplayMode == CommandDisplayMode.English
                    ? "on/off/toggle"
                    : $"{OmniLoc.Get("Command.on.Name")}/{OmniLoc.Get("Command.off.Name")}/{OmniLoc.Get("Command.toggle.Name")}";
                var exampleModule = OmniLoc.Get("ChatFrameOptimizationTitle");
                lines.Add($"/omni {actions} {OmniLoc.Get("Command.Module.NameParameter")} → {string.Format(OmniLoc.Get("Command.Module.StateDescription"), Format("on", exampleModule))}");
                continue;
            }
            if (forCommandInfo && definition.Name == "worldtravel")
            {
                lines.Add($"{Format(definition.Name)} → {OmniLoc.Get("Command.worldtravel.OpenDescription")}");
                continue;
            }

            lines.Add($"{OmniLoc.Get(definition.UsageKey)} → {OmniLoc.Get(definition.DescriptionKey)}");
        }

        return FormatDisplayText(string.Join('\n', lines));
    }

    private static readonly string[] CommandInfoOrder =
    [
        "help",
        "search",
        "on",
        "iconbrowser",
        "marketboard",
        "npcshop",
        "fcchest",
        "glamourcabinet",
        "teleportpanel",
        "tp",
        "bts",
        "worldtravel"
    ];

    private static readonly IReadOnlyList<OmniCommandDefinition> BuiltInDefinitions = Array.AsReadOnly<OmniCommandDefinition>(
    [
        new("help", "帮助", "", "显示命令用法", null, OmniCommandArguments.None),
        new("tree", "妙妙屋", "", "打开树树妙妙屋", null, OmniCommandArguments.None),
        new("search", "搜索", "<模块名称>", "搜索指定功能", null, OmniCommandArguments.Required),
        new("on", "开启", "<模块名称>", "开启指定模块并保存配置", null, OmniCommandArguments.Required),
        new("off", "关闭", "<模块名称>", "关闭指定模块并保存配置", null, OmniCommandArguments.Required),
        new("toggle", "切换", "<模块名称>", "切换指定模块的启用状态", null, OmniCommandArguments.Required),
        new("iconbrowser", "图标浏览器", "", "打开图标浏览器", null, OmniCommandArguments.None),
        new("screenshot", "截图", "[a|b|card <模块名称> [expand|collapse] [silent]]", "打开截图与对比图窗口，截取图 A / 图 B，或截取指定模块卡片", null, OmniCommandArguments.Optional),
        new("marketboard", "虚空市场板", "", "打开市场板购买界面", "VoidMarketBoard", OmniCommandArguments.None),
        new("npcshop", "虚空商店", "", "打开 NPC 商店浏览器", "VoidNPCShop", OmniCommandArguments.None),
        new("gemshop", "虚空双色商店", "", "打开当前地图的双色商店", "VoidBicolorShop", OmniCommandArguments.None),
        new("marketbuy", "购买", "<物品ID> <hq|nq> × <数量> × <价格限制>", "按数量和最高单价从市场板购买", "VoidMarketBoard", OmniCommandArguments.Required),
        new("npcbuy", "商店购买", "<物品ID> <hq|nq> × <数量>", "在 NPC 商店批量购买", "VoidNPCShop", OmniCommandArguments.Required),
        new("retrieve", "取货", "<物品ID>", "取出指定物品", "AutoStore", OmniCommandArguments.Required),
        new("store", "存货", "<物品ID> <存货地>", "将指定物品存入指定位置", "AutoStore", OmniCommandArguments.Required),
        new("itemmanagement", "物品管理", "", "执行一次物品丢弃和售卖", "ItemManagement", OmniCommandArguments.None),
        new("materiatransmute", "一键合成魔晶石", "", "传送到 NPC 所在地图后，虚空交互合成魔晶石", "VoidMateriaTransmutation", OmniCommandArguments.None),
        new("itemlist", "物品列表", "", "打开自动存取的物品列表", "AutoStore", OmniCommandArguments.None),
        new("fcchest", "虚空部队箱", "", "打开部队储物柜", "VoidFreeCompanyChest", OmniCommandArguments.None),
        new("tp", "传送", "<地点名称>", "传送至指定地点", null, OmniCommandArguments.Required),
        new("bts", "区域传送", "<地图/区域ID/以太水晶>", "按区域或名称选择水晶并传送", "BetterTeleportManagement", OmniCommandArguments.Required),
        new("teleportpanel", "传送面板", "", "打开传送面板", "BetterTeleportManagement", OmniCommandArguments.None),
        new("aetheryte", "更好的传送管理", "", "交互以太水晶传送管理", "BetterTeleportManagement", OmniCommandArguments.None),
        new("worldtravel", "快捷跨界传送", "[服务器]", "打开跨界传送窗口或前往指定服务器", "FastWorldTravel", OmniCommandArguments.Optional),
        new("inn", "旅馆", "", "进入附近旅馆", "InnEntry", OmniCommandArguments.None),
        new("bis", "BIS配装", "", "打开全职业 BIS 配装", "BestInSlotGear", OmniCommandArguments.None),
        new("chatlogreplay", "日志回放", "", "打开聊天日志回放", "ChatFrameOptimization", OmniCommandArguments.None),
        new("lootrollhistory", "战利品记录", "", "切换显示战利品记录窗口", "LootRollHistory", OmniCommandArguments.None),
        new("mitigationmonitor", "减伤监控", "", "切换显示减伤监控窗口", "MitigationMonitor", OmniCommandArguments.None),
        new("macroredirection", "宏重定向", "", "打开宏重定向配置窗口", "MacroRedirection", OmniCommandArguments.None),
        new("waymark", "标点", "[place|collect|clear|auto]", "打开场景标记管理窗口，或执行应用、收集、清空与自动标点开关", "WaymarkManager", OmniCommandArguments.Optional),
        new("glamourmanager", "幻化管理", "", "打开幻化管理", "BetterGlamourManagement", OmniCommandArguments.None),
        new("cleartryon", "清理试穿", "", "清理试穿残留", "BetterGlamourManagement", OmniCommandArguments.None),
        new("armoirecheck", "收藏柜记录", "", "检查收藏柜收录记录", "ArmoireRecord", OmniCommandArguments.None),
        new("glamourcabinet", "虚空收藏柜", "", "打开收藏柜", "VoidGlamourStation", OmniCommandArguments.None),
        new("macroicon", "宏图标", "<图标ID>", "设置当前选中宏的图标", "BetterUserMacro", OmniCommandArguments.Required),
        new("foodcheck", "食物检查", "", "立即检查食物状态", "FoodReminder", OmniCommandArguments.None),
        new("gcseal", "自动交军票", "", "打开军票上交窗口", "AutoGCSeal", OmniCommandArguments.None),
        new("gcsupply", "虚空筹备界面", "", "打开军队筹备界面", "AutoGCSeal", OmniCommandArguments.None),
        new("gcexchange", "虚空军票兑换", "", "打开军票兑换界面", "AutoGCSeal", OmniCommandArguments.None),
        new("sortitems", "自动整理", "", "整理物品", "AutoSortItems", OmniCommandArguments.None),
        new("repair", "自动修理", "", "按当前设置一键修理装备", "AutoRepair", OmniCommandArguments.None),
        new("extractmateria", "自动精制魔晶石", "", "按当前设置一键精制精炼度已满的装备", "AutoMateriaExtraction", OmniCommandArguments.None),
        new("recommendedgear", "穿戴最强装备", "", "按当前设置一键穿戴最强装备", "RecommendedGearEnhancement", OmniCommandArguments.None),
        new("specialscenario", "自动特殊场景探索", "[区域ID/名称]", "打开场景探索窗口或开始指定区域", "SpecialScenarioExplorer", OmniCommandArguments.Optional),
        new("autohunt", "自动狩猎", "", "打开自动狩猎窗口", "AutoHunt", OmniCommandArguments.None),
        new("autotripletriadcollection", "自动幻卡收集", "", "打开自动幻卡收集窗口", "AutoTripleTriadCollection", OmniCommandArguments.None),
#if DEBUG
        new("autobluemage", "自动青魔法", "", "打开自动青魔法窗口", "AutoBlueMage", OmniCommandArguments.None),
#endif
        new("autoquest", "自动任务", "[任务ID]", "打开自动任务窗口，或执行指定任务及其前置任务", "AutoQuest", OmniCommandArguments.Optional),
        new("autoduty", "自动副本", "", "打开自动副本窗口", "AutoDuty", OmniCommandArguments.None),
        new("speed", "自动调整移动速度", "<移速倍率>", "临时调整移速，输入移速 ≤0 或切换区域时清除。", null, OmniCommandArguments.Required),
        new("deepdungeon", "深宫无敌模式", "<高度偏移>", "临时调整高度偏移，输入高度偏移 ≥0 或切换区域时清除。", null, OmniCommandArguments.Required),
        new("antiknockback", "临时防击退", "", "临时开启或关闭防击退，重复输入或切换区域时清除。", null, OmniCommandArguments.Optional),
        new("antiforcemove", "临时免疫强制移动", "", "临时开启或关闭免疫强制移动，重复输入或切换区域时清除。", null, OmniCommandArguments.Optional),
        new("leaveduty", "即刻退本", "", "离开当前副本", "InstantLeaveDuty", OmniCommandArguments.None),
        new("relicreplicamap", "肝武", "", "导出肝武复制品对应表", null, OmniCommandArguments.None),
        new("chatcn", "国服频道", "[消息]", "切换到国服频道或发送消息", "ChatFrameOptimization", OmniCommandArguments.Optional),
        new("mooglemail", "虚空莫古邮件", "", "打开莫古邮件", "VoidMoogleMail", OmniCommandArguments.None),
        new("housingsearch", "售房查询", "", "打开售房查询", "HousingSales", OmniCommandArguments.None),
        new("island", "自动无人岛", "[enter]", "打开无人岛管理；加“进入”自动前往无人岛", "AutoIslandSanctuary", OmniCommandArguments.Optional),
        new("ishgardrestoration", "自动重建伊修加德", "", "打开伊修加德重建设置", "AutoIshgardRestoration", OmniCommandArguments.None),
        new("relogin", "重新登录", "<角色名@服务器>", "重新登录指定角色", "AutoLogin", OmniCommandArguments.Required),
        new("battlehornpreset", "兽笛设置", "<方案名>", "应用指定兽笛方案", "BetterNotebooks", OmniCommandArguments.Required),
        new("bluemageset", "青魔技能预设", "<方案名>", "应用指定青魔技能预设", "BetterNotebooks", OmniCommandArguments.Required),
        new("retainerbell", "一键交互雇员铃", "", "交互雇员铃", "OneClickRetainerBell", OmniCommandArguments.None),
        new("switchvnav", "自动切换寻路插件", "[navex|original]", "一键在原版 vnavmesh 与 Navex 之间切换，可附加 navex 或 original 指定目标版本", "AutoSwitchVnavmesh", OmniCommandArguments.Optional),
        new("itematlasplanner", "工坊", "", "打开物品百科工坊清单窗口", "ItemAtlas", OmniCommandArguments.None),
        new("iteminfo", "物品信息", "[物品ID|名称]", "打开物品信息窗口，可指定物品 ID 或名称", "ItemAtlas", OmniCommandArguments.Optional),
        new("itematlassetup", "物品百科依赖一键配置", "", "自动卸载冲突旧版、安装或更新至最新版并启用“物品百科”依赖插件", "ItemAtlasPluginSetup", OmniCommandArguments.None),
        new("sendagentevent", "代理事件", "<AgentID> <事件类型> [参数...]", "发送指定 Agent 事件", null, OmniCommandArguments.Required)
    ]);
}
