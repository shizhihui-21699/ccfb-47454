namespace SarDrift.Core.Domain;

/// <summary>遇险目标类型。不同类型的风致漂移系数与偏转角差异显著, 是漂移推算的关键输入。</summary>
public enum DistressTargetType
{
    /// <summary>落水人员(水中直立/漂浮)。</summary>
    PersonInWater,
    /// <summary>救生筏(无海锚/有篷)。</summary>
    LifeRaft,
    /// <summary>小型渔船(空载或失去动力)。</summary>
    SmallFishingBoat,
}

/// <summary>
/// 风致漂移(Leeway)特性: 漂移速度(节) = Coefficient × 风速(节) + OffsetKnots,
/// 偏转角 DivergenceDeg 为相对正下风方向向左/右的最大偏转。
/// 数值参考 IAMSAR 手册风致漂移表, 可按本海区实测数据修订。
/// </summary>
public sealed record LeewayProfile(
    string DisplayName,
    double Coefficient,
    double OffsetKnots,
    double DivergenceDeg);

public static class LeewayTable
{
    private static readonly Dictionary<DistressTargetType, LeewayProfile> Profiles = new()
    {
        // 落水人员: 大部分身体没于水中, 受风面小, 系数低, 偏转中等
        [DistressTargetType.PersonInWater] = new("落水人员", 0.011, 0.07, 30.0),
        // 救生筏: 受风面大, 系数高, 偏转中等
        [DistressTargetType.LifeRaft] = new("救生筏", 0.037, 0.10, 28.0),
        // 小型渔船: 干舷高但水线下阻力也大, 偏转角大(深吃水/浅吃水差异)
        [DistressTargetType.SmallFishingBoat] = new("小型渔船", 0.033, 0.04, 45.0),
    };

    public static LeewayProfile For(DistressTargetType type) => Profiles[type];
}

/// <summary>风: 来向(度, 自北顺时针)与风速(节)。</summary>
public readonly record struct WindInput(double FromDeg, double SpeedKnots)
{
    /// <summary>正下风去向(度)。</summary>
    public double DownwindDeg => (FromDeg + 180.0) % 360.0;
}

/// <summary>海流: 流向(度)与流速(节)。</summary>
public readonly record struct CurrentInput(double SetDeg, double DriftKnots);

/// <summary>推算可调参数(均有默认值, 对应 IAMSAR 推荐量级)。</summary>
public sealed record DriftOptions
{
    /// <summary>风生流流速占风速比例(典型 1%–3%)。</summary>
    public double WindCurrentFraction { get; init; } = 0.015;

    /// <summary>风生流相对正下风方向的偏转角(北半球向右, 南半球取负)。</summary>
    public double WindCurrentDeflectionDeg { get; init; } = 20.0;

    /// <summary>漂移距离误差率: 推算误差随漂移时长按比例累积(典型 0.1–0.3)。</summary>
    public double DriftErrorFraction { get; init; } = 0.15;

    /// <summary>搜索半径安全系数。</summary>
    public double SafetyFactor { get; init; } = 1.0;

    public static DriftOptions Default { get; } = new();
}
