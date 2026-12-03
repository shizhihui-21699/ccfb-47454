using System.Globalization;
using System.Text.RegularExpressions;
using SARDrift.Core.Geo;

namespace SARDrift.Core.Agent;

/// <summary>从中文口述中解析时间表达，返回带时区偏移的 <see cref="DateTimeOffset"/>。</summary>
public static partial class ChineseTimeParser
{
    // 2026-12-04 08:30 / 2026/12/4 8:05
    [GeneratedRegex(
        @"(?<y>20\d{2})[-/年](?<m>\d{1,2})[-/月](?<d>\d{1,2})[日号]?\s*(?<h>\d{1,2})?[:：时]?\s*(?<min>\d{1,2})?\s*分?",
        RegexOptions.Compiled)]
    private static partial Regex AbsoluteDateTimeRegex();

    // 12月4日 08时05分 / 12月4日早上6点05分 / 12月4日上午八点
    [GeneratedRegex(
        @"(?<m>\d{1,2}|[零〇一二两三四五六七八九十]+)\s*月\s*(?<d>\d{1,2}|[零〇一二两三四五六七八九十]+)\s*[日号]?" +
        @".{0,6}?(?:(?<period>凌晨|清早|清晨|早上|早晨|上午|中午|下午|傍晚|晚上|晚间|夜里|夜间)?)?" +
        @"\s*(?<h>\d{1,2}|[零〇一二两三四五六七八九十]+)\s*[时点:：]\s*(?<min>\d{1,2}|[零〇一二两三四五六七八九十]+|半)?\s*分?",
        RegexOptions.Compiled)]
    private static partial Regex MonthDayTimeRegex();

    // 今天/昨天 + 早上六点十分 / 上午8点 / 14时20分（分隔符只认“时/点”，
    // 避免把报告编号 “S01：08时40分” 中的全角冒号误判为时间）
    [GeneratedRegex(
        @"(?<day>今天|今日|昨天|昨日|前天|大前天)?\s*" +
        @"(?<period>凌晨|清早|清晨|早上|早晨|上午|中午|下午|傍晚|晚上|晚间|夜里|夜间)?" +
        @"\s*(?<h>\d{1,2}|[零〇一二两三四五六七八九十]+)\s*[时点]\s*" +
        @"(?<min>\d{1,2}|[零〇一二两三四五六七八九十]+|半)?\s*分?",
        RegexOptions.Compiled)]
    private static partial Regex ClockTimeRegex();

    // 严格 HH:MM / HH：MM（分钟两位，数字前不能是字母/数字，排除 S01：… 编号）
    [GeneratedRegex(
        @"(?<![A-Za-z0-9])(?<h>\d{1,2})[:：](?<min>\d{2})(?!\d)",
        RegexOptions.Compiled)]
    private static partial Regex ColonClockRegex();

    // N分钟前 / N小时前 / N天前 / 刚才
    [GeneratedRegex(
        @"(?<n>\d+(?:\.\d+)?|[零〇一二两三四五六七八九十百千]+)\s*(?<unit>分钟|分|小时|个小时|钟头|天|日)\s*前",
        RegexOptions.Compiled)]
    private static partial Regex AgoRegex();

    /// <summary>
    /// 解析文本中的时间。<paramref name="now"/> 为参考当前时刻（演示可注入固定时钟）。
    /// 找不到返回 null。
    /// </summary>
    public static DateTimeOffset? TryParse(string? text, DateTimeOffset now)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var t = text;
        var offset = now.Offset;

        // 1) 完整年月日
        var abs = AbsoluteDateTimeRegex().Match(t);
        if (abs.Success)
        {
            if (TryInt(abs.Groups["y"].Value, out var y) &&
                TryInt(abs.Groups["m"].Value, out var mo) &&
                TryInt(abs.Groups["d"].Value, out var d))
            {
                var h = ParseOptionalInt(abs.Groups["h"]);
                var min = ParseOptionalInt(abs.Groups["min"]);
                if (IsValidDate(y, mo, d, h ?? 0, min ?? 0))
                    return new DateTimeOffset(y, mo, d, h ?? 0, min ?? 0, 0, offset);
            }
        }

        // 2) M月D日 + 时刻
        var md = MonthDayTimeRegex().Match(t);
        if (md.Success)
        {
            if (TryInt(md.Groups["m"].Value, out var mo) && TryInt(md.Groups["d"].Value, out var d))
            {
                var h = ParseHour(md.Groups["h"].Value, md.Groups["period"].Value);
                var min = ParseMinute(md.Groups["min"]);
                var year = now.Year;
                // 若日期在未来超过 20 天，可能是去年（口述跨年）；本场景均为当天，简单处理
                if (IsValidDate(year, mo, d, h, min))
                    return new DateTimeOffset(year, mo, d, h, min, 0, offset);
                if (IsValidDate(year - 1, mo, d, h, min))
                    return new DateTimeOffset(year - 1, mo, d, h, min, 0, offset);
            }
        }

        // 3) 相对时间：N 小时/分钟/天前
        var ago = AgoRegex().Match(t);
        if (ago.Success && TryParseNumber(ago.Groups["n"].Value, out var n))
        {
            var unit = ago.Groups["unit"].Value;
            var delta = unit switch
            {
                "分钟" or "分" => TimeSpan.FromMinutes(n),
                "小时" or "个小时" or "钟头" => TimeSpan.FromHours(n),
                "天" or "日" => TimeSpan.FromDays(n),
                _ => TimeSpan.Zero,
            };
            return now - delta;
        }
        if (t.Contains("刚才", StringComparison.Ordinal) || t.Contains("刚刚", StringComparison.Ordinal))
            return now - TimeSpan.FromMinutes(10);

        // 4) 严格 HH:MM（如 08:40）
        var colon = ColonClockRegex().Match(t);
        if (colon.Success &&
            int.TryParse(colon.Groups["h"].Value, out var ch) &&
            int.TryParse(colon.Groups["min"].Value, out var cmin))
        {
            var cd = now.Date;
            if (IsValidDate(cd.Year, cd.Month, cd.Day, ch, cmin))
                return new DateTimeOffset(cd.Year, cd.Month, cd.Day, ch, cmin, 0, offset);
        }

        // 5) 今天/昨天 + 钟点
        var clock = ClockTimeRegex().Match(t);
        if (clock.Success && clock.Groups["h"].Success)
        {
            var dayWord = clock.Groups["day"].Value;
            var dayOffset = dayWord switch
            {
                "昨天" or "昨日" => -1,
                "前天" or "大前天" => -2,
                _ => 0, // 今天/今日或未指明（默认今天）
            };
            var h = ParseHour(clock.Groups["h"].Value, clock.Groups["period"].Value);
            var min = ParseMinute(clock.Groups["min"]);
            var date = now.Date.AddDays(dayOffset);
            if (IsValidDate(date.Year, date.Month, date.Day, h, min))
                return new DateTimeOffset(date.Year, date.Month, date.Day, h, min, 0, offset);
        }

        return null;
    }

    /// <summary>解析“6点05分 / 六点十分 / 14时20分”的小时，并按上午/下午校正。</summary>
    private static int ParseHour(string raw, string period)
    {
        if (!TryParseNumber(raw, out var h)) return 0;
        var hour = (int)h;
        var p = period ?? "";
        var isPm = p.Contains("下午", StringComparison.Ordinal) ||
                   p.Contains("傍晚", StringComparison.Ordinal) ||
                   p.Contains("晚上", StringComparison.Ordinal) ||
                   p.Contains("晚间", StringComparison.Ordinal) ||
                   p.Contains("夜里", StringComparison.Ordinal) ||
                   p.Contains("夜间", StringComparison.Ordinal);
        var isNoon = p.Contains("中午", StringComparison.Ordinal);
        if (isPm && hour < 12) hour += 12;
        if (isNoon && hour < 11) hour += 12;
        // 凌晨 0–5 点保持
        return Math.Clamp(hour, 0, 23);
    }

    private static int? ParseOptionalInt(Group g) =>
        g.Success && TryParseNumber(g.Value, out var v) ? (int)v : null;

    /// <summary>解析分钟组，支持“半”=30 分。</summary>
    private static int ParseMinute(Group g)
    {
        if (!g.Success) return 0;
        if (g.Value == "半") return 30;
        return ParseOptionalInt(g) ?? 0;
    }

    private static bool TryInt(string s, out int v)
    {
        if (TryParseNumber(s, out var d))
        {
            v = (int)d;
            return v >= 0;
        }
        v = 0;
        return false;
    }

    private static bool TryParseNumber(string s, out double v)
    {
        if (string.IsNullOrWhiteSpace(s)) { v = 0; return false; }
        if (double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out v)) return true;
        return ChineseNumeral.TryParse(s, out v);
    }

    private static bool IsValidDate(int y, int m, int d, int h, int min) =>
        m is >= 1 and <= 12 && d is >= 1 and <= 31 && h is >= 0 and <= 23 && min is >= 0 and <= 59
        && DateTime.DaysInMonth(y, m) >= d;
}
