namespace SARDrift.Core.Drift;

using SARDrift.Core.Geo;

/// <summary>
/// 漂移推算引擎：按固定时间步长积分
/// <c>总速度 = 海流 + 风生流(Ekman) + 目标风致漂移(Leeway)</c>，
/// 并在每个时刻用 <see cref="UncertaintyModel"/> 计算随时间扩大的位置协方差，
/// 最终输出轨迹、95% 置信搜索椭圆与多边形搜索区。
/// </summary>
public sealed class DriftEngine
{
    private readonly TargetProfileTable _profiles;

    public DriftEngine(TargetProfileTable? profiles = null) =>
        _profiles = profiles ?? new TargetProfileTable();

    public TargetProfileTable Profiles => _profiles;

    /// <summary>执行一次漂移推算。</summary>
    public DriftResult Calculate(DriftScenario scenario)
    {
        var profile = _profiles.Get(scenario.Target);
        var opt = scenario.Options;
        var dt = Math.Max(1.0, opt.StepSeconds);
        var totalDuration = scenario.DurationSeconds;

        var track = new List<DriftTrackPoint>();
        var budgets = BuildBudgets(scenario, profile);

        var position = scenario.AnchorPosition;
        var elapsed = 0.0;
        var trackLength = 0.0;

        // 平均速度累加（用于时间误差定向）
        double sumE = 0, sumN = 0;
        var stepCount = 0;

        // 记录锚点 t=0
        var (v0E, v0N, lw0, wc0, oc0) = ResolveVelocities(scenario, profile, position, scenario.AnchorTime);
        var meanHint = (East: v0E, North: v0N);
        var cov0 = UncertaintyModel.ComputeCovariance(0, scenario, profile, meanHint, budgets);
        track.Add(MakePoint(scenario, profile, scenario.AnchorTime, position, 0,
            (v0E, v0N), lw0, wc0, oc0, cov0, opt));

        // 积分；最后一步若不足一个步长则裁剪到截止时刻
        while (elapsed < totalDuration - 1e-6)
        {
            var h = Math.Min(dt, totalDuration - elapsed);
            var nowTime = scenario.AnchorTime.AddSeconds(elapsed + h);

            var (vE, vN, lw, wc, oc) = ResolveVelocities(scenario, profile, position, nowTime);

            var dE = vE * h;
            var dN = vN * h;
            var next = GeoMath.OffsetEnu(position, dE, dN);
            trackLength += Math.Sqrt(dE * dE + dN * dN);

            elapsed += h;
            position = next;
            sumE += vE * h;
            sumN += vN * h;
            stepCount++;

            var cov = UncertaintyModel.ComputeCovariance(elapsed, scenario, profile,
                (sumE / elapsed, sumN / elapsed), budgets);
            track.Add(MakePoint(scenario, profile,
                scenario.AnchorTime.AddSeconds(elapsed), position, elapsed / 3600.0,
                (vE, vN), lw, wc, oc, cov, opt));
        }

        var meanVelocity = stepCount > 0
            ? (East: sumE / totalDuration, North: sumN / totalDuration)
            : (East: 0.0, North: 0.0);

        var endpoint = position;
        var finalCov = track[^1].Covariance;
        var ellipse = UncertaintyModel.BuildEllipse(endpoint, finalCov, opt.Confidence);
        var polygon = ellipse.ToPolygon(72);

        return new DriftResult
        {
            Scenario = scenario,
            Profile = profile,
            Track = track,
            Endpoint = endpoint,
            SearchEllipse = ellipse,
            SearchPolygon = polygon,
            MeanVelocityEnu = meanVelocity,
            TrackLengthM = trackLength,
        };
    }

    /// <summary>解析某时刻/位置的三个速度分量与合成速度（ENU，m/s）。</summary>
    private static (double TotalE, double TotalN,
        (double East, double North) Leeway,
        (double East, double North) WindCurrent,
        (double East, double North) OceanCurrent)
        ResolveVelocities(DriftScenario s, TargetProfile p, GeoPoint at, DateTimeOffset time)
    {
        var opt = s.Options;
        var wind = s.Wind;

        // 1) 目标风致漂移：系数 × 风速，方位 = 风去向 + 目标偏转角
        var leewaySpeed = p.LeewaySpeed(wind.SpeedMps);
        var leewayBearing = p.LeewayBearing(wind.DirectionToDeg);
        var leeway = GeoMath.BearingToEnu(leewayBearing, leewaySpeed);

        // 2) 风生流：系数 × 风速，方位 = 风去向 + Ekman 偏转（北半球向右）
        var wcSpeed = opt.WindDrivenCurrentFactor * wind.SpeedMps;
        var wcBearing = GeoMath.NormalizeBearing(wind.DirectionToDeg + opt.EkmanDeflectionDeg);
        var windCurrent = GeoMath.BearingToEnu(wcBearing, wcSpeed);

        // 3) 海流（场可随位置/时间变化）
        var cur = s.Current.Get(at, time) ?? new CurrentObservation(0, 0);
        var ocean = cur.ToVector();

        return (leeway.East + windCurrent.East + ocean.East,
                leeway.North + windCurrent.North + ocean.North,
                leeway, windCurrent, ocean);
    }

    private static List<VelocityComponentBudget> BuildBudgets(DriftScenario s, TargetProfile p)
    {
        var opt = s.Options;
        var w = s.Wind;
        var cur = s.Current.Get(s.AnchorPosition, s.AnchorTime) ?? new CurrentObservation(0, 0);
        return new List<VelocityComponentBudget>
        {
            new("风致漂移", p.LeewayBearing(w.DirectionToDeg), p.LeewaySpeed(w.SpeedMps),
                Math.Sqrt(
                    (p.LeewayFactorStd * w.SpeedMps) * (p.LeewayFactorStd * w.SpeedMps) +
                    (p.LeewayFactor * w.SpeedStdMps) * (p.LeewayFactor * w.SpeedStdMps)),
                p.LeewayAngleStdDeg + w.DirectionStdDeg),
            new("风生流", GeoMath.NormalizeBearing(w.DirectionToDeg + opt.EkmanDeflectionDeg),
                opt.WindDrivenCurrentFactor * w.SpeedMps,
                Math.Sqrt(
                    (opt.WindDrivenCurrentFactorStd * w.SpeedMps) * (opt.WindDrivenCurrentFactorStd * w.SpeedMps) +
                    (opt.WindDrivenCurrentFactor * w.SpeedStdMps) * (opt.WindDrivenCurrentFactor * w.SpeedStdMps)),
                opt.EkmanDeflectionStdDeg + w.DirectionStdDeg),
            new("海流", cur.DirectionTowardDeg, cur.SpeedMps, cur.SpeedStdMps, cur.DirectionStdDeg),
        };
    }

    private static DriftTrackPoint MakePoint(
        DriftScenario s, TargetProfile p, DateTimeOffset time, GeoPoint pos, double elapsedHours,
        (double East, double North) total,
        (double East, double North) lw, (double East, double North) wc, (double East, double North) oc,
        Covariance2D cov, DriftModelOptions opt)
    {
        var (lambdaMajor, _, _) = cov.Eigen();
        var chi2 = opt.ChiSquareThreshold();
        return new DriftTrackPoint
        {
            Time = time,
            Position = pos,
            ElapsedHours = elapsedHours,
            TotalVelocity = total,
            LeewayVelocity = lw,
            WindCurrentVelocity = wc,
            OceanCurrentVelocity = oc,
            Covariance = cov,
            SigmaMajorM = Math.Sqrt(Math.Max(0, lambdaMajor)),
            EllipseMajorM = Math.Sqrt(chi2 * Math.Max(0, lambdaMajor)),
        };
    }
}
