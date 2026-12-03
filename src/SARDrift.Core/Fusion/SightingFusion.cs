namespace SARDrift.Core.Fusion;

using SARDrift.Core.Drift;
using SARDrift.Core.Geo;

/// <summary>目击报告的观测质量分级（决定定位噪声 R）。</summary>
public enum SightingQuality
{
    /// <summary>其他船舶目视、报告要素不全（默认，σ≈800m）。</summary>
    Visual,
    /// <summary>商船/渔船清晰目视并确认目标类型（σ≈400m）。</summary>
    ConfirmedVisual,
    /// <summary>直升机/专业搜救单元目视确认（σ≈200m）。</summary>
    AirVisual,
    /// <summary>雷达/光电探测（σ≈150m）。</summary>
    Radar,
    /// <summary>AIS/卫星定位/自有 GPS 回传（σ≈50m）。</summary>
    Precise,
    /// <summary>远距离/疑似目击（σ≈1500m，低权重）。</summary>
    DistantSuspect,
}

/// <summary>一份陆续到达的目击报告。</summary>
public sealed record SightingReport
{
    public required string Id { get; init; }
    public required DateTimeOffset Time { get; init; }
    public required GeoPoint Position { get; init; }
    public SightingQuality Quality { get; init; } = SightingQuality.Visual;

    /// <summary>观测定位 1σ 误差（米）；为 null 时按质量分级取默认值。</summary>
    public double? PositionSigmaM { get; init; }

    /// <summary>报告来源（如“浙普渔运xxxx”“救助直升机B-7312”）。</summary>
    public string? Source { get; init; }

    /// <summary>自由文本备注。</summary>
    public string? Note { get; init; }

    /// <summary>是否报告目标仍在漂移/正在移动（影响是否当作瞬时位置）。</summary>
    public bool IsMovingTarget { get; init; }

    public double EffectiveSigmaM =>
        PositionSigmaM ?? Quality switch
        {
            SightingQuality.Precise => 50,
            SightingQuality.Radar => 150,
            SightingQuality.AirVisual => 200,
            SightingQuality.ConfirmedVisual => 400,
            SightingQuality.Visual => 800,
            SightingQuality.DistantSuspect => 1500,
            _ => 800,
        };

    public string QualityLabel => Quality switch
    {
        SightingQuality.Precise => "精确定位(AIS/GPS)",
        SightingQuality.Radar => "雷达/光电",
        SightingQuality.AirVisual => "空目视确认",
        SightingQuality.ConfirmedVisual => "船舶清晰目视",
        SightingQuality.Visual => "一般目视",
        SightingQuality.DistantSuspect => "远距离疑似",
        _ => "未知",
    };
}

public enum FusionStatus
{
    /// <summary>通过门限，已融合并以目击点为新锚点重新推算。</summary>
    Accepted,
    /// <summary>未通过马氏距离门限，判为离群/可疑报告，未纳入修正。</summary>
    RejectedOutlier,
    /// <summary>报告时间不在当前推算区间内（早于锚点或晚于截止时刻）。</summary>
    OutsideWindow,
}

/// <summary>单次目击融合结果。</summary>
public sealed record FusionResult
{
    public required SightingReport Report { get; init; }
    public required FusionStatus Status { get; init; }
    public required double MahalanobisSquared { get; init; }
    public required double GateThreshold { get; init; }
    /// <summary>推算模型在目击时刻的预测位置。</summary>
    public GeoPoint PredictedPosition { get; init; }
    /// <summary>Kalman 修正后的目击时刻位置（接受时）。</summary>
    public GeoPoint CorrectedPosition { get; init; }
    /// <summary>修正后位置协方差长轴 1σ（米）。</summary>
    public double CorrectedSigmaMajorM { get; init; }
    /// <summary>融合后以目击点为锚点重新推算的结果（接受时非空）。</summary>
    public DriftResult? Recomputed { get; init; }
    public required string Message { get; init; }
}

/// <summary>
/// 目击报告与漂移推算的合并修正。
/// 方法：在目击时刻取漂移先验分布（位置+协方差），以目击观测为量测做
/// 二维 Kalman 更新（含马氏距离离群拒绝、按质量决定量测噪声 R），
/// 再把修正后的位置与协方差作为新锚点，用 <see cref="DriftEngine"/>
/// 向当前时刻重新积分 —— 形成“推算 → 目击修正 → 再推算”的闭环。
/// </summary>
public sealed class SightingFusion
{
    private readonly DriftEngine _engine;

    public SightingFusion(DriftEngine? engine = null) => _engine = engine ?? new DriftEngine();

    /// <summary>
    /// 将一份目击报告融合进当前推算结果。
    /// </summary>
    /// <param name="current">基于当前锚点推算到 <c>EvaluationTime</c> 的结果。</param>
    /// <param name="report">目击报告。</param>
    /// <param name="evaluationTime">当前计划时刻（重新推算的截止时刻）。</param>
    public FusionResult Fuse(DriftResult current, SightingReport report, DateTimeOffset evaluationTime)
    {
        var opt = current.Scenario.Options;
        var gate = opt.OutlierChiSquareThreshold;

        if (report.Time < current.Scenario.AnchorTime - TimeSpan.FromSeconds(1) ||
            report.Time > evaluationTime + TimeSpan.FromSeconds(1))
        {
            return new FusionResult
            {
                Report = report,
                Status = FusionStatus.OutsideWindow,
                MahalanobisSquared = double.NaN,
                GateThreshold = gate,
                PredictedPosition = current.Endpoint,
                Message = $"目击时刻 {report.Time:HH:mm} 不在推算窗口 " +
                          $"[{current.Scenario.AnchorTime:HH:mm}, {evaluationTime:HH:mm}] 内，暂不融合。",
            };
        }

        // 1) 目击时刻的先验预测
        var (predPos, priorCov) = current.PredictionAt(report.Time);

        // 局部 ENU 平面（以预测点为原点，米）
        var (zE, zN) = GeoMath.Project(predPos, report.Position);
        var (xE, xN) = (0.0, 0.0); // 先验均值在投影原点
        var c = priorCov.ToMatrix();

        // 2) 量测噪声 R = σobs² I
        var sigmaObs = report.EffectiveSigmaM;
        var r = sigmaObs * sigmaObs;

        // 新息 y = z - x
        var yE = zE - xE;
        var yN = zN - xN;

        // S = C + R I
        var s00 = c[0, 0] + r;
        var s01 = c[0, 1];
        var s11 = c[1, 1] + r;
        var detS = s00 * s11 - s01 * s01;
        if (Math.Abs(detS) < 1e-9) detS = 1e-9;

        // 马氏距离 d² = yᵀ S⁻¹ y
        var inv00 = s11 / detS;
        var inv01 = -s01 / detS;
        var inv11 = s00 / detS;
        var d2 = yE * (inv00 * yE + inv01 * yN) + yN * (inv01 * yE + inv11 * yN);

        var predAtReport = predPos;

        // 3) 离群门限
        if (d2 > gate || !double.IsFinite(d2))
        {
            var distM = GeoMath.DistanceM(predPos, report.Position);
            return new FusionResult
            {
                Report = report,
                Status = FusionStatus.RejectedOutlier,
                MahalanobisSquared = d2,
                GateThreshold = gate,
                PredictedPosition = predAtReport,
                CorrectedPosition = report.Position,
                Message = $"目击与推算偏差 {distM:F0} m（马氏 d²={d2:F2} > 门限 {gate:F2}），" +
                          $"判定为可疑/离群报告，已挂起待核，未修正搜索区。",
            };
        }

        // 4) Kalman 增益 K = C S⁻¹
        var k00 = c[0, 0] * inv00 + c[0, 1] * inv01;
        var k01 = c[0, 0] * inv01 + c[0, 1] * inv11;
        var k10 = c[1, 0] * inv00 + c[1, 1] * inv01;
        var k11 = c[1, 0] * inv01 + c[1, 1] * inv11;

        // 后验均值（ENU，相对 predPos）
        var uE = xE + k00 * yE + k01 * yN;
        var uN = xN + k10 * yE + k11 * yN;
        var correctedPos = GeoMath.Unproject(predPos, uE, uN);

        // Joseph 形式后验协方差 P = (I-K)C(I-K)ᵀ + K R Kᵀ，保证对称半正定
        var iMinusK = new[,] { { 1 - k00, -k01 }, { -k10, 1 - k11 } };
        var p = Multiply(Multiply(iMinusK, c), Transpose(iMinusK));
        var kR = new[,] { { k00, k01 }, { k10, k11 } };
        var krkT = Multiply(Multiply(kR, new[,] { { r, 0 }, { 0, r } }), Transpose(kR));
        for (var i = 0; i < 2; i++)
            for (var j = 0; j < 2; j++)
                p[i, j] += krkT[i, j];

        var postCov = new Covariance2D(p[0, 0], p[0, 1], p[1, 1]);
        var (lambdaMajor, _, _) = postCov.Eigen();
        var sigmaMajor = Math.Sqrt(Math.Max(0, lambdaMajor));

        // 5) 以修正点为新锚点，向 evaluationTime 重新推算
        var newScenario = current.Scenario with
        {
            AnchorPosition = correctedPos,
            AnchorTime = report.Time,
            EvaluationTime = evaluationTime,
            InitialCovarianceEnu = p,
            AnchorTimeSigmaMin = 0.0, // 目击时刻已知
            IncidentTime = current.Scenario.IncidentTime ?? current.Scenario.AnchorTime,
            CaseId = current.Scenario.CaseId,
        };
        var recomputed = _engine.Calculate(newScenario);

        var offsetM = GeoMath.DistanceM(predAtReport, correctedPos);
        return new FusionResult
        {
            Report = report,
            Status = FusionStatus.Accepted,
            MahalanobisSquared = d2,
            GateThreshold = gate,
            PredictedPosition = predAtReport,
            CorrectedPosition = correctedPos,
            CorrectedSigmaMajorM = sigmaMajor,
            Recomputed = recomputed,
            Message = $"目击融合成功（{report.QualityLabel}，σ≈{sigmaObs:F0}m）：" +
                      $"推算预测与报告偏差 {GeoMath.DistanceM(predAtReport, report.Position):F0}m，" +
                      $"Kalman 修正量 {offsetM:F0}m（d²={d2:F2}）；" +
                      $"以 {report.Time:HH:mm} 目击点为新基点重新推算，" +
                      $"新搜索区 95% 长半轴 {recomputed.SearchEllipse.SemiMajorM:F0}m、" +
                      $"面积 {recomputed.SearchAreaKm2:F1} km²。",
        };
    }

    private static double[,] Multiply(double[,] a, double[,] b)
    {
        var r = new double[2, 2];
        for (var i = 0; i < 2; i++)
            for (var j = 0; j < 2; j++)
                for (var k = 0; k < 2; k++)
                    r[i, j] += a[i, k] * b[k, j];
        return r;
    }

    private static double[,] Transpose(double[,] m) =>
        new[,] { { m[0, 0], m[1, 0] }, { m[0, 1], m[1, 1] } };
}
