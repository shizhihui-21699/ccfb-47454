using SarDrift.Core.Domain;
using SarDrift.Core.Geo;

namespace SarDrift.Core.Fusion;

/// <summary>一条目击报告。</summary>
public sealed record SightingReport(
    GeoPoint Position,
    DateTimeOffset Time,
    /// <summary>可信度 0–1(报信来源可靠性, 值班员评估)。</summary>
    double Reliability = 0.7,
    /// <summary>目击定位误差(海里)。</summary>
    double PositionErrorNm = 0.3,
    string Source = "");

/// <summary>单条目击对融合结果的贡献。</summary>
public sealed record SightingContribution(
    SightingReport Report,
    GeoPoint ProjectedPosition,
    double ProjectedErrorNm,
    double Weight);

/// <summary>融合后的基准点。</summary>
public sealed record FusedDatum(
    GeoPoint Datum,
    double ErrorNm,
    /// <summary>相对纯航迹推算基准点的修正量(海里向量)。</summary>
    Vec2 CorrectionFromDeadReckoning,
    IReadOnlyList<SightingContribution> Contributions);

/// <summary>
/// 目击报告融合器: 将每条目击按同一漂移模型正推到统一时刻,
/// 以 可信度/误差² 加权求形心, 得到修正后的基准点。
/// 目击越旧, 正推时长越长, 误差越大, 权重自然衰减——实现"陆续收到的报告与推算结果合并修正"。
/// </summary>
public static class DatumFuser
{
    public static FusedDatum Fuse(
        IReadOnlyList<SightingReport> sightings,
        DateTimeOffset atTime,
        DistressTargetType target,
        WindInput wind,
        CurrentInput current,
        GeoPoint deadReckoningDatum,
        double deadReckoningErrorNm,
        DriftOptions? options = null)
    {
        if (sightings.Count == 0)
            throw new ArgumentException("至少需要一条目击报告", nameof(sightings));

        var opt = options ?? DriftOptions.Default;
        var profile = LeewayTable.For(target);
        var origin = sightings[0].Position;

        // 与 DriftCalculator 相同的动力模型(取正下风均值方向, 融合时不放大偏转)
        var windCurrent = Vec2.FromHeading(
            wind.DownwindDeg + opt.WindCurrentDeflectionDeg,
            wind.SpeedKnots * opt.WindCurrentFraction);
        var seaCurrent = Vec2.FromHeading(current.SetDeg, current.DriftKnots);
        double leewaySpeed = profile.Coefficient * wind.SpeedKnots + profile.OffsetKnots;
        var leeway = Vec2.FromHeading(wind.DownwindDeg, leewaySpeed);
        var totalVel = seaCurrent + windCurrent + leeway;

        var contributions = new List<SightingContribution>();
        double sumW = 0, sumDeadW = 0;
        var weighted = Vec2.Zero;

        foreach (var s in sightings)
        {
            double hours = (atTime - s.Time).TotalHours;
            var drift = totalVel * Math.Max(hours, 0);
            var projected = s.Position.Offset(drift);
            // 正推带来的误差增长与漂移推算一致
            double err = Math.Sqrt(
                s.PositionErrorNm * s.PositionErrorNm
                + Math.Pow(opt.DriftErrorFraction * drift.Magnitude, 2));
            double w = s.Reliability / Math.Max(err * err, 1e-4);

            weighted += projected.ToLocal(origin) * w;
            sumW += w;
            contributions.Add(new SightingContribution(s, projected, err, w));
        }

        // 纯航迹推算结果也作为一路"软证据"并入, 防止单条不可靠目击带偏基准点
        double deadW = 1.0 / Math.Max(deadReckoningErrorNm * deadReckoningErrorNm, 1e-4);
        weighted += deadReckoningDatum.ToLocal(origin) * deadW;
        sumDeadW = deadW;

        var fused = origin.Offset(weighted / (sumW + sumDeadW));
        double fusedErr = Math.Sqrt(1.0 / (sumW + sumDeadW));
        var correction = fused.ToLocal(deadReckoningDatum);

        return new FusedDatum(fused, fusedErr, correction, contributions);
    }
}
