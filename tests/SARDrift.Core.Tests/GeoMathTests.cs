using SARDrift.Core.Geo;
using Xunit;

namespace SARDrift.Core.Tests;

public class GeoMathTests
{
    [Fact]
    public void OneDegreeLatitude_IsAbout111Km()
    {
        var d = GeoMath.DistanceM(new GeoPoint(30, 122), new GeoPoint(31, 122));
        Assert.InRange(d, 110_500, 112_200);
    }

    [Fact]
    public void Bearing_And_Distance_KnownCase()
    {
        // 正北 10km：纬度增加约 10/RadiansPerDegree
        var a = new GeoPoint(30.0, 122.0);
        var b = GeoMath.Offset(a, 0, 10_000);
        Assert.True(b.Latitude > 30.0);
        Assert.InRange(b.Latitude - 30.0, 10_000 / GeoMath.MetersPerDegreeLat - 0.0002,
            10_000 / GeoMath.MetersPerDegreeLat + 0.0002);
        // 局部平面近似与 Haversine 在 10km 尺度应一致到 0.2% 以内
        Assert.InRange(GeoMath.DistanceM(a, b), 9_980, 10_020);
        Assert.InRange(GeoMath.BearingTo(a, b), -0.5, 0.5);
    }

    [Fact]
    public void Project_Unproject_RoundTrips()
    {
        var origin = new GeoPoint(30.2, 122.7);
        var p = GeoMath.Unproject(origin, 12_345, -6_789);
        var (e, n) = GeoMath.Project(origin, p);
        Assert.Equal(12_345, e, 6);
        Assert.Equal(-6_789, n, 6);
    }

    [Fact]
    public void BearingVector_MatchesCompassConvention()
    {
        var (e, n) = GeoMath.BearingToEnu(90, 10); // 正东
        Assert.Equal(10, e, 9);
        Assert.Equal(0, n, 9);
        (e, n) = GeoMath.BearingToEnu(180, 10);  // 正南
        Assert.Equal(0, e, 9);
        Assert.Equal(-10, n, 9);
    }

    [Fact]
    public void Dms_Formatting_Handles_Whole_Minute_Float_Boundary()
    {
        // 122°50′ 用十进制度表示后反算，不应出现 “49分60.00秒”
        var p = new GeoPoint(30 + 15 / 60.0, 122 + 50 / 60.0);
        var text = p.ToDmsChinese();
        Assert.Contains("北纬30度15分00.00秒", text);
        Assert.Contains("东经122度50分00.00秒", text);
        Assert.DoesNotContain("60.00秒", text);
    }

    [Theory]
    [InlineData("北纬30度12分30秒 东经122度45分20秒", 30.208333, 122.755556)]
    [InlineData("北纬三十度十二分三十秒、东经一百二十二度四十五分二十秒", 30.208333, 122.755556)]
    [InlineData("30°12′34″N 122°45′12″E", 30.209444, 122.753333)]
    [InlineData("北纬30.5度 东经122.25度", 30.5, 122.25)]
    public void CoordinateParser_HandlesSpokenFormats(string text, double lat, double lon)
    {
        Assert.True(CoordinateParser.TryParse(text, out var p), $"解析失败：{text}");
        Assert.Equal(lat, p.Latitude, 5);
        Assert.Equal(lon, p.Longitude, 5);
    }

    [Fact]
    public void CoordinateParser_HandlesSouthernWesternHemisphere()
    {
        Assert.True(CoordinateParser.TryParse("南纬33度52分 西经118度10分", out var p));
        Assert.True(p.Latitude < 0 && p.Longitude < 0);
        Assert.Equal(-(33 + 52 / 60.0), p.Latitude, 4);
        Assert.Equal(-(118 + 10 / 60.0), p.Longitude, 4);
    }
}
