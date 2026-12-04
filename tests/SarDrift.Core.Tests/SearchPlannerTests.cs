using SarDrift.Core.Geo;
using SarDrift.Core.Planning;
using Xunit;

namespace SarDrift.Core.Tests;

public class SearchPlannerTests
{
    private static readonly GeoPoint Datum = new(28.0, 122.0);
    private static readonly SearchUnit Boat = new("海巡01", SweepWidthNm: 0.5, SpeedKnots: 18);

    [Fact]
    public void SmallRadius_SelectsSectorSearch()
    {
        var plan = SearchPlanner.Plan(new(Datum, 1.5, [Boat]));
        Assert.Equal(SearchPatternType.SectorSearch, plan.Pattern);
        Assert.Equal(10, plan.Waypoints.Count); // 起点 + 9 段
    }

    [Fact]
    public void LargeRadius_SelectsExpandingSquare()
    {
        var plan = SearchPlanner.Plan(new(Datum, 5.0, [Boat]));
        Assert.Equal(SearchPatternType.ExpandingSquare, plan.Pattern);
    }

    [Fact]
    public void ExplicitPatternOverridesAuto()
    {
        var plan = SearchPlanner.Plan(new(Datum, 5.0, [Boat], Pattern: SearchPatternType.SectorSearch));
        Assert.Equal(SearchPatternType.SectorSearch, plan.Pattern);
    }

    [Fact]
    public void SectorSearch_ReturnsToDatumEveryThreeLegs()
    {
        var plan = SearchPlanner.Plan(new(Datum, 2.0, [Boat], Pattern: SearchPatternType.SectorSearch));
        // 第 3、6、9 段结束应回到基准点(等边三角形闭合, 容差 0.001 海里 ≈ 2 米)
        foreach (var idx in new[] { 3, 6, 9 })
            Assert.True(plan.Waypoints[idx].DistanceTo(Datum) < 1e-3,
                $"第{idx}段末应回到基准点, 实际偏差 {plan.Waypoints[idx].DistanceTo(Datum)}");
    }

    [Fact]
    public void ExpandingSquare_LegLengthsFollowSequence()
    {
        double s = 0.5;
        var plan = SearchPlanner.Plan(new(Datum, 2.0, [Boat], CoverageFactor: 1.0,
            Pattern: SearchPatternType.ExpandingSquare));
        // 段长应为 S, S, 2S, 2S, 3S, 3S…
        for (int i = 1; i <= 6; i++)
        {
            double len = plan.Waypoints[i - 1].DistanceTo(plan.Waypoints[i]);
            Assert.Equal(s * ((i + 1) / 2), len, 3);
        }
    }

    [Fact]
    public void TrackSpacingEqualsCoverageTimesSweepWidth()
    {
        var plan = SearchPlanner.Plan(new(Datum, 3.0, [Boat], CoverageFactor: 0.9));
        Assert.Equal(0.45, plan.TrackSpacingNm, 3);
    }

    [Fact]
    public void NarrowestSweepWidthGovernsSpacing()
    {
        var wide = new SearchUnit("巡逻机", 2.0, 120);
        var plan = SearchPlanner.Plan(new(Datum, 3.0, [Boat, wide]));
        Assert.Equal(0.5, plan.TrackSpacingNm, 3);
    }

    [Fact]
    public void MoreUnitsReduceEstimatedTime()
    {
        var one = SearchPlanner.Plan(new(Datum, 4.0, [Boat]));
        var two = SearchPlanner.Plan(new(Datum, 4.0, [Boat, new SearchUnit("渔政02", 0.5, 18)]));
        Assert.True(two.EstimatedHours < one.EstimatedHours);
        Assert.Equal(one.TotalTrackNm, two.TotalTrackNm, 3);
    }

    [Fact]
    public void NoUnits_Throws()
    {
        Assert.Throws<ArgumentException>(() => SearchPlanner.Plan(new(Datum, 2.0, [])));
    }
}
