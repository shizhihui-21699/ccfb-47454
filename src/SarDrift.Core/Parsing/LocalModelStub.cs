using System.Text.Json;
using System.Text.RegularExpressions;

namespace SarDrift.Core.Parsing;

/// <summary>本地替身的一次应答: 要么是一次工具调用, 要么是直接回复文本。</summary>
public sealed record ModelTurn(
    string? ToolName,
    Dictionary<string, object?>? ToolArgs,
    string Narrative)
{
    public bool IsToolCall => ToolName is not null;

    public JsonDocument ArgsAsJson() =>
        JsonSerializer.SerializeToDocument(ToolArgs ?? new Dictionary<string, object?>());
}

/// <summary>
/// 本地模型替身: 值班网不连外网, 由本规则引擎模拟大模型的
/// "理解口述 → 生成工具调用"行为。接口与真实模型对齐(产出工具名+JSON参数),
/// 将来接入内网模型时只需替换本类。
/// 支持口述要素: 落水时间、最后已知位置(度分/十进制)、目标类型、
/// 风向风力(级/节)、潮流(流向/流速)、目击报告、船机登记、搜寻方案。
/// </summary>
public sealed partial class LocalModelStub
{
    private readonly DateTimeOffset _now;

    public LocalModelStub(DateTimeOffset? now = null) => _now = now ?? DateTimeOffset.Now;

    private static readonly (string Name, double Deg)[] Compass =
    [
        ("东北", 45), ("东南", 135), ("西南", 225), ("西北", 315),
        ("北", 0), ("东", 90), ("南", 180), ("西", 270),
    ];

    /// <summary>蒲福风级 → 风速(节, 取该级中值)。</summary>
    private static readonly double[] BeaufortKnots =
        [0, 2, 5, 9, 13, 18, 24, 30, 37, 44, 52, 60, 64];

    public ModelTurn Respond(string utterance)
    {
        string text = utterance.Trim();
        if (text.Length == 0)
            return Text("请口述事件要素。");

        if (ContainsAny(text, "目击", "发现目标", "发现疑似"))
            return ParseSighting(text);
        if (ContainsAny(text, "搜寻方案", "搜索方案", "制定方案", "搜寻计划"))
            return ParsePlan(text);
        if (ContainsAny(text, "状态", "当前基准"))
            return new ModelTurn("GetStatus", null, "查询当前事件状态。");
        if (ContainsAny(text, "落水", "遇险", "救生筏", "渔船"))
            return ParseIncident(text);
        if (ContainsAny(text, "帮助", "怎么用"))
            return Text(Help);

        return Text("未能理解。可口述: 落水事件(时间/位置/目标/风流)、目击报告、船机与搜寻方案。输入“帮助”查看示例。");
    }

    // ---------- 事件与漂移推算 ----------

    private ModelTurn ParseIncident(string text)
    {
        var time = ParseTime(text) ?? _now;
        var pos = ParsePosition(text);
        if (pos is null)
            return Text("缺少最后已知位置, 请按“北纬28度15分 东经122度30分”或“28.25N 122.5E”口述。");

        string target = ContainsAny(text, "救生筏") ? "LifeRaft"
            : ContainsAny(text, "渔船") ? "SmallFishingBoat"
            : "PersonInWater";

        var (windFrom, windKn) = ParseWind(text);
        var (setDeg, driftKn) = ParseCurrent(text);

        // 推算到当前时刻(或口述的"推算到X时")
        var targetTime = ParseTime(text, "推算到") ?? _now;
        if (targetTime < time) targetTime = targetTime.AddDays(1);

        var args = new Dictionary<string, object?>
        {
            ["lat"] = pos.Value.lat,
            ["lon"] = pos.Value.lon,
            ["lkpTime"] = time.ToString("o"),
            ["targetTime"] = targetTime.ToString("o"),
            ["target"] = target,
            ["windFromDeg"] = windFrom,
            ["windKnots"] = windKn,
            ["currentSetDeg"] = setDeg,
            ["currentDriftKnots"] = driftKn,
        };
        return new ModelTurn("ComputeDrift", args,
            $"收到: {TargetName(target)}, 落水 {time:HH:mm}, 位置 {pos.Value.lat:F4}N {pos.Value.lon:F4}E, 调用漂移计算工具划定搜索区。");
    }

    // ---------- 目击报告 ----------

    private ModelTurn ParseSighting(string text)
    {
        var pos = ParsePosition(text);
        if (pos is null)
            return Text("目击报告缺少位置, 请补充经纬度。");
        var time = ParseTime(text) ?? _now;

        double reliability = 0.7;
        var rm = ReliabilityRe().Match(text);
        if (rm.Success) reliability = double.Parse(rm.Groups[1].Value);
        else if (ContainsAny(text, "确认", "可靠")) reliability = 0.9;
        else if (ContainsAny(text, "疑似", "不确定")) reliability = 0.4;

        var args = new Dictionary<string, object?>
        {
            ["lat"] = pos.Value.lat,
            ["lon"] = pos.Value.lon,
            ["time"] = time.ToString("o"),
            ["reliability"] = reliability,
            ["source"] = "值班员口述",
        };
        return new ModelTurn("AddSighting", args,
            $"录入目击报告({time:HH:mm}, 可信度 {reliability:F1}), 与推算结果合并修正。");
    }

    // ---------- 搜寻方案 ----------

    private ModelTurn ParsePlan(string text)
    {
        // 先登记口述中的船机, 再制定方案
        var units = new List<Dictionary<string, object?>>();
        foreach (Match m in UnitRe().Matches(text))
        {
            units.Add(new Dictionary<string, object?>
            {
                ["name"] = m.Groups[1].Value,
                ["sweepWidthNm"] = double.Parse(m.Groups[2].Value),
                ["speedKnots"] = double.Parse(m.Groups[3].Value),
            });
        }

        string? pattern = ContainsAny(text, "扇形") ? "SectorSearch"
            : ContainsAny(text, "扩展方形", "方形") ? "ExpandingSquare" : null;

        var planArgs = new Dictionary<string, object?>();
        if (pattern is not null) planArgs["pattern"] = pattern;

        if (units.Count > 0)
        {
            // 复合调用: 先登记船机
            PendingPlanArgs = planArgs;
            return new ModelTurn("RegisterUnits",
                new Dictionary<string, object?> { ["units"] = units },
                $"登记 {units.Count} 艘船机, 随后制定搜寻方案。");
        }
        return new ModelTurn("PlanSearch", planArgs, "按当前基准点与已登记船机制定搜寻方案。");
    }

    /// <summary>复合口述时, 登记船机后待执行的方案参数(由调用方接续处理)。</summary>
    public Dictionary<string, object?>? PendingPlanArgs { get; private set; }

    public Dictionary<string, object?>? ConsumePendingPlan()
    {
        var p = PendingPlanArgs;
        PendingPlanArgs = null;
        return p;
    }

    // ---------- 要素解析 ----------

    private DateTimeOffset? ParseTime(string text, string? prefix = null)
    {
        var source = text;
        if (prefix is not null)
        {
            int i = text.IndexOf(prefix, StringComparison.Ordinal);
            if (i < 0) return null;
            source = text[(i + prefix.Length)..];
        }
        var m = TimeRe().Match(source);
        if (!m.Success) return null;
        int hh = int.Parse(m.Groups[1].Value);
        int mm = m.Groups[2].Success ? int.Parse(m.Groups[2].Value) : 0;
        if (ContainsAny(source, "下午", "傍晚") && hh < 12) hh += 12;
        if (ContainsAny(source, "晚上", "夜间") && hh < 12) hh += 12;
        var d = _now.Date;
        return new DateTimeOffset(new DateTime(d.Year, d.Month, d.Day, hh, mm, 0), _now.Offset);
    }

    private static (double lat, double lon)? ParsePosition(string text)
    {
        // 形式一: 北纬28度15分 东经122度30分 / 北纬28.25度 东经122.5度
        var m = DmsRe().Match(text);
        if (m.Success)
        {
            double lat = double.Parse(m.Groups[2].Value)
                + (m.Groups[3].Success ? double.Parse(m.Groups[3].Value) / 60.0 : 0);
            double lon = double.Parse(m.Groups[5].Value)
                + (m.Groups[6].Success ? double.Parse(m.Groups[6].Value) / 60.0 : 0);
            if (m.Groups[1].Value == "南") lat = -lat;
            if (m.Groups[4].Value == "西") lon = -lon;
            return (lat, lon);
        }
        // 形式二: 28.25N 122.5E
        var d = DecimalRe().Match(text);
        if (d.Success)
        {
            double lat = double.Parse(d.Groups[1].Value) * (d.Groups[2].Value is "S" or "南" ? -1 : 1);
            double lon = double.Parse(d.Groups[3].Value) * (d.Groups[4].Value is "W" or "西" ? -1 : 1);
            return (lat, lon);
        }
        return null;
    }

    private static (double fromDeg, double knots) ParseWind(string text)
    {
        // 西北风6级 / 西北风风力6级
        var m = WindBeaufortRe().Match(text);
        if (m.Success)
        {
            double deg = Compass.First(c => c.Name == m.Groups[1].Value).Deg;
            int bf = Math.Clamp(int.Parse(m.Groups[2].Value), 0, 12);
            return (deg, BeaufortKnots[bf]);
        }
        // 风向315度风速20节
        var d = WindKnotsRe().Match(text);
        if (d.Success)
            return (double.Parse(d.Groups[1].Value), double.Parse(d.Groups[2].Value));
        return (0, 0); // 无风
    }

    private static (double setDeg, double knots) ParseCurrent(string text)
    {
        // 流向120度流速1.5节
        var m = CurrentDegRe().Match(text);
        if (m.Success)
            return (double.Parse(m.Groups[1].Value), double.Parse(m.Groups[2].Value));
        // 东南流1.5节
        var c = CurrentCompassRe().Match(text);
        if (c.Success)
        {
            double deg = Compass.First(x => x.Name == c.Groups[1].Value).Deg;
            return (deg, double.Parse(c.Groups[2].Value));
        }
        return (0, 0);
    }

    private static bool ContainsAny(string text, params string[] keys) =>
        keys.Any(k => text.Contains(k, StringComparison.Ordinal));

    private static string TargetName(string t) => t switch
    {
        "LifeRaft" => "救生筏",
        "SmallFishingBoat" => "小型渔船",
        _ => "落水人员",
    };

    private static ModelTurn Text(string s) => new(null, null, s);

    private const string Help = """
        口述示例:
          建事件: “14时30分, 北纬28度15分东经122度30分, 一名落水人员, 西北风6级, 流向120度流速1.5节”
          目击:   “15时20分在北纬28度12分东经122度31分发现疑似目标, 可信度0.6”
          方案:   “海巡01扫海宽度0.5海里速度18节, 渔政02扫海宽度0.3海里速度12节, 制定搜寻方案”
        命令: 状态 / 帮助 / 退出
        """;

    [GeneratedRegex(@"(\d{1,2})\s*[时:：点]\s*(\d{1,2})?\s*分?")]
    private static partial Regex TimeRe();

    [GeneratedRegex(@"([北南])纬?\s*(\d+(?:\.\d+)?)\s*度\s*(?:(\d+(?:\.\d+)?)\s*分)?.*?([东西])经?\s*(\d+(?:\.\d+)?)\s*度\s*(?:(\d+(?:\.\d+)?)\s*分)?")]
    private static partial Regex DmsRe();

    [GeneratedRegex(@"(\d+(?:\.\d+)?)\s*°?\s*([NS南北])\s*[,，]?\s*(\d+(?:\.\d+)?)\s*°?\s*([EW东西])")]
    private static partial Regex DecimalRe();

    [GeneratedRegex(@"(东北|东南|西南|西北|北|东|南|西)风(?:风力)?\s*(\d{1,2})\s*级")]
    private static partial Regex WindBeaufortRe();

    [GeneratedRegex(@"风向\s*(\d+(?:\.\d+)?)\s*度\s*风速\s*(\d+(?:\.\d+)?)\s*节")]
    private static partial Regex WindKnotsRe();

    [GeneratedRegex(@"流向\s*(\d+(?:\.\d+)?)\s*度\s*流速\s*(\d+(?:\.\d+)?)\s*节")]
    private static partial Regex CurrentDegRe();

    [GeneratedRegex(@"(东北|东南|西南|西北|北|东|南|西)流\s*(\d+(?:\.\d+)?)\s*节")]
    private static partial Regex CurrentCompassRe();

    [GeneratedRegex(@"可信度\s*(\d(?:\.\d+)?)")]
    private static partial Regex ReliabilityRe();

    [GeneratedRegex(@"([\p{L}\p{N}]+?)\s*扫海宽度\s*(\d+(?:\.\d+)?)\s*海里?\s*速度\s*(\d+(?:\.\d+)?)\s*节")]
    private static partial Regex UnitRe();
}
