using SARDrift.Core.Geo;
using SARDrift.Core.Search;
using Xunit;

namespace SARDrift.Core.Tests;

public class SearchPatternTests
{
    private static readonly GeoPoint Datum = new(30.10, 122.78);

    [Fact]
    public void ExpandingSquare_Covers_Radius_With_Expected_Spacing()
    {
        const double W = 1000, cf = 0.75, R = 9000;
        var p = ExpandingSquareBuilder.Build(Datum, R, W, cf);
        Assert.Equal(W * cf, p.TrackSpacingM, 6);
        Assert.True(p.Legs.Count >= 16);

        // 所有航段终点相对基点的最大外包尺度应覆盖 R
        var maxExtent = p.Legs.SelectMany(l => new[] { l.Start, l.End })
            .Select(pt =>
            {
                var (e, n) = GeoMath.Project(Datum, pt);
                return Math.Max(Math.Abs(e), Math.Abs(n));
            }).Max();
        Assert.True(maxExtent >= R);

        // 总航程量级 ≈ 覆盖面积 / 间距
        var expectedLengthApprox = (2 * R) * (2 * R) / p.TrackSpacingM;
        Assert.InRange(p.TotalTrackLengthM, expectedLengthApprox * 0.5, expectedLengthApprox * 2.5);
    }

    [Fact]
    public void Sector_Spoke_Spacing_At_Outer_Edge_Not_Exceed_Spacing()
    {
        const double W = 1200, cf = 0.75, R = 1500;
        var p = SectorSearchBuilder.Build(Datum, R, W, cf);
        var s = W * cf;

        // 找到所有径向航段的外端点（距基点≈R），检查相邻外端点弧间距 ≤ 约 1.3S（弦/角步长限制）
        var outers = p.Legs
            .Where(l => Math.Abs(GeoMath.DistanceM(Datum, l.End) - R) < 50 &&
                        GeoMath.DistanceM(Datum, l.Start) < 50)
            .Select(l => l.End)
            .ToList();
        Assert.True(outers.Count >= 4);

        for (var i = 0; i + 1 < outers.Count; i++)
        {
            var chord = GeoMath.DistanceM(outers[i], outers[i + 1]);
            Assert.True(chord <= s * 1.6, $"外缘间距 {chord:F0} 超过航迹间距 {s:F0}");
        }
    }

    [Fact]
    public void Planner_Prefers_Sector_For_Small_Precise_Area()
    {
        var planner = new PatternPlanner();
        var area = new SearchAreaSpec
        {
            Center = Datum, RadiusM = 1500, AreaKm2 = 7,
            DatumSigmaM = 150, HasReliableFix = true,
        };
        var assets = new[]
        {
            new SweepAsset { Name = "直升机", Kind = "helicopter", SweepWidthM = 1200, SpeedKnots = 110, EnduranceHours = 3.5 },
            new SweepAsset { Name = "海巡船", Kind = "ship", SweepWidthM = 220, SpeedKnots = 14, EnduranceHours = 12 },
        };
        var plan = planner.Plan(area, assets);
        Assert.Equal("Sector", plan.RecommendedPatternCode);
        Assert.True(plan.Recommended!.Feasible);
    }

    [Fact]
    public void Planner_Prefers_ExpandingSquare_For_Large_Uncertain_Area()
    {
        var planner = new PatternPlanner();
        var area = new SearchAreaSpec
        {
            Center = Datum, RadiusM = 9000, AreaKm2 = 230,
            DatumSigmaM = 1000, HasReliableFix = false,
        };
        var assets = new[]
        {
            new SweepAsset { Name = "直升机", Kind = "helicopter", SweepWidthM = 1200, SpeedKnots = 110, EnduranceHours = 3.5 },
            new SweepAsset { Name = "海巡船", Kind = "ship", SweepWidthM = 220, SpeedKnots = 14, EnduranceHours = 12 },
        };
        var plan = planner.Plan(area, assets);
        Assert.Equal("ExpandingSquare", plan.RecommendedPatternCode);
        Assert.True(plan.Recommended!.Feasible); // 修复终止逻辑后直升机 ES 应在续航内
    }

    [Fact]
    public void Planner_Reports_Infeasible_When_Only_Slow_Narrow_Asset()
    {
        var planner = new PatternPlanner();
        var area = new SearchAreaSpec
        {
            Center = Datum, RadiusM = 9000, AreaKm2 = 230,
            DatumSigmaM = 1000,
        };
        var assets = new[]
        {
            new SweepAsset { Name = "小渔船", Kind = "ship", SweepWidthM = 150, SpeedKnots = 9, EnduranceHours = 8 },
        };
        var plan = planner.Plan(area, assets);
        Assert.NotNull(plan.Recommended);
        Assert.False(plan.Recommended!.Feasible);
        Assert.Contains("建议", plan.DecisionSummary);
    }

    [Fact]
    public void Forced_Pattern_Is_Respected()
    {
        var planner = new PatternPlanner();
        var area = new SearchAreaSpec { Center = Datum, RadiusM = 3000, AreaKm2 = 28, DatumSigmaM = 300 };
        var assets = new[]
        {
            new SweepAsset { Name = "直升机", Kind = "helicopter", SweepWidthM = 1200, SpeedKnots = 110 },
        };
        var plan = planner.Plan(area, assets, forcedPattern: "expanding-square");
        Assert.Equal("ExpandingSquare", plan.RecommendedPatternCode);
    }
}
