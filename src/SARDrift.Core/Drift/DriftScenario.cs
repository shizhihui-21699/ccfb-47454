namespace SARDrift.Core.Drift;

using SARDrift.Core.Geo;

/// <summary>
/// 漂移推算模型参数（全部可在本地标定/覆盖，默认值面向离线演示与教学）。
/// </summary>
public sealed record DriftModelOptions
{
    /// <summary>积分时间步长（秒），默认 10 分钟。</summary>
    public double StepSeconds { get; init; } = 600.0;

    /// <summary>
    /// 风生流系数：风生流速度 = 系数 × 风速。
    /// 经典 Ekman/表层流经验值约为风速的 1.5%–3%，默认 2.5%。
    /// </summary>
    public double WindDrivenCurrentFactor { get; init; } = 0.025;

    /// <summary>风生流系数不确定度（1σ，绝对量）。</summary>
    public double WindDrivenCurrentFactorStd { get; init; } = 0.008;

    /// <summary>
    /// 风生流相对风“去向”的偏转角（度）。北半球表层流约向右偏 45°，
    /// 中国海区位于北半球，默认 +45°（顺时针/向右）。
    /// </summary>
    public double EkmanDeflectionDeg { get; init; } = 45.0;

    /// <summary>风生流偏转角不确定度（1σ，度）。</summary>
    public double EkmanDeflectionStdDeg { get; init; } = 15.0;

    /// <summary>
    /// 水平湍流扩散系数 K（m²/s）。随机游走弥散方差 = 2K·t。
    /// 搜救尺度常用 1–20 m²/s，默认 8。
    /// </summary>
    public double DiffusionCoefficientM2PerS { get; init; } = 8.0;

    /// <summary>搜索区置信度（默认 95%，对应二维卡方阈值 5.991）。</summary>
    public double Confidence { get; init; } = 0.95;

    /// <summary>最后已知位置（或最新修正基点）的默认定位 1σ 误差（米）。</summary>
    public double DefaultPositionSigmaM { get; init; } = 800.0;

    /// <summary>口述落水时间的默认 1σ 误差（分钟）。</summary>
    public double DefaultIncidentTimeSigmaMin { get; init; } = 15.0;

    /// <summary>目击报告马氏距离门限（二维 χ²，99% 分位 9.21），超过则判为可疑/离群。</summary>
    public double OutlierChiSquareThreshold { get; init; } = 9.21;

    /// <summary>速度/位置计算的数值容差。</summary>
    public double MinSpeedMps { get; init; } = 1e-6;

    /// <summary>置信度 → 二维卡方阈值（自由度 2 的卡方分布等价于指数分布）。</summary>
    public double ChiSquareThreshold() => -2.0 * Math.Log(1.0 - Confidence);
}

/// <summary>
/// 一次漂移推算的输入情景。锚点 = 推算起点：
/// 首次为“最后已知位置 + 落水时间”；目击融合后可更新为“目击位置 + 目击时间”
/// （并携带更新后的初始协方差）。
/// </summary>
public sealed record DriftScenario
{
    public required TargetKind Target { get; init; }

    /// <summary>锚点位置（最后已知位置或最新修正基点）。</summary>
    public required GeoPoint AnchorPosition { get; init; }

    /// <summary>锚点时刻（落水时间或最新目击时刻）。</summary>
    public required DateTimeOffset AnchorTime { get; init; }

    /// <summary>推算截止时刻（通常为当前时刻/计划时刻）。</summary>
    public required DateTimeOffset EvaluationTime { get; init; }

    public required WindObservation Wind { get; init; }

    public required ICurrentProvider Current { get; init; }

    public DriftModelOptions Options { get; init; } = new();

    /// <summary>锚点位置 1σ 误差（米，各向同性）；与 <see cref="InitialCovarianceEnu"/> 二选一。</summary>
    public double? AnchorPositionSigmaM { get; init; }

    /// <summary>
    /// 锚点位置初始协方差（局部 ENU，2×2，米²）。目击 Kalman 更新后可传入
    /// 各向异性协方差；为 null 时使用 <see cref="AnchorPositionSigmaM"/>（或模型默认值）。
    /// </summary>
    public double[,]? InitialCovarianceEnu { get; init; }

    /// <summary>
    /// 锚点时刻本身的不确定度（1σ，分钟）。对首次推算即“口述落水时间误差”；
    /// 目击锚点时间通常精确，可传 0。
    /// </summary>
    public double? AnchorTimeSigmaMin { get; init; }

    /// <summary>原始落水时间（用于报告总漂移时长；默认等于锚点时刻）。</summary>
    public DateTimeOffset? IncidentTime { get; init; }

    public string? CaseId { get; init; }

    /// <summary>推算总时长（秒），不为负。</summary>
    public double DurationSeconds =>
        Math.Max(0, (EvaluationTime - AnchorTime).TotalSeconds);
}
