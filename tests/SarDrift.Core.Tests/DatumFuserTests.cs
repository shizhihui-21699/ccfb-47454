using SarDrift.Core.Domain;
using SarDrift.Core.Fusion;
using SarDrift.Core.Geo;
using Xunit;

namespace SarDrift.Core.Tests;

public class DatumFuserTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 5, 10, 0, 0, TimeSpan.FromHours(8));
    private static readonly WindInput Wind = new(315, 24);      // 西北风6级
    private static readonly CurrentInput Current = new(120, 1.0);
    private static readonly GeoPoint DeadReckoning = new(28.0, 122.0);

    [Fact]
    public void SingleSightingNearDatum_PullsDatumTowardIt()
    {
        var sighting = new SightingReport(new GeoPoint(28.02, 122.01), T0, Reliability: 0.9);
        var fused = DatumFuser.Fuse(
            [sighting], T0.AddHours(1), DistressTargetType.PersonInWater,
            Wind, Current, DeadReckoning, deadReckoningErrorNm: 1.0);

        // 融合点应位于航迹推算点与目击正推点之间
        Assert.True(fused.Datum.DistanceTo(DeadReckoning) > 0.01, "应相对航迹推算产生修正");
        Assert.True(fused.CorrectionFromDeadReckoning.Magnitude > 0.01);
    }

    [Fact]
    public void ReliableSightingOutweighsUnreliable()
    {
        var good = new SightingReport(new GeoPoint(28.05, 122.0), T0, Reliability: 0.95, PositionErrorNm: 0.1);
        var poor = new SightingReport(new GeoPoint(27.90, 122.0), T0, Reliability: 0.2, PositionErrorNm: 1.0);
        var fused = DatumFuser.Fuse(
            [good, poor], T0, DistressTargetType.PersonInWater,
            Wind, Current, new GeoPoint(27.975, 122.0), deadReckoningErrorNm: 5.0);

        // 融合点应明显更靠近高可信目击(28.05)而非低可信目击(27.90)
        Assert.True(fused.Datum.LatDeg > 28.0);
        var wg = fused.Contributions.First(c => c.Report.Reliability > 0.9).Weight;
        var wp = fused.Contributions.First(c => c.Report.Reliability < 0.3).Weight;
        Assert.True(wg > wp * 10);
    }

    [Fact]
    public void OlderSightingGetsLargerProjectedError()
    {
        var recent = new SightingReport(new GeoPoint(28.0, 122.0), T0, Reliability: 0.8);
        var stale = new SightingReport(new GeoPoint(28.0, 122.0), T0.AddHours(-6), Reliability: 0.8);
        var fused = DatumFuser.Fuse(
            [recent, stale], T0, DistressTargetType.LifeRaft,
            Wind, Current, DeadReckoning, deadReckoningErrorNm: 1.0);

        var eRecent = fused.Contributions.First(c => c.Report.Time == T0).ProjectedErrorNm;
        var eStale = fused.Contributions.First(c => c.Report.Time != T0).ProjectedErrorNm;
        Assert.True(eStale > eRecent);
    }

    [Fact]
    public void NoSightings_Throws()
    {
        Assert.Throws<ArgumentException>(() => DatumFuser.Fuse(
            [], T0, DistressTargetType.PersonInWater, Wind, Current, DeadReckoning, 1.0));
    }
}
