using System.Text.RegularExpressions;
using SARDrift.Core.Drift;
using SARDrift.Core.Fusion;
using SARDrift.Core.Geo;
using SARDrift.Core.Search;

namespace SARDrift.Core.Agent;

/// <summary>从一句协调员口述中抽取的结构化要素（本地替身模型的“理解结果”）。</summary>
public sealed record NluExtraction
{
    /// <summary>意图：drift=首次漂移推算；sighting=目击报告融合；assets=力量与搜寻规划；unknown。</summary>
    public required string Intent { get; init; }
    public TargetKind? Target { get; init; }
    public DateTimeOffset? IncidentTime { get; init; }
    public GeoPoint? Position { get; init; }
    public WindObservation? Wind { get; init; }
    public CurrentObservation? Current { get; init; }
    public SightingDraft? Sighting { get; init; }
    public IReadOnlyList<SweepAsset> Assets { get; init; } = Array.Empty<SweepAsset>();
    /// <summary>文本中明确给出的“现在”时刻（如有）。</summary>
    public DateTimeOffset? StatedNow { get; init; }
    public List<string> Notes { get; init; } = new();
}

/// <summary>目击报告抽取草稿。</summary>
public sealed record SightingDraft(
    DateTimeOffset Time,
    GeoPoint Position,
    SightingQuality Quality,
    double? SigmaM,
    string? Source,
    string? Note);

/// <summary>
/// 离线中文理解器：在不连外网、没有大模型的值班网环境下，
/// 由“本地替身模型”调用的确定性 NLU 组件（也是替身模型自身的实体抽取能力）。
/// 真实部署时可把 <see cref="StubLocalModel"/> 换成内网本地大模型，
/// 工具契约保持不变。
/// </summary>
public static partial class ChineseNlu
{
    [GeneratedRegex(@"(\d{1,3}(?:\.\d+)?)\s*(米每秒|m/s|米/秒|mps|节|kn|knots|公里每小时|千米每小时|km/h)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex SpeedWithUnitRegex();

    [GeneratedRegex(@"(\d{1,2})\s*级", RegexOptions.Compiled)]
    private static partial Regex BeaufortRegex();

    [GeneratedRegex(@"扫海宽度\s*(?:约|为|是)?\s*(\d+(?:\.\d+)?)\s*(米|m|-metres?)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex SweepWidthRegex();

    [GeneratedRegex(@"航速\s*(?:约|为|是)?\s*(\d+(?:\.\d+)?)\s*(节|kn|knots|海里/小时|海里每小时|公里/时|km/h)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex SpeedKnotsRegex();

    [GeneratedRegex(@"(?:续航|自持力|航程)[^0-9]{0,6}(\d+(?:\.\d+)?)\s*(小时|h|个小时)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex EnduranceRegex();

    [GeneratedRegex(@"定位误差\s*(?:约|为|是)?\s*(\d+(?:\.\d+)?)\s*(米|m)", RegexOptions.Compiled)]
    private static partial Regex PositionErrorRegex();

    /// <summary>对一句口述做完整抽取。<paramref name="now"/> 为参考当前时刻。</summary>
    public static NluExtraction Extract(string utterance, DateTimeOffset now)
    {
        var text = utterance ?? "";
        var notes = new List<string>();

        var hasSightingWord = text.Contains("目击", StringComparison.Ordinal) ||
                               text.Contains("看到", StringComparison.Ordinal) ||
                               text.Contains("发现", StringComparison.Ordinal) ||
                               text.Contains("报告", StringComparison.Ordinal);
        var hasAssetWord = text.Contains("扫海宽度", StringComparison.Ordinal) ||
                           text.Contains("可用力量", StringComparison.Ordinal) ||
                           text.Contains("可用船", StringComparison.Ordinal);

        var target = TargetProfileTable.DetectKind(text);
        GeoPoint? position = CoordinateParser.TryParse(text, out var p) ? p : null;

        // 风与海流在口述中各有语境区段：以“海流/洋流/潮流”为界，
        // 避免把“航速14节”“海流0.5节”等速度误当成风速。
        var currentKeywordIdx = new[] { "海流", "洋流", "潮流" }
            .Select(k => text.IndexOf(k, StringComparison.Ordinal))
            .Where(i => i >= 0)
            .DefaultIfEmpty(-1)
            .Min();
        var windZone = currentKeywordIdx >= 0 ? text[..currentKeywordIdx] : text;
        var currentZone = currentKeywordIdx >= 0 ? text[currentKeywordIdx..] : text;
        var wind = ExtractWind(windZone, notes);
        var current = ExtractCurrent(currentZone, notes);

        // 时间：协调员口述中落水/遇险时间通常是整句第一个完整时间表达
        // （“12月4日6点05分……现在上午10点”），整句解析按 日期→相对→钟点 的优先级
        // 能正确取到事件时间；仅当整句解析失败时，才在事件关键词附近的短窗口内兜底。
        DateTimeOffset? incidentTime = ChineseTimeParser.TryParse(text, now);
        if (incidentTime is null)
        {
            foreach (var kw in new[] { "落水时间", "落水", "遇险时间", "失事时间", "失联时间", "出事时间" })
            {
                var idx = text.IndexOf(kw, StringComparison.Ordinal);
                if (idx < 0) continue;
                var window = text[Math.Max(0, idx - 45)..Math.Min(text.Length, idx + 30)];
                incidentTime = ChineseTimeParser.TryParse(window, now);
                if (incidentTime.HasValue) break;
            }
        }

        DateTimeOffset? statedNow = null;
        var nowMatch = Regex.Match(text, @"现在(?:时间)?(?:是|为)?\s*([^\s，。；,;]{2,12})");
        if (nowMatch.Success)
            statedNow = ChineseTimeParser.TryParse(nowMatch.Groups[1].Value, now)
                        ?? ChineseTimeParser.TryParse(text, now);

        SightingDraft? sighting = null;
        if (hasSightingWord && position is not null)
        {
            var sightTime = ChineseTimeParser.TryParse(text, now) ?? now;
            var quality = DetectQuality(text);
            double? sigma = null;
            var pe = PositionErrorRegex().Match(text);
            if (pe.Success && double.TryParse(pe.Groups[1].Value,
                    System.Globalization.CultureInfo.InvariantCulture, out var peM))
                sigma = peM;

            string? source = null;
            var srcMatch = Regex.Match(text, @"(?:报告人是|报告单位|来源|由)([^\s，。；,;]{2,20})");
            if (srcMatch.Success) source = srcMatch.Groups[1].Value;
            else
            {
                var heli = Regex.Match(text, @"([一-龥A-Za-z0-9\-]{2,16}?(?:直升机|飞机|无人机|轮|船|艇))");
                if (heli.Success && (text.Contains("直升机", StringComparison.Ordinal) ||
                                     text.Contains("救助", StringComparison.Ordinal)))
                    source = heli.Groups[1].Value;
            }

            sighting = new SightingDraft(sightTime, position.Value, quality, sigma, source,
                text.Length > 120 ? text[..120] : text);
        }

        var assets = ExtractAssets(text);

        string intent;
        if (hasAssetWord && assets.Count > 0) intent = "assets";
        else if (sighting is not null) intent = "sighting";
        else if (target is not null || position is not null || incidentTime is not null) intent = "drift";
        else intent = "unknown";

        return new NluExtraction
        {
            Intent = intent,
            Target = target,
            IncidentTime = incidentTime,
            Position = position,
            Wind = wind,
            Current = current,
            Sighting = sighting,
            Assets = assets,
            StatedNow = statedNow,
            Notes = notes,
        };
    }

    private static WindObservation? ExtractWind(string text, List<string> notes)
    {
        // 没有任何风语境时不要从“航速/扫海”等字段误抽风速
        if (!text.Contains('风', StringComparison.Ordinal) &&
            !text.Contains("风向", StringComparison.Ordinal) &&
            !text.Contains("风速", StringComparison.Ordinal) &&
            !text.Contains("风力", StringComparison.Ordinal))
            return null;

        double? dirFrom = null;
        // 风向数值：风向 315 度 / 风向为东北
        var windDirMatch = Regex.Match(text, @"风向(?:为|是|约)?\s*([0-9]{1,3}(?:\.[0-9]+)?\s*度|[东南西北]{1,4}风?|东南偏[东南西北]|东北偏[东南西北]|西南偏[东南西北]|西北偏[东南西北])");
        if (windDirMatch.Success)
        {
            var raw = windDirMatch.Groups[1].Value;
            if (raw.Any(char.IsDigit))
            {
                var num = Regex.Match(raw, @"\d+");
                if (num.Success) dirFrom = double.Parse(num.Value, System.Globalization.CultureInfo.InvariantCulture);
            }
            else
            {
                dirFrom = ChineseCompass.Parse(raw) ?? WindObservation.ChineseDirectionFrom(raw);
            }
        }
        // 也接受裸“东北风”
        var windToken = Regex.Match(text, @"[东南西北]{1,3}风").Value;
        dirFrom ??= ChineseCompass.Parse(windToken.Length > 0 ? windToken : text);

        double? speed = null;
        var speedMatch = SpeedWithUnitRegex().Match(text);
        if (speedMatch.Success)
        {
            var v = double.Parse(speedMatch.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
            var unit = speedMatch.Groups[2].Value.ToLowerInvariant();
            speed = unit switch
            {
                "米每秒" or "m/s" or "米/秒" or "mps" => v,
                "节" or "kn" or "knots" => GeoMath.KnotsToMps(v),
                "公里每小时" or "千米每小时" or "km/h" => v / 3.6,
                _ => v,
            };
        }
        else
        {
            var bf = BeaufortRegex().Match(text);
            if (bf.Success && int.TryParse(bf.Groups[1].Value, out var level))
                speed = WindObservation.BeaufortSpeedMid(level);
        }

        if (dirFrom is null && speed is null) return null;
        return new WindObservation(
            DirectionFromDeg: dirFrom ?? 0,
            SpeedMps: speed ?? 8.0,
            DirectionStdDeg: 10,
            SpeedStdMps: 1.5);
    }

    private static CurrentObservation? ExtractCurrent(string text, List<string> notes)
    {
        // 仅在出现海流/洋流/潮流语境时抽取
        if (!text.Contains("海流", StringComparison.Ordinal) &&
            !text.Contains("洋流", StringComparison.Ordinal) &&
            !text.Contains("潮流", StringComparison.Ordinal) &&
            !text.Contains("流压", StringComparison.Ordinal))
            return null;

        double? dirToward = null;
        var dirMatch = Regex.Match(text, @"流向(?:为|是|约)?\s*([0-9]{1,3}(?:\.[0-9]+)?\s*度|[东南西北]{1,4}(?:偏[东南西北])?)");
        if (dirMatch.Success)
            dirToward = ChineseCompass.ParseBearingPhrase(dirMatch.Groups[1].Value);
        dirToward ??= ChineseCompass.Parse(Regex.Match(text, @"[东南西北]{2,4}(?:偏[东南西北])?").Value);

        double? speed = null;
        var spMatch = Regex.Match(text,
            @"(?:海流|洋流|潮流)[^。；;]{0,30}?流速(?:为|是|约)?\s*(\d+(?:\.\d+)?)\s*(米每秒|米/秒|m/s|节|kn)");
        if (spMatch.Success)
        {
            var v = double.Parse(spMatch.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
            speed = spMatch.Groups[2].Value is "节" or "kn" ? GeoMath.KnotsToMps(v) : v;
        }
        else
        {
            var anySpeed = SpeedWithUnitRegex().Match(text);
            if (anySpeed.Success)
            {
                var v = double.Parse(anySpeed.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
                speed = anySpeed.Groups[2].Value.ToLowerInvariant() is "节" or "kn"
                    ? GeoMath.KnotsToMps(v) : v;
            }
        }

        if (dirToward is null && speed is null) return null;
        return new CurrentObservation(
            DirectionTowardDeg: dirToward ?? 90,
            SpeedMps: speed ?? 0.3,
            DirectionStdDeg: 15,
            SpeedStdMps: 0.05);
    }

    private static SightingQuality DetectQuality(string text)
    {
        if (text.Contains("定位误差", StringComparison.Ordinal) ||
            text.Contains("AIS", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("GPS", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("北斗", StringComparison.Ordinal))
            return SightingQuality.Precise;
        if (text.Contains("雷达", StringComparison.Ordinal) || text.Contains("光电", StringComparison.Ordinal))
            return SightingQuality.Radar;
        if (text.Contains("直升机", StringComparison.Ordinal) || text.Contains("飞机", StringComparison.Ordinal) ||
            text.Contains("无人机", StringComparison.Ordinal))
            return SightingQuality.AirVisual;
        if (text.Contains("疑似", StringComparison.Ordinal) || text.Contains("远远", StringComparison.Ordinal) ||
            text.Contains("可能是", StringComparison.Ordinal))
            return SightingQuality.DistantSuspect;
        if (text.Contains("确认", StringComparison.Ordinal) || text.Contains("清晰", StringComparison.Ordinal) ||
            text.Contains("可信度较高", StringComparison.Ordinal) || text.Contains("商船", StringComparison.Ordinal))
            return SightingQuality.ConfirmedVisual;
        return SightingQuality.Visual;
    }

    /// <summary>从“名称，扫海宽度X米，航速Y节，续航Z小时；…”式文本抽取可用力量。</summary>
    public static IReadOnlyList<SweepAsset> ExtractAssets(string text)
    {
        var assets = new List<SweepAsset>();
        if (!text.Contains("扫海宽度", StringComparison.Ordinal)) return assets;

        // 按分号/句号/换行切分力量条目
        var segments = Regex.Split(text, @"[；;\n。]")
            .Where(s => s.Contains("扫海宽度", StringComparison.Ordinal));

        foreach (var seg in segments)
        {
            var wm = SweepWidthRegex().Match(seg);
            if (!wm.Success) continue;
            var width = double.Parse(wm.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);

            var kn = 10.0;
            var sm = SpeedKnotsRegex().Match(seg);
            if (sm.Success)
            {
                var v = double.Parse(sm.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
                var unit = sm.Groups[2].Value.ToLowerInvariant();
                kn = unit is "km/h" or "公里/时" ? v / 1.852 : v; // km/h→节
            }

            double? endurance = null;
            var em = EnduranceRegex().Match(seg);
            if (em.Success)
                endurance = double.Parse(em.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
            else
            {
                // 兼容“8小时续航”这类数量在前的说法
                var eh = Regex.Match(seg, @"(\d+(?:\.\d+)?)\s*(?:小时|h)(?![^，,；;]*航速)");
                if (eh.Success)
                    endurance = double.Parse(eh.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
            }

            var name = ExtractAssetName(seg);
            var kind = DetectAssetKind(seg, name);

            assets.Add(new SweepAsset
            {
                Name = name,
                Kind = kind,
                SweepWidthM = width,
                SpeedKnots = kn,
                EnduranceHours = endurance,
            });
        }
        return assets;
    }

    private static string ExtractAssetName(string segment)
    {
        // 名称是“扫海宽度”前那个逗号从句的主语，例如 “海巡1201轮，扫海宽度220米”
        var m = Regex.Match(segment,
            @"(?<name>[^，,；;：:。\n]{2,30}?)\s*[，,]\s*扫海宽度",
            RegexOptions.Compiled);
        var candidate = m.Success ? m.Groups["name"].Value.Trim() : "";
        foreach (var prefix in new[] { "可用力量如下", "可用船机如下", "可用力量", "可用船机", "现有力量", "现有", "附近还有", "附近", "还有", "另有", "其中" })
        {
            if (candidate.StartsWith(prefix, StringComparison.Ordinal))
                candidate = candidate[prefix.Length..].Trim();
        }
        if (candidate.Length is >= 2 and <= 30) return candidate;

        var head = Regex.Split(segment, @"[，,：:]")[0].Trim();
        return string.IsNullOrWhiteSpace(head) ? "未命名平台" : head[..Math.Min(head.Length, 30)];
    }

    private static string DetectAssetKind(string segment, string name)
    {
        var t = segment + name;
        if (t.Contains("直升机", StringComparison.Ordinal) || t.Contains("直升", StringComparison.Ordinal))
            return "helicopter";
        if (t.Contains("无人机", StringComparison.Ordinal)) return "uav";
        if (t.Contains("固定翼", StringComparison.Ordinal) || t.Contains("飞机", StringComparison.Ordinal) ||
            t.Contains("运输机", StringComparison.Ordinal)) return "fixedwing";
        return "ship";
    }
}
