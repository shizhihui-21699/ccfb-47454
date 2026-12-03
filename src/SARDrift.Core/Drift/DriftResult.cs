namespace SARDrift.Core.Drift;

using SARDrift.Core.Geo;

/// <summary>轨迹上的一个积分时刻点。</summary>
public sealed record DriftTrackPoint
{
    public required DateTimeOffset Time { get; init; }
    public required GeoPoint Position { get; init; }
    /// <summary>自锚点起经过的小时数。</summary>
    public required double ElapsedHours { get; init; }

    /// <summary>该步合成总漂移速度（m/s，ENU 分量）。</summary>
    public required (double East, double North) TotalVelocity { get; init; }
    /// <summary>风致漂移分量（m/s，ENU）。</summary>
    public required (double East, double North) LeewayVelocity { get; init; }
    /// <summary>风生流分量（m/s，ENU）。</summary>
    public required (double East, double North) WindCurrentVelocity { get; init; }
    /// <summary>海流分量（m/s，ENU）。</summary>
    public required (double East, double North) OceanCurrentVelocity { get; init; }

    /// <summary>该时刻位置协方差的长轴 1σ（米）。</summary>
    public required double SigmaMajorM { get; init; }
    /// <summary>该时刻置信椭圆长半轴（米，95% 默认）。</summary>
    public required double EllipseMajorM { get; init; }
    /// <summary>该时刻协方差（供融合/Kalman 使用）。</summary>
    public required Covariance2D Covariance { get; init; }
}

/// <summary>一次完整漂移推算的结果。</summary>
public sealed class DriftResult
{
    public required DriftScenario Scenario { get; init; }
    public required TargetProfile Profile { get; init; }
    public required IReadOnlyList<DriftTrackPoint> Track { get; init; }
    public required GeoPoint Endpoint { get; init; }
    public required ConfidenceEllipse SearchEllipse { get; init; }
    public required IReadOnlyList<GeoPoint> SearchPolygon { get; init; }

    /// <summary>合成平均漂移速度（m/s，ENU）。</summary>
    public required (double East, double North) MeanVelocityEnu { get; init; }

    /// <summary>平均漂移速率（m/s）。</summary>
    public double MeanSpeedMps =>
        Math.Sqrt(MeanVelocityEnu.East * MeanVelocityEnu.East +
                  MeanVelocityEnu.North * MeanVelocityEnu.North);

    /// <summary>轨迹总长度（米，逐段求和）。</summary>
    public required double TrackLengthM { get; init; }

    /// <summary>搜索区面积（平方公里，置信椭圆面积）。</summary>
    public double SearchAreaKm2 => SearchEllipse.AreaKm2;

    /// <summary>建议搜索半径（米，取置信椭圆长半轴，保守圆域）。</summary>
    public double RecommendedRadiusM => SearchEllipse.SemiMajorM;

    /// <summary>
    /// 取任意时刻（锚点→截止之间）的预测位置与协方差：
    /// 位置在相邻轨迹点间线性插值，协方差按该时刻重新计算。
    /// 供目击报告 Kalman 融合使用。
    /// </summary>
    public (GeoPoint Position, Covariance2D Covariance) PredictionAt(DateTimeOffset time)
    {
        var tSec = (time - Scenario.AnchorTime).TotalSeconds;
        var step = Scenario.Options.StepSeconds;
        var n = Track.Count;
        if (n == 0) return (Scenario.AnchorPosition, Covariance2D.Isotropic(Scenario.Options.DefaultPositionSigmaM));

        if (tSec <= 0)
            return (Track[0].Position, Track[0].Covariance);
        if (tSec >= Scenario.DurationSeconds)
            return (Endpoint, Track[^1].Covariance);

        // 找包围 t 的两个点（Track 含锚点 t=0 与每个步长点，末点为截止时刻）
        var idx = Math.Min(n - 2, (int)Math.Floor(tSec / step));
        var p0 = Track[Math.Clamp(idx, 0, n - 1)];
        var p1 = Track[Math.Clamp(idx + 1, 0, n - 1)];
        var t0 = (p0.Time - Scenario.AnchorTime).TotalSeconds;
        var t1 = (p1.Time - Scenario.AnchorTime).TotalSeconds;
        var frac = t1 > t0 ? (tSec - t0) / (t1 - t0) : 0;

        var (e0, n0) = GeoMath.Project(Scenario.AnchorPosition, p0.Position);
        var (e1, n1) = GeoMath.Project(Scenario.AnchorPosition, p1.Position);
        var pos = GeoMath.Unproject(Scenario.AnchorPosition,
            e0 + (e1 - e0) * frac, n0 + (n1 - n0) * frac);

        var cov = UncertaintyModel.ComputeCovariance(
            tSec, Scenario, Profile, MeanVelocityEnu, ComponentBudgets());
        return (pos, cov);
    }

    /// <summary>构造三个速度分量的不确定度预算（引擎与融合共用）。</summary>
    public IReadOnlyList<VelocityComponentBudget> ComponentBudgets()
    {
        var opt = Scenario.Options;
        var w = Scenario.Wind;
        var cur = Scenario.Current.Get(Scenario.AnchorPosition, Scenario.AnchorTime)
                  ?? new CurrentObservation(0, 0);

        var leewaySpeed = Profile.LeewaySpeed(w.SpeedMps);
        var wcSpeed = opt.WindDrivenCurrentFactor * w.SpeedMps;

        return new List<VelocityComponentBudget>
        {
            new("风致漂移", Profile.LeewayBearing(w.DirectionToDeg), leewaySpeed,
                Math.Sqrt(
                    (Profile.LeewayFactorStd * w.SpeedMps) * (Profile.LeewayFactorStd * w.SpeedMps) +
                    (Profile.LeewayFactor * w.SpeedStdMps) * (Profile.LeewayFactor * w.SpeedStdMps)),
                Profile.LeewayAngleStdDeg + w.DirectionStdDeg),
            new("风生流", GeoMath.NormalizeBearing(w.DirectionToDeg + opt.EkmanDeflectionDeg), wcSpeed,
                Math.Sqrt(
                    (opt.WindDrivenCurrentFactorStd * w.SpeedMps) * (opt.WindDrivenCurrentFactorStd * w.SpeedMps) +
                    (opt.WindDrivenCurrentFactor * w.SpeedStdMps) * (opt.WindDrivenCurrentFactor * w.SpeedStdMps)),
                opt.EkmanDeflectionStdDeg + w.DirectionStdDeg),
            new("海流", cur.DirectionTowardDeg, cur.SpeedMps, cur.SpeedStdMps, cur.DirectionStdDeg),
        };
    }
}
