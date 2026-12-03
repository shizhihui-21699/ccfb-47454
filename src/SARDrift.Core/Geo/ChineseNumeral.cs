using System.Text;

namespace SARDrift.Core.Geo;

/// <summary>
/// 解析口述/转写文本中的中文数字（0–99999，支持“三十”“十二”“一百二十二”“零点五”）。
/// 语音转写常把坐标读成“北纬三十度十二分”，本类把它还原为数值。
/// </summary>
public static class ChineseNumeral
{
    private static readonly Dictionary<char, int> Digit = new()
    {
        ['零'] = 0, ['〇'] = 0, ['一'] = 1, ['二'] = 2, ['两'] = 2,
        ['三'] = 3, ['四'] = 4, ['五'] = 5, ['六'] = 6,
        ['七'] = 7, ['八'] = 8, ['九'] = 9,
    };

    /// <summary>尝试解析纯中文数字串（可含“十/百/千”与小数点“点”）。</summary>
    public static bool TryParse(string? text, out double value)
    {
        value = 0;
        if (string.IsNullOrWhiteSpace(text)) return false;

        var s = text.Trim();
        var dotIndex = s.IndexOf('点');
        string integerPart;
        string? fractionalPart = null;
        if (dotIndex >= 0)
        {
            integerPart = s[..dotIndex];
            fractionalPart = s[(dotIndex + 1)..];
        }
        else
        {
            integerPart = s;
        }

        if (!TryParseInteger(integerPart, out var integer)) return false;

        var fraction = 0.0;
        if (fractionalPart is { Length: > 0 })
        {
            var fracDigits = new StringBuilder();
            foreach (var ch in fractionalPart)
            {
                if (Digit.TryGetValue(ch, out var d)) fracDigits.Append(d);
                else if (ch is '十' or '百' or '千') return false; // 小数部分按逐位读
                else return false;
            }
            if (fracDigits.Length == 0) return false;
            if (!double.TryParse("0." + fracDigits, System.Globalization.CultureInfo.InvariantCulture, out fraction))
                return false;
        }

        value = integer + fraction;
        return true;
    }

    private static bool TryParseInteger(string s, out long result)
    {
        result = 0;
        if (s.Length == 0) return false;

        // 纯阿拉伯数字
        if (s.All(char.IsAsciiDigit))
        {
            return long.TryParse(s, out result);
        }

        long total = 0;   // 已完成的高位段（千/百级）
        long section = 0; // 当前十/个位段
        var hasAny = false;

        foreach (var ch in s)
        {
            if (Digit.TryGetValue(ch, out var d))
            {
                section = d; // 个位数字；若后面跟“十”，由单位词放大
                hasAny = true;
            }
            else if (ch == '十')
            {
                total += (section == 0 ? 1 : section) * 10;
                section = 0;
                hasAny = true;
            }
            else if (ch == '百')
            {
                total += (section == 0 ? 1 : section) * 100;
                section = 0;
                hasAny = true;
            }
            else if (ch == '千')
            {
                total += (section == 0 ? 1 : section) * 1000;
                section = 0;
                hasAny = true;
            }
            else if (ch == '零' || ch == '〇')
            {
                section = 0;
            }
            else
            {
                return false;
            }
        }

        result = total + section;
        return hasAny;
    }

    /// <summary>
    /// 在文本中查找紧跟在单位词（度/分/秒 或 °/′/″）之前的数字片段，
    /// 支持阿拉伯数字与中文数字。返回解析值；找不到返回 null。
    /// </summary>
    public static double? ParseNumberBeforeUnit(string text, string unitChars, int searchFrom = 0)
    {
        var unitIndex = text.IndexOfAny(unitChars.ToCharArray(), searchFrom);
        while (unitIndex >= 0)
        {
            var start = unitIndex - 1;
            // 向前吞掉数字/中文数字字符
            while (start >= 0 && IsNumberChar(text[start])) start--;
            var token = text[(start + 1)..unitIndex];
            if (token.Length > 0)
            {
                if (double.TryParse(token, System.Globalization.NumberStyles.Float,
                        System.Globalization.CultureInfo.InvariantCulture, out var arabic))
                    return arabic;
                if (TryParse(token, out var chinese))
                    return chinese;
            }
            unitIndex = text.IndexOfAny(unitChars.ToCharArray(), unitIndex + 1);
        }
        return null;
    }

    private static bool IsNumberChar(char ch) =>
        char.IsAsciiDigit(ch) || ch is '.' || Digit.ContainsKey(ch) || ch is '十' or '百' or '千' or '点';
}
