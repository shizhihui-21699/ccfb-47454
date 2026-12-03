using SARDrift.Core.Drift;
using SARDrift.Core.Fusion;
using SARDrift.Core.Geo;
using Xunit;

namespace SARDrift.Core.Tests;

public class FusionTests
{
    private static (DriftResult Result, DateTimeOffset Incident, DateTimeOffset Now, GeoPoint Lkp) BuildCase()
    {
        var incident = new DateTimeOffset(2026, 12, 4, 6, 0, 0, TimeSpan.FromHours(8));
        var now = new DateTimeOffset(2026, 12, 4, 10, 0, 0, TimeSpan.FromHours(8));
        var lkp = new GeoPoint(30.208333, 122.755556);
        var scenario = new DriftScenario
        {
            CaseId = "F",
            Target = TargetKind.SmallFishingBoat,
            AnchorPosition = lkp,
            AnchorTime = incident,
            IncidentTime = incident,
            EvaluationTime = now,
            Wind = new WindObservation(10, 10.5),
            Current = new ConstantCurrentProvider(new CurrentObservation(132, 0.45)),
            AnchorPositionSigmaM = 1000,
            AnchorTimeSigmaMin = 15,
        };
        var result = new DriftEngine().Calculate(scenario);
        return (result, incident, now, lkp);
    }

    [Fact]
    public void Nearby_Sighting_Is_Accepted_And_Shrinks_Area()
    {
        var (result, _, now, _) = BuildCase();
        var sightTime = new DateTimeOffset(2026, 12, 4, 8, 40, 0, TimeSpan.FromHours(8));
        var pred = result.PredictionAt(sightTime).Position;
        var reportPos = GeoMath.OffsetEnu(pred, 200, -150);

        var fusion = new SightingFusion();
        var report = new SightingReport
        {
            Id = "S1", Time = sightTime, Position = reportPos,
            Quality = SightingQuality.ConfirmedVisual,
        };
        var fr = fusion.Fuse(result, report, now);

        Assert.Equal(FusionStatus.Accepted, fr.Status);
        Assert.True(fr.MahalanobisSquared < 9.21);
        Assert.NotNull(fr.Recomputed);
        // 融合后重新推算到 10:00，不确定区应明显小于原始 4h 区域
        Assert.True(fr.Recomputed!.SearchEllipse.SemiMajorM < result.SearchEllipse.SemiMajorM * 0.6);
        Assert.True(fr.CorrectedSigmaMajorM < 2000);
    }

    [Fact]
    public void Far_Away_Sighting_Is_Rejected_As_Outlier()
    {
        var (result, _, now, _) = BuildCase();
        var sightTime = new DateTimeOffset(2026, 12, 4, 8, 40, 0, TimeSpan.FromHours(8));
        // 偏离预测 30km 的报告
        var far = GeoMath.Offset(result.PredictionAt(sightTime).Position, 120, 30_000);
        var report = new SightingReport
        {
            Id = "S2", Time = sightTime, Position = far,
            Quality = SightingQuality.Visual,
        };
        var fr = new SightingFusion().Fuse(result, report, now);
        Assert.Equal(FusionStatus.RejectedOutlier, fr.Status);
        Assert.Null(fr.Recomputed);
        Assert.True(fr.MahalanobisSquared > 9.21);
    }

    [Fact]
    public void Precise_Report_Gives_Tighter_Correction()
    {
        var (result, _, now, _) = BuildCase();
        var sightTime = new DateTimeOffset(2026, 12, 4, 9, 20, 0, TimeSpan.FromHours(8));
        var pred = result.PredictionAt(sightTime).Position;
        var pos = GeoMath.OffsetEnu(pred, 100, 80);

        var rough = new SightingFusion().Fuse(result,
            new SightingReport { Id = "R", Time = sightTime, Position = pos, Quality = SightingQuality.Visual }, now);
        var precise = new SightingFusion().Fuse(result,
            new SightingReport { Id = "P", Time = sightTime, Position = pos, Quality = SightingQuality.Precise }, now);

        Assert.Equal(FusionStatus.Accepted, rough.Status);
        Assert.Equal(FusionStatus.Accepted, precise.Status);
        Assert.True(precise.CorrectedSigmaMajorM < rough.CorrectedSigmaMajorM);
        Assert.True(precise.Recomputed!.SearchEllipse.SemiMajorM <= rough.Recomputed!.SearchEllipse.SemiMajorM);
    }

    [Fact]
    public void Report_Outside_Window_Is_Not_Fused()
    {
        var (result, _, now, _) = BuildCase();
        var old = new DateTimeOffset(2026, 12, 4, 5, 0, 0, TimeSpan.FromHours(8));
        var fr = new SightingFusion().Fuse(result,
            new SightingReport { Id = "O", Time = old, Position = result.Scenario.AnchorPosition }, now);
        Assert.Equal(FusionStatus.OutsideWindow, fr.Status);
    }
}
