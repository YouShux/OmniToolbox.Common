using AddonToolkit.Styles;
using AddonToolkit.Styles.Specs;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace OmniToolbox.NativeUI;

public static class OmniUIStyles
{
    public static UIStyle Standard { get; } = new OmniStandardUIStyle();

    private sealed class OmniStandardUIStyle : UIStyle
    {
        // 与游戏原版 WindowA / ConfigSystem / Journal / ContentsFinder ULD 对齐：
        // 标题采用 23 号 TrumpGothic，标题、副标题、按钮与输入文本在默认暗黑主题下保留原生浮雕描边。
        private static readonly TextStyleSpec TITLE_TEXT = new
        (
            FontType.TrumpGothic,
            23,
            23,
            2,
            7,
            TextFlags.AutoAdjustNodeSize,
            UseThemeEmboss: true
        );

        private static readonly TextStyleSpec SUBTITLE_TEXT = new
        (
            FontType.Axis,
            12,
            12,
            3,
            6,
            UseThemeEmboss: true
        );

        private static readonly TextStyleSpec BUTTON_TEXT = new
        (
            FontType.Axis,
            12,
            20,
            50,
            7,
            UseThemeEmboss: true
        );

        private static readonly TextStyleSpec PRIMARY_BUTTON_TEXT = new
        (
            FontType.Axis,
            14,
            20,
            50,
            54,
            TextFlags.Edge,
            UseThemeEmboss: true
        );

        private static readonly TextStyleSpec INPUT_TEXT = new
        (
            FontType.Axis,
            12,
            14,
            1,
            7,
            UseThemeEmboss: true
        );

        private static readonly TextStyleSpec PLACEHOLDER_TEXT = new
        (
            FontType.Axis,
            12,
            14,
            3,
            7,
            UseThemeEmboss: true
        );

        public override WindowMetricsSpec WindowMetrics => UIStyles.Standard.WindowMetrics;

        public override WindowChrome CreateWindowChrome() => UIStyles.Standard.CreateWindowChrome();

        public override TextStyleSpec GetTextStyle(UITextRole role) =>
            role switch
            {
                UITextRole.Title         => TITLE_TEXT,
                UITextRole.Subtitle      => SUBTITLE_TEXT,
                UITextRole.Button        => BUTTON_TEXT,
                UITextRole.PrimaryButton => PRIMARY_BUTTON_TEXT,
                UITextRole.Input         => INPUT_TEXT,
                UITextRole.Placeholder   => PLACEHOLDER_TEXT,
                _                        => UIStyles.Standard.GetTextStyle(role)
            };
    }
}
