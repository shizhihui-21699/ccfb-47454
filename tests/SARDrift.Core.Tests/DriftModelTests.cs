using SARDrift.Core.Drift;
using SARDrift.Core.Geo;
using Xunit;

namespace SARDrift.Core.Tests;

public class DriftModelTests
{
    private static DriftScenario ScenarioFor(TargetKind kind, double hours = 4, WindObservation? wind = null) =>
        new()
        {
            CaseId = "T",
            Target = kind,
            AnchorPosition = new GeoPoint(30.208333, 122.755556),
            AnchorTime = new DateTimeOffset(2026, 12, 4, 6, 0, 0, TimeSpan.FromHours(8)),
            IncidentTime = new DateTimeOffset(2026, 12, 4, 6, 0, 0, TimeSpan.FromHours(8)),
            EvaluationTime = new DateTimeOffset(2026, 12, 4, 6 + (int)hours, (int)((hours % 1) * 60), 0, TimeSpan.FromHours(8)),
            Wind = wind ?? new WindObservation(0, 10.0),
            Current = new ConstantCurrentProvider(new CurrentObservation(135, 0.4)),
            Options = new DriftModelOptions { StepSeconds = 600 },
            AnchorPositionSigmaM = 1000,
            AnchorTimeSigmaMin = 15,
        };

    [Fact]
    public void Three_Targets_Have_Distinct_Profiles()
    {
        var table = new TargetProfileTable();
        var piw = table.Get(TargetKind.PersonInWater);
        var raft = table.Get(TargetKind.LifeRaft);
        var boat = table.Get(TargetKind.SmallFishingBoat);

        Assert.True(boat.LeewayFactor > raft.LeewayFactor && raft.LeewayFactor > piw.LeewayFactor);
        Assert.NotEqual(piw.LeewayAngleDeg, raft.LeewayAngleDeg);
        Assert.NotEqual(raft.LeewayAngleDeg, boat.LeewayAngleDeg);
    }

    [Theory]
    [InlineData("一艘救生筏在海上", TargetKind.LifeRaft)]
    [InlineData("有落水人员需要救助", TargetKind.PersonInWater)]
    [InlineData("闽连渔6688小渔船失联", TargetKind.SmallFishingBoat)]
    public void DetectKind_From_Chinese_Text(string text, TargetKind expected)
    {
        Assert.Equal(expected, TargetProfileTable.DetectKind(text));
    }

    [Fact]
    public void DetectKind_Returns_Null_For_Unrelated_Text()
    {
        Assert.Null(TargetProfileTable.DetectKind("直升机B-7312待命，海巡船在码头"));
    }

    [Fact]
    public void Drift_Vector_Sums_Leeway_WindCurrent_And_Ocean()
    {
        var engine = new DriftEngine();
        var result = engine.Calculate(ScenarioFor(TargetKind.SmallFishingBoat, 1));

        // 北风（来向0）→ 风去向180；渔船偏转角 -12 → 风致漂移方位 168
        var boat = new TargetProfileTable().Get(TargetKind.SmallFishingBoat);
        var expectedLeewayBearing = boat.LeewayBearing(180);
        Assert.Equal(168, expectedLeewayBearing, 6);

        // 1 小时后轨迹长度应接近合成速率 × 3600s
        Assert.InRange(result.TrackLengthM, result.MeanSpeedMps * 3600 * 0.8, result.MeanSpeedMps * 3600 * 1.2);
        // 总体向南（北风+东南海流的合成结果北分量为负）
        Assert.True(result.Endpoint.Latitude < ScenarioFor(TargetKind.SmallFishingBoat).AnchorPosition.Latitude);
    }

    [Fact]
    public void Uncertainty_Grows_With_Duration()
    {
        var engine = new DriftEngine();
        var short_ = engine.Calculate(ScenarioFor(TargetKind.LifeRaft, 0.5));
        var long_ = engine.Calculate(ScenarioFor(TargetKind.LifeRaft, 6));

        Assert.True(long_.SearchEllipse.SemiMajorM > short_.SearchEllipse.SemiMajorM * 2);
        Assert.True(long_.SearchAreaKm2 > short_.SearchAreaKm2 * 4);

        // 轨迹点的 95% 长半轴单调不减（允许数值误差）
        for (var i = 1; i < long_.Track.Count; i++)
            Assert.True(long_.Track[i].EllipseMajorM >= long_.Track[i - 1].EllipseMajorM * 0.98);
    }

    [Fact]
    public void Search_Polygon_Is_Valid_And_Closed()
    {
        var result = new DriftEngine().Calculate(ScenarioFor(TargetKind.PersonInWater, 3));
        var poly = result.SearchPolygon;
        Assert.Equal(72, poly.Count);
        Assert.True(GeoMath.PolygonAreaM2(poly) > 0);
        Assert.True(result.SearchEllipse.AreaKm2 > 1);
    }

    [Fact]
    public void Larger_Wind_Produces_Faster_Leeway_And_Wider_Area()
    {
        var engine = new DriftEngine();
        var calm = engine.Calculate(ScenarioFor(TargetKind.LifeRaft, 3, new WindObservation(0, 4)));
        var storm = engine.Calculate(ScenarioFor(TargetKind.LifeRaft, 3, new WindObservation(0, 16)));
        Assert.True(storm.MeanSpeedMps > calm.MeanSpeedMps);
        Assert.True(storm.SearchEllipse.SemiMajorM > calm.SearchEllipse.SemiMajorM);
    }
}
