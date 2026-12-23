using System.Globalization;
using OmenTools.Extensions;
using OmniToolbox.Config;

namespace OmniToolbox.UI;

public static class OmniNumberFormatter
{
    public static NumberDisplayMode Mode { get; private set; } = NumberDisplayMode.Chinese;

    public static void SetMode(NumberDisplayMode value) => Mode = value;

    public static string MillisecondsUnit =>
        IsChinese ? "毫秒" : "ms";

    public static string SecondsUnit =>
        IsChinese ? "秒" : "s";

    public static string MinutesUnit =>
        IsChinese ? (IsTraditionalChinese ? "分鐘" : "分钟") : "min";

    public static string HoursUnit =>
        IsChinese ? (IsTraditionalChinese ? "小時" : "小时") : "h";

    public static string DaysUnit =>
        IsChinese ? "天" : "d";

    public static string Format<T>(T value) where T : IBinaryInteger<T>, IFormattable =>
        IsChinese ? value.ToChineseString() : value.ToString("N0", CultureInfo.CurrentCulture);

    public static string MillisecondsFormat(string numberFormat) =>
        FormatWithUnit(numberFormat, MillisecondsUnit);

    public static string SecondsFormat(string numberFormat) =>
        FormatWithUnit(numberFormat, SecondsUnit);

    public static string MinutesFormat(string numberFormat) =>
        FormatWithUnit(numberFormat, MinutesUnit);

    public static string HoursFormat(string numberFormat) =>
        FormatWithUnit(numberFormat, HoursUnit);

    public static string DaysFormat(string numberFormat) =>
        FormatWithUnit(numberFormat, DaysUnit);

    public static string FormatMilliseconds<T>(T value, string? format = null) where T : IFormattable =>
        MillisecondsFormat(value.ToString(format, CultureInfo.CurrentCulture));

    public static string FormatSeconds<T>(T value, string? format = null) where T : IFormattable =>
        SecondsFormat(value.ToString(format, CultureInfo.CurrentCulture));

    public static string FormatMinutes<T>(T value, string? format = null) where T : IFormattable =>
        MinutesFormat(value.ToString(format, CultureInfo.CurrentCulture));

    public static string FormatHours<T>(T value, string? format = null) where T : IFormattable =>
        HoursFormat(value.ToString(format, CultureInfo.CurrentCulture));

    public static string FormatDays<T>(T value, string? format = null) where T : IFormattable =>
        DaysFormat(value.ToString(format, CultureInfo.CurrentCulture));

    public static string FormatMinutesSeconds(long minutes, long seconds) =>
        IsChinese
            ? $"{minutes}分{seconds}秒"
            : $"{minutes} min {seconds} s";

    public static string FormatHoursMinutes(long hours, long minutes, string? minutesFormat = null)
    {
        var minutesText = minutes.ToString(minutesFormat, null);
        return IsChinese
            ? $"{hours}{HoursUnit}{minutesText}分"
            : $"{hours} h {minutesText} min";
    }

    public static string FormatDaysHours(long days, long hours, string? hoursFormat = null)
    {
        var hoursText = hours.ToString(hoursFormat, null);
        return IsChinese
            ? $"{days}天{hoursText}{HoursUnit}"
            : $"{days} d {hoursText} h";
    }

    public static string FormatDaysHoursMinutesSeconds(long days, long hours, long minutes, long seconds) =>
        IsChinese
            ? $"{days}天{hours}{(IsTraditionalChinese ? "時" : "时")}{minutes}分{seconds}秒"
            : $"{days} d {hours} h {minutes} min {seconds} s";

    private static bool IsChinese => Mode == NumberDisplayMode.Chinese;

    private static bool IsTraditionalChinese => OmniLoc.CurrentLanguage == UILanguage.TraditionalChinese;

    private static string FormatWithUnit(string numberFormat, string unit) =>
        IsChinese ? $"{numberFormat}{unit}" : $"{numberFormat} {unit}";
}
