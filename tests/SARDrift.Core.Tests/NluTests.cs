using SARDrift.Core.Agent;
using SARDrift.Core.Drift;
using SARDrift.Core.Fusion;
using Xunit;

namespace SARDrift.Core.Tests;

public class NluTests
{
    private static readonly DateTimeOffset Now =
        new(2026, 12, 4, 10, 0, 0, TimeSpan.FromHours(8));

    private const string Brief =
        "一艘闽连渔字号小渔船在舟山外海遇险，船上3人，落水（遇险）时间是12月4日早上6点05分，" +
        "最后已知位置是北纬30度12分30.00秒 东经122度45分20.00秒。现在是上午10点整，" +
        "现场气象：风向10度（北偏东），风速约10.5米每秒；海流流向132度，流速0.45米每秒。";

    [Fact]
    public void Extracts_Full_Brief()
    {
        var nlu = ChineseNlu.Extract(Brief, Now);
        Assert.Equal("drift", nlu.Intent);
        Assert.Equal(TargetKind.SmallFishingBoat, nlu.Target);
        Assert.Equal(new DateTimeOffset(2026, 12, 4, 6, 5, 0, TimeSpan.FromHours(8)), nlu.IncidentTime);
        Assert.NotNull(nlu.Position);
        Assert.Equal(30.208333, nlu.Position!.Value.Latitude, 5);
        Assert.Equal(122.755556, nlu.Position.Value.Longitude, 5);
        Assert.NotNull(nlu.Wind);
        Assert.Equal(10, nlu.Wind!.DirectionFromDeg, 6);
        Assert.Equal(10.5, nlu.Wind.SpeedMps, 3);
        Assert.NotNull(nlu.Current);
        Assert.Equal(132, nlu.Current!.DirectionTowardDeg, 6);
        Assert.Equal(0.45, nlu.Current.SpeedMps, 3);
    }

    [Fact]
    public void Extracts_Assets_With_Sweep_Width_And_Endurance()
    {
        var text = "可用船机力量：海巡1201轮，扫海宽度220米，航速14节，续航12小时；" +
                   "救助直升机B-7312，扫海宽度1200米，航速110节，续航3.5小时；" +
                   "附近渔船闽连渔6688，扫海宽度150米，航速9节，8小时续航。请安排。";
        var nlu = ChineseNlu.Extract(text, Now);
        Assert.Equal("assets", nlu.Intent);
        Assert.Equal(3, nlu.Assets.Count);

        var ship = nlu.Assets[0];
        Assert.Contains("海巡1201", ship.Name);
        Assert.Equal("ship", ship.Kind);
        Assert.Equal(220, ship.SweepWidthM);
        Assert.Equal(14, ship.SpeedKnots);
        Assert.Equal(12, ship.EnduranceHours);

        var heli = nlu.Assets[1];
        Assert.Contains("直升机", heli.Name);
        Assert.Equal("helicopter", heli.Kind);
        Assert.Equal(1200, heli.SweepWidthM);
        Assert.Equal(110, heli.SpeedKnots);
        Assert.Equal(3.5, heli.EnduranceHours);

        var boat = nlu.Assets[2];
        Assert.Equal(150, boat.SweepWidthM);
        Assert.Equal(8, boat.EnduranceHours); // “8小时续航”数量在前
    }

    [Fact]
    public void Extracts_Sighting_With_Quality_And_Sigma()
    {
        var text = "又有报告：09时20分，救助直升机B-7312在北纬30度06分22秒、东经122度47分13秒确认发现救生筏，" +
                   "定位误差约100米。请合并。";
        var nlu = ChineseNlu.Extract(text, Now);
        Assert.Equal("sighting", nlu.Intent);
        Assert.NotNull(nlu.Sighting);
        Assert.Equal(new DateTimeOffset(2026, 12, 4, 9, 20, 0, TimeSpan.FromHours(8)), nlu.Sighting!.Time);
        Assert.Equal(SightingQuality.Precise, nlu.Sighting.Quality);
        Assert.Equal(100, nlu.Sighting.SigmaM);
        Assert.Equal(TargetKind.LifeRaft, nlu.Target);
    }

    [Fact]
    public void Event_Time_At_Start_Not_Overridden_By_Stated_Now()
    {
        // 真实 REPL 口述形态：事件时间在句首，“现在上午10点”在句尾，
        // 且“落水”关键词紧邻坐标而非时间 —— 事件时间必须取 06:05。
        var text = "12月4日6点05分，救生筏在北纬30度12分30秒、东经122度45分20秒落水，" +
                   "东北风6级风速约12米每秒，海流流向东南135度流速0.4米每秒，现在上午10点，计算漂移。";
        var nlu = ChineseNlu.Extract(text, Now);
        Assert.Equal(new DateTimeOffset(2026, 12, 4, 6, 5, 0, TimeSpan.FromHours(8)), nlu.IncidentTime);
        Assert.Equal(new DateTimeOffset(2026, 12, 4, 10, 0, 0, TimeSpan.FromHours(8)), nlu.StatedNow);
        Assert.Equal(TargetKind.LifeRaft, nlu.Target);
    }

    [Fact]
    public void Beaufort_And_Knots_Conversions_Work()
    {
        var nlu = ChineseNlu.Extract("东北风6级，海流0.5节流向东南。", Now);
        Assert.NotNull(nlu.Wind);
        Assert.Equal(45, nlu.Wind!.DirectionFromDeg, 6);
        Assert.Equal(12.3, nlu.Wind.SpeedMps, 1); // 蒲福6级中值
        Assert.NotNull(nlu.Current);
        Assert.Equal(Geo.GeoMath.KnotsToMps(0.5), nlu.Current!.SpeedMps, 3);
        Assert.Equal(135, nlu.Current.DirectionTowardDeg, 6);
    }
}
