namespace SARDrift.Core.Drift;

/// <summary>
/// 遇险目标类型。海上搜救漂移推算中，三类目标的风致漂移特性差异显著，
/// 必须分别取值，不能用同一系数。
/// </summary>
public enum TargetKind
{
    /// <summary>落水人员（PIW, Person In Water）：迎风面积小，风致漂移系数低。</summary>
    PersonInWater,

    /// <summary>救生筏（Life Raft）：篷顶迎风面积大，风致漂移明显，常配海锚。</summary>
    LifeRaft,

    /// <summary>小型渔船（Small Fishing Boat）：上层建筑/船体迎风面大，系数最高且偏转角明显。</summary>
    SmallFishingBoat,
}

/// <summary>
/// 一类遇险目标的漂移参数剖面（经验默认值，可由中心本地标定数据覆盖）。
/// </summary>
/// <param name="Kind">目标类型。</param>
/// <param name="DisplayName">中文名称。</param>
/// <param name="LeewayFactor">
/// 风致漂移系数（leeway factor，无量纲）：风致漂移速度 = 系数 × 10m 高度风速。
/// 典型量级：落水人员 1%–3%，救生筏 2%–5%，小渔船 3%–7%（IAMSAR/USCG 漂移资料）。
/// </param>
/// <param name="LeewayAngleDeg">
/// 名义偏转角（度）：风“去向”方位与目标实际漂移方位之差，顺时针为正（北半球视角）。
/// 三类目标因外形/吃水/海锚不同而取值不同。
/// </param>
/// <param name="LeewayAngleStdDeg">偏转角不确定度（1σ，度），驱动横向误差增长。</param>
/// <param name="LeewayFactorStd">风致漂移系数的 1σ 不确定度（绝对量）。</param>
/// <param name="TypicalTargetSigmaM">该类目标在“最后已知位置”口述/报告中的典型定位误差（米）。</param>
/// <param name="Notes">参数说明与标定提示。</param>
public sealed record TargetProfile(
    TargetKind Kind,
    string DisplayName,
    double LeewayFactor,
    double LeewayAngleDeg,
    double LeewayAngleStdDeg,
    double LeewayFactorStd,
    double TypicalTargetSigmaM,
    string Notes)
{
    /// <summary>按给定风速（m/s）计算名义风致漂移速度（m/s）。</summary>
    public double LeewaySpeed(double windSpeedMps) => LeewayFactor * windSpeedMps;

    /// <summary>风致漂移的名义方位角（度，相对风的“去向”）。</summary>
    public double LeewayBearing(double windDirectionToDeg) =>
        Geo.GeoMath.NormalizeBearing(windDirectionToDeg + LeewayAngleDeg);
}

/// <summary>
/// 目标类型参数表。默认值综合 IAMSAR《国际航空和海上搜寻救助手册》、
/// USCG 漂移模型（Leeway）与国内海上搜救漂移推算常用经验值，
/// 仅用于离线助手的开箱演示；值班中心应替换为本辖区标定参数
/// （可通过 <see cref="Override"/> 注入自定义剖面）。
/// </summary>
public sealed class TargetProfileTable
{
    private readonly Dictionary<TargetKind, TargetProfile> _profiles;

    public TargetProfileTable(IEnumerable<TargetProfile>? profiles = null)
    {
        _profiles = new Dictionary<TargetKind, TargetProfile>();
        foreach (var p in Defaults) _profiles[p.Kind] = p;
        if (profiles is not null)
            foreach (var p in profiles) _profiles[p.Kind] = p;
    }

    /// <summary>三类目标的内置默认剖面。</summary>
    public static IReadOnlyList<TargetProfile> Defaults { get; } = new[]
    {
        new TargetProfile(
            TargetKind.PersonInWater,
            "落水人员",
            LeewayFactor: 0.020,
            LeewayAngleDeg: 6.0,
            LeewayAngleStdDeg: 22.0,
            LeewayFactorStd: 0.006,
            TypicalTargetSigmaM: 600,
            Notes: "身着救生衣的落水者迎风面积小；姿态（仰漂/抱膝）与着装影响大，偏转角离散度高。"),
        new TargetProfile(
            TargetKind.LifeRaft,
            "救生筏",
            LeewayFactor: 0.030,
            LeewayAngleDeg: 18.0,
            LeewayAngleStdDeg: 14.0,
            LeewayFactorStd: 0.008,
            TypicalTargetSigmaM: 800,
            Notes: "带篷气胀式救生筏风压差显著；投放海锚后系数可降至 1%–1.5%，应按是否带海锚分档标定。"),
        new TargetProfile(
            TargetKind.SmallFishingBoat,
            "小渔船",
            LeewayFactor: 0.045,
            LeewayAngleDeg: -12.0,
            LeewayAngleStdDeg: 18.0,
            LeewayFactorStd: 0.012,
            TypicalTargetSigmaM: 1000,
            Notes: "小型渔船上层建筑、桅杆、网具迎风面大，且船体/龙骨产生明显横漂偏角；空载与载货差异大。"),
    };

    public TargetProfile Get(TargetKind kind) =>
        _profiles.TryGetValue(kind, out var p)
            ? p
            : throw new KeyNotFoundException($"未配置目标类型剖面：{kind}");

    public IReadOnlyCollection<TargetProfile> All => _profiles.Values;

    /// <summary>
    /// 从中文口述文本识别目标类型。按关键词特异性优先匹配
    /// （“救生筏”先于“筏”，“小渔船/渔船”先于泛化的“船”）。
    /// </summary>
    public static TargetKind? DetectKind(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var t = text;

        // 救生筏 / 气胀筏 / 救生艇（筏类）
        if (t.Contains("救生筏", StringComparison.Ordinal) ||
            t.Contains("气胀筏", StringComparison.Ordinal) ||
            t.Contains("救生浮", StringComparison.Ordinal) ||
            (t.Contains("筏", StringComparison.Ordinal) &&
             !t.Contains("筏子", StringComparison.Ordinal)))
            return TargetKind.LifeRaft;

        // 小渔船 / 渔船 / 捕鱼船 / 小艇（船舶类）
        if (t.Contains("渔船", StringComparison.Ordinal) ||
            t.Contains("捕鱼", StringComparison.Ordinal) ||
            t.Contains("小渔船", StringComparison.Ordinal) ||
            t.Contains("渔排", StringComparison.Ordinal) ||
            t.Contains("小艇", StringComparison.Ordinal) ||
            t.Contains("小船", StringComparison.Ordinal) ||
            (t.Contains("船", StringComparison.Ordinal) &&
             !t.Contains("舰船", StringComparison.Ordinal) &&
             !t.Contains("海巡", StringComparison.Ordinal) &&
             !t.Contains("军舰", StringComparison.Ordinal) &&
             !t.Contains("商船", StringComparison.Ordinal) &&
             !t.Contains("货船", StringComparison.Ordinal) &&
             !t.Contains("油轮", StringComparison.Ordinal)))
            return TargetKind.SmallFishingBoat;

        // 落水人员 / 落水者 / 船员 / 游客 / 人
        if (t.Contains("落水人员", StringComparison.Ordinal) ||
            t.Contains("落水者", StringComparison.Ordinal) ||
            t.Contains("落水", StringComparison.Ordinal) ||
            t.Contains("人员", StringComparison.Ordinal) ||
            t.Contains("船员", StringComparison.Ordinal) ||
            t.Contains("游客", StringComparison.Ordinal) ||
            t.Contains("有人", StringComparison.Ordinal) ||
            t.Contains("人在", StringComparison.Ordinal) ||
            t.Contains("失踪人", StringComparison.Ordinal))
            return TargetKind.PersonInWater;

        return null;
    }

    /// <summary>把任意字符串（中文名称/枚举名）解析为目标类型。</summary>
    public static TargetKind? ParseKind(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        if (Enum.TryParse<TargetKind>(value, ignoreCase: true, out var k)) return k;
        return DetectKind(value);
    }
}
