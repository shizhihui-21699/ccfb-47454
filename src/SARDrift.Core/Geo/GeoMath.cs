namespace SARDrift.Core.Geo;

/// <summary>
/// 大地测量与局部平面换算。搜救尺度（几十公里）内采用球面/等距圆柱近似，
/// 误差远小于漂移与观测不确定度；所有矢量运算在以参考点为原点的
/// 局部 ENU（东-East、北-North，单位米）平面内进行。
/// </summary>
public static class GeoMath
{
    /// <summary>地球平均半径（米，WGS84 均值半径量级）。</summary>
    public const double EarthRadiusM = 6_371_008.8;

    /// <summary>纬度 1 度对应的米数（与 <see cref="EarthRadiusM"/> 的球面弧度一致）。</summary>
    public const double MetersPerDegreeLat = EarthRadiusM * Math.PI / 180.0;

    public static double ToRadians(double degrees) => degrees * Math.PI / 180.0;

    public static double ToDegrees(double radians) => radians * 180.0 / Math.PI;

    /// <summary>将方位角归一化到 [0, 360)。方位角为自正北顺时针量取。</summary>
    public static double NormalizeBearing(double bearingDeg)
    {
        var b = bearingDeg % 360.0;
        if (b < 0) b += 360.0;
        if (b == 0) b = 0.0; // 消除 -0，避免格式化出现 “-0°”
        return b;
    }

    /// <summary>两个方位角的最小有向差（度），结果在 (-180, 180]。</summary>
    public static double BearingDifference(double fromDeg, double toDeg)
    {
        var d = NormalizeBearing(toDeg - fromDeg);
        if (d > 180.0) d -= 360.0;
        return d;
    }

    /// <summary>经度 1 度在指定纬度处对应的米数。</summary>
    public static double MetersPerDegreeLon(double latitude) =>
        MetersPerDegreeLat * Math.Cos(ToRadians(latitude));

    /// <summary>
    /// 方位角矢量（自正北顺时针）转换为局部 ENU 分量。
    /// 返回 (East, North)，单位与速度一致（速度为 m/s 时即米/秒）。
    /// </summary>
    public static (double East, double North) BearingToEnu(double bearingDeg, double magnitude)
    {
        var r = ToRadians(NormalizeBearing(bearingDeg));
        return (Math.Sin(r) * magnitude, Math.Cos(r) * magnitude);
    }

    /// <summary>由 ENU 分量求方位角（度，[0,360)）与模长。</summary>
    public static (double BearingDeg, double Magnitude) EnuToBearing(double east, double north)
    {
        var mag = Math.Sqrt(east * east + north * north);
        var bearing = ToDegrees(Math.Atan2(east, north)); // atan2(东, 北) => 自北顺时针
        return (NormalizeBearing(bearing), mag);
    }

    /// <summary>
    /// 以 <paramref name="origin"/> 为参考原点，把地理点投影到局部 ENU 平面（米）。
    /// </summary>
    public static (double East, double North) Project(GeoPoint origin, GeoPoint point)
    {
        var north = (point.Latitude - origin.Latitude) * MetersPerDegreeLat;
        var east = (point.Longitude - origin.Longitude) * MetersPerDegreeLon(origin.Latitude);
        return (east, north);
    }

    /// <summary>局部 ENU 偏移反算地理坐标。</summary>
    public static GeoPoint Unproject(GeoPoint origin, double eastM, double northM)
    {
        var lat = origin.Latitude + northM / MetersPerDegreeLat;
        var lon = origin.Longitude + eastM / MetersPerDegreeLon(origin.Latitude);
        return new GeoPoint(lat, lon);
    }

    /// <summary>从起点沿给定方位角移动 distanceM 后的地理点（大圆近似的局部形式）。</summary>
    public static GeoPoint Offset(GeoPoint origin, double bearingDeg, double distanceM)
    {
        var (e, n) = BearingToEnu(bearingDeg, distanceM);
        return Unproject(origin, e, n);
    }

    /// <summary>沿 ENU 分量（米）平移。</summary>
    public static GeoPoint OffsetEnu(GeoPoint origin, double eastM, double northM) =>
        Unproject(origin, eastM, northM);

    /// <summary>两点间大圆距离（米，Haversine）。</summary>
    public static double DistanceM(GeoPoint a, GeoPoint b)
    {
        var dLat = ToRadians(b.Latitude - a.Latitude);
        var dLon = ToRadians(b.Longitude - a.Longitude);
        var lat1 = ToRadians(a.Latitude);
        var lat2 = ToRadians(b.Latitude);
        var h = Math.Sin(dLat / 2) * Math.Sin(dLat / 2)
                + Math.Cos(lat1) * Math.Cos(lat2) * Math.Sin(dLon / 2) * Math.Sin(dLon / 2);
        return 2.0 * EarthRadiusM * Math.Asin(Math.Min(1.0, Math.Sqrt(h)));
    }

    /// <summary>起点到终点的初始方位角（度，[0,360)，自正北顺时针）。</summary>
    public static double BearingTo(GeoPoint from, GeoPoint to)
    {
        var lat1 = ToRadians(from.Latitude);
        var lat2 = ToRadians(to.Latitude);
        var dLon = ToRadians(to.Longitude - from.Longitude);
        var y = Math.Sin(dLon) * Math.Cos(lat2);
        var x = Math.Cos(lat1) * Math.Sin(lat2) - Math.Sin(lat1) * Math.Cos(lat2) * Math.Cos(dLon);
        return NormalizeBearing(ToDegrees(Math.Atan2(y, x)));
    }

    /// <summary>
    /// 多边形面积（平方米）。顶点为地理坐标，先投影到首个顶点的局部平面再用鞋带公式。
    /// </summary>
    public static double PolygonAreaM2(IReadOnlyList<GeoPoint> polygon)
    {
        if (polygon.Count < 3) return 0;
        var origin = polygon[0];
        var sum = 0.0;
        for (var i = 0; i < polygon.Count; i++)
        {
            var (e1, n1) = Project(origin, polygon[i]);
            var (e2, n2) = Project(origin, polygon[(i + 1) % polygon.Count]);
            sum += e1 * n2 - e2 * n1;
        }
        return Math.Abs(sum) / 2.0;
    }

    /// <summary>多边形/点集相对中心的最大距离（米）。</summary>
    public static double MaxRadiusM(GeoPoint center, IEnumerable<GeoPoint> points) =>
        points.Max(p => DistanceM(center, p));

    /// <summary>节（kn）换算为米/秒。</summary>
    public static double KnotsToMps(double knots) => knots * 0.514444444444;

    /// <summary>米/秒换算为节。</summary>
    public static double MpsToKnots(double mps) => mps / 0.514444444444;
}
