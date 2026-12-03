namespace SARDrift.Core.Agent;

/// <summary>中文风向/流向方位名 ↔ 方位角（自正北顺时针）。采用最长匹配以处理
/// “东北偏东”“东南偏南”等口述。注意：风向名表示风的<b>来向</b>。</summary>
public static class ChineseCompass
{
    // 十六方位（键为去掉空格的中文名，值为方位角）
    private static readonly (string Name, double Bearing)[] Points =
    {
        ("北", 0), ("北北东", 22.5), ("东北", 45), ("东东北", 67.5),
        ("东", 90), ("东南东", 112.5), ("东南", 135), ("南东南", 157.5),
        ("南", 180), ("南西南", 202.5), ("西南", 225), ("西西南", 247.5),
        ("西", 270), ("西西北", 292.5), ("西北", 315), ("北西北", 337.5),
    };

    /// <summary>从文本中识别最长的方位名并返回方位角；无匹配返回 null。</summary>
    public static double? Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var t = text.Replace(" ", "").Replace("　", "");

        double? best = null;
        var bestLen = 0;
        foreach (var (name, bearing) in Points)
        {
            if (t.Contains(name, StringComparison.Ordinal) && name.Length > bestLen)
            {
                best = bearing;
                bestLen = name.Length;
            }
        }
        return best;
    }

    /// <summary>解析“风向东北风 / 流向东南 / 方位 315 度”中的方位，支持数字角度。</summary>
    public static double? ParseBearingPhrase(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var numeric = System.Text.RegularExpressions.Regex.Match(
            text, @"(\d{1,3}(?:\.\d+)?)\s*(?:度|°)");
        if (numeric.Success && double.TryParse(numeric.Groups[1].Value,
                System.Globalization.CultureInfo.InvariantCulture, out var deg))
            return Geo.GeoMath.NormalizeBearing(deg);
        return Parse(text);
    }
}
