using SarDrift.Core.Domain;
using SarDrift.Core.Geo;

namespace SarDrift.Core.Drift;

/// <summary>一次漂移推算的输入。</summary>
public sealed record DriftRequest(
    GeoPoint LastKnownPosition,
    DateTimeOffset LastKnownTime,
    DateTimeOffset TargetTime,
    DistressTargetType Target,
    WindInput Wind,
    CurrentInput Current,
    /// <summary>最后已知位置的定位误差(海里)。</summary>
    double PositionErrorNm = 0.5,
    /// <summary>落水时间的不确定性(小时)。</summary>
    double TimeErrorHours = 0.25,
    DriftOptions? Options = null);

/// <summary>单条漂移分支(偏转角取左/右极限)的推算结果。</summary>
public sealed record DriftSolution(
    string Branch,
    GeoPoint Datum,
    Vec2 DriftVectorNm,
    double DriftDistanceNm,
    double TotalErrorNm);

/// <summary>完整推算结果: 两条偏转分支、合成基准点与搜索半径。</summary>
public sealed record DriftResult(
    double DurationHours,
    Vec2 LeewayVelocityKnots,
    Vec2 WindCurrentKnots,
    Vec2 SeaCurrentKnots,
    DriftSolution LeftBranch,
    DriftSolution RightBranch,
    GeoPoint DatumCenter,
    double SearchRadiusNm)
{
    /// <summary>总漂移速度(海流+风生流+风致漂移), 节。</summary>
    public Vec2 TotalDriftVelocityKnots => SeaCurrentKnots + WindCurrentKnots + LeewayVelocityKnots;
}

/// <summary>
/// 漂移推算器: 叠加海流、风生流与风致漂移, 并按漂移时长扩大位置/时间误差。
/// 方法学对应 IAMSAR 手册第二卷: 基准点(datum)由左右偏转两条漂移线界定,
/// 总或然误差 E = sqrt(初始定位误差² + (漂移距离×误差率)² + (漂移速度×时间误差)²)。
/// </summary>
public static class DriftCalculator
{
    public static DriftResult Compute(DriftRequest req)
    {
        var opt = req.Options ?? DriftOptions.Default;
        double hours = (req.TargetTime - req.LastKnownTime).TotalHours;
        if (hours < 0)
            throw new ArgumentException("推算目标时刻早于落水时刻", nameof(req));

        var profile = LeewayTable.For(req.Target);

        // 风生流: 风速的一定比例, 相对正下风方向偏转(北半球向右)
        var windCurrent = Vec2.FromHeading(
            req.Wind.DownwindDeg + opt.WindCurrentDeflectionDeg,
            req.Wind.SpeedKnots * opt.WindCurrentFraction);

        var seaCurrent = Vec2.FromHeading(req.Current.SetDeg, req.Current.DriftKnots);

        // 风致漂移: 速度沿正下风方向, 偏转角取 ±Divergence 两条极限分支
        double leewaySpeed = profile.Coefficient * req.Wind.SpeedKnots + profile.OffsetKnots;

        DriftSolution Branch(string name, double divergenceSign)
        {
            var leeway = Vec2.FromHeading(req.Wind.DownwindDeg + divergenceSign * profile.DivergenceDeg, leewaySpeed);
            var totalVel = seaCurrent + windCurrent + leeway;
            var driftVec = totalVel * hours;
            double distance = driftVec.Magnitude;
            var datum = req.LastKnownPosition.Offset(driftVec);

            // 误差随漂移时长扩大: 初始定位误差、漂移距离比例误差、落水时间误差折算的距离
            double e = Math.Sqrt(
                req.PositionErrorNm * req.PositionErrorNm
                + Math.Pow(opt.DriftErrorFraction * distance, 2)
                + Math.Pow(totalVel.Magnitude * req.TimeErrorHours, 2));
            return new DriftSolution(name, datum, driftVec, distance, e);
        }

        var left = Branch("左偏", -1);
        var right = Branch("右偏", +1);

        // 基准中心: 两分支基准点中点; 搜索半径须覆盖分支分离量与总或然误差
        var centerLocal = (left.Datum.ToLocal(req.LastKnownPosition) + right.Datum.ToLocal(req.LastKnownPosition)) / 2.0;
        var center = req.LastKnownPosition.Offset(centerLocal);
        double separation = left.Datum.DistanceTo(right.Datum);
        double radius = (Math.Max(left.TotalErrorNm, right.TotalErrorNm) + separation / 2.0) * opt.SafetyFactor;

        // 代表性风致漂移速度(取正下风方向)供展示
        var leewayMean = Vec2.FromHeading(req.Wind.DownwindDeg, leewaySpeed);

        return new DriftResult(hours, leewayMean, windCurrent, seaCurrent, left, right, center, radius);
    }
}
