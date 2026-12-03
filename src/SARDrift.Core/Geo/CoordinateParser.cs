using System.Globalization;
using System.Text.RegularExpressions;

namespace SARDrift.Core.Geo;

/// <summary>
/// 从协调员口述/转写文本中解析经纬度。支持：
/// <list type="bullet">
/// <item>中文半球 + 度分秒/十进制度：<c>北纬三十度十二分三十秒、东经一百二十二度四十五分二十秒</c></item>
/// <item>符号 DMS + N/S/E/W：<c>30°12′34″N 122°45′12″E</c></item>
/// <item>十进制坐标对：<c>30.2083, 122.7556</c></item>
/// </list>
/// 中文数字（三十、一百二十二）与阿拉伯数字均可。
/// </summary>
public static partial class CoordinateParser
{
    private const string LatKeywords = "北纬|南纬";
    private const string LonKeywords = "东经|西经";
    private const string HemiKeywordPattern = @"北纬|南纬|东经|西经";

    [GeneratedRegex(HemiKeywordPattern)]
    private static partial Regex HemiKeywordRegex();

    [GeneratedRegex(
        @"(?<deg>\d{1,3}(?:\.\d+)?)\s*[°º]\s*(?:(?<min>\d{1,2}(?:\.\d+)?)\s*[′'’]\s*)?(?:(?<sec>\d{1,2}(?:\.\d+)?)\s*[″""]\s*)?(?<hemi>[NSEWnsew])",
        RegexOptions.Compiled)]
    private static partial Regex DmsLetterRegex();

    [GeneratedRegex(
        @"(?:纬度|北纬|南纬|lat(?:itude)?)[\s:：]*(?<lat>-?\d{1,3}(?:\.\d+)?).{0,12}?(?:经度|东经|西经|lon(?:gitude)?)[\s:：]*(?<lon>-?\d{1,3}(?:\.\d+)?)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex DecimalLabeledRegex();

    /// <summary>尝试解析文本中的第一个坐标点。</summary>
    public static bool TryParse(string? text, out GeoPoint point)
    {
        point = default;
        if (string.IsNullOrWhiteSpace(text)) return false;

        if (TryParseChineseKeywords(text, out var kw))
        {
            point = kw;
            return true;
        }

        if (TryParseLetterDms(text, out var letter))
        {
            point = letter;
            return true;
        }

        if (TryParseLabeledDecimal(text, out var labeled))
        {
            point = labeled;
            return true;
        }

        if (TryParseBareDecimalPair(text, out var bare))
        {
            point = bare;
            return true;
        }

        return false;
    }

    /// <summary>解析失败时抛出 <see cref="FormatException"/>。</summary>
    public static GeoPoint Parse(string text) =>
        TryParse(text, out var p) ? p : throw new FormatException($"无法从文本中解析坐标：{text}");

    // ---------- 中文半球关键词 ----------

    private static bool TryParseChineseKeywords(string text, out GeoPoint point)
    {
        point = default;
        double? lat = null, lon = null;
        var matches = HemiKeywordRegex().Matches(text);
        for (var i = 0; i < matches.Count; i++)
        {
            var m = matches[i];
            var segmentStart = m.Index + m.Length;
            var segmentEnd = text.Length;
            // 截到下一个半球关键词为止
            for (var j = i + 1; j < matches.Count; j++)
            {
                if (matches[j].Index >= segmentStart)
                {
                    segmentEnd = matches[j].Index;
                    break;
                }
            }
            var segment = text[segmentStart..Math.Min(segmentEnd, segmentStart + 80)];
            var value = DmsFromSegment(segment);
            if (value is null) continue;

            var hemi = m.Value;
            var signed = hemi is "南纬" or "西经" ? -value.Value : value.Value;
            if (hemi is "北纬" or "南纬") lat = signed;
            else lon = signed;
        }

        if (lat is { } la && lon is { } lo && new GeoPoint(la, lo).IsValid)
        {
            point = new GeoPoint(la, lo);
            return true;
        }
        return false;
    }

    /// <summary>从“30度12分30秒”式片段中提取十进制度。</summary>
    internal static double? DmsFromSegment(string segment)
    {
        var deg = ChineseNumeral.ParseNumberBeforeUnit(segment, "度°º");
        // 有些口述省略“度”，直接是 30°12′ 或 三十 十二分 —— 若没有度单位，
        // 尝试把第一个数字整体当作度（由调用片段上下文保证）。
        if (deg is null)
        {
            var firstNum = Regex.Match(segment,
                @"(\d+(?:\.\d+)?|[零〇一二两三四五六七八九十百千]+)");
            if (firstNum.Success &&
                (double.TryParse(firstNum.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var d)
                 || ChineseNumeral.TryParse(firstNum.Groups[1].Value, out var dc)))
            {
                deg = d;
            }
        }
        if (deg is null) return null;

        var min = ChineseNumeral.ParseNumberBeforeUnit(segment, "分′'’");
        var sec = ChineseNumeral.ParseNumberBeforeUnit(segment, "秒″\"");

        var decimalDegrees = deg.Value + (min ?? 0) / 60.0 + (sec ?? 0) / 3600.0;
        return decimalDegrees;
    }

    // ---------- 字母后缀 DMS ----------

    private static bool TryParseLetterDms(string text, out GeoPoint point)
    {
        point = default;
        double? lat = null, lon = null;
        foreach (Match m in DmsLetterRegex().Matches(text))
        {
            var deg = double.Parse(m.Groups["deg"].Value, CultureInfo.InvariantCulture);
            var min = m.Groups["min"].Success
                ? double.Parse(m.Groups["min"].Value, CultureInfo.InvariantCulture) : 0;
            var sec = m.Groups["sec"].Success
                ? double.Parse(m.Groups["sec"].Value, CultureInfo.InvariantCulture) : 0;
            var value = deg + min / 60.0 + sec / 3600.0;
            var hemi = m.Groups["hemi"].Value.ToUpperInvariant()[0];
            if (hemi is 'S' or 'W') value = -value;
            if (hemi is 'N' or 'S') lat = value;
            else lon = value;
        }
        if (lat is { } la && lon is { } lo && new GeoPoint(la, lo).IsValid)
        {
            point = new GeoPoint(la, lo);
            return true;
        }
        return false;
    }

    // ---------- 带标签十进制 ----------

    private static bool TryParseLabeledDecimal(string text, out GeoPoint point)
    {
        point = default;
        var m = DecimalLabeledRegex().Match(text);
        if (!m.Success) return false;
        var lat = double.Parse(m.Groups["lat"].Value, CultureInfo.InvariantCulture);
        var lon = double.Parse(m.Groups["lon"].Value, CultureInfo.InvariantCulture);
        var p = new GeoPoint(lat, lon);
        if (!p.IsValid) return false;
        point = p;
        return true;
    }

    /// <summary>裸十进制坐标对 <c>30.2083,122.7556</c>（纬度在前）。</summary>
    private static bool TryParseBareDecimalPair(string text, out GeoPoint point)
    {
        point = default;
        var matches = Regex.Matches(text,
            @"(?<lat>-?\d{1,3}\.\d{2,})\s*[,，、]\s*(?<lon>-?\d{1,3}\.\d{2,})");
        foreach (Match m in matches)
        {
            var lat = double.Parse(m.Groups["lat"].Value, CultureInfo.InvariantCulture);
            var lon = double.Parse(m.Groups["lon"].Value, CultureInfo.InvariantCulture);
            var p = new GeoPoint(lat, lon);
            if (p.IsValid && Math.Abs(lat) <= 90 && Math.Abs(lon) <= 180)
            {
                point = p;
                return true;
            }
        }
        return false;
    }
}
