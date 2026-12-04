namespace SarDrift.Core.Geo;

/// <summary>局部切平面上的二维向量, 单位海里(或节, 视语境)。东为 X, 北为 Y。</summary>
public readonly record struct Vec2(double East, double North)
{
    public static readonly Vec2 Zero = new(0, 0);

    public static Vec2 operator +(Vec2 a, Vec2 b) => new(a.East + b.East, a.North + b.North);
    public static Vec2 operator -(Vec2 a, Vec2 b) => new(a.East - b.East, a.North - b.North);
    public static Vec2 operator *(Vec2 a, double k) => new(a.East * k, a.North * k);
    public static Vec2 operator /(Vec2 a, double k) => new(a.East / k, a.North / k);

    public double Magnitude => Math.Sqrt(East * East + North * North);

    /// <summary>向量指向的航向(度, 自北顺时针 0-360)。</summary>
    public double HeadingDeg => (Math.Atan2(East, North) * 180.0 / Math.PI + 360.0) % 360.0;

    /// <summary>由航向(度)与模长构造向量。</summary>
    public static Vec2 FromHeading(double headingDeg, double magnitude)
    {
        double r = headingDeg * Math.PI / 180.0;
        return new Vec2(magnitude * Math.Sin(r), magnitude * Math.Cos(r));
    }

    public Vec2 Rotate(double deg) => FromHeading(HeadingDeg + deg, Magnitude);
}

/// <summary>经纬度点(度)。短距离换算采用等距圆柱投影的局部切平面, 搜救海区尺度(几十海里)足够精确。</summary>
public readonly record struct GeoPoint(double LatDeg, double LonDeg)
{
    public const double EarthRadiusNm = 3440.065;

    /// <summary>本点相对 origin 的(东,北)偏移, 海里。</summary>
    public Vec2 ToLocal(GeoPoint origin)
    {
        double nmPerDegLat = Math.PI / 180.0 * EarthRadiusNm;
        double north = (LatDeg - origin.LatDeg) * nmPerDegLat;
        double east = (LonDeg - origin.LonDeg) * nmPerDegLat * Math.Cos(origin.LatDeg * Math.PI / 180.0);
        return new Vec2(east, north);
    }

    /// <summary>从本点按局部向量(海里)偏移得到新点。</summary>
    public GeoPoint Offset(Vec2 v)
    {
        double nmPerDegLat = Math.PI / 180.0 * EarthRadiusNm;
        double lat = LatDeg + v.North / nmPerDegLat;
        double cosLat = Math.Cos(LatDeg * Math.PI / 180.0);
        double lon = LonDeg + (Math.Abs(cosLat) < 1e-9 ? 0 : v.East / (nmPerDegLat * cosLat));
        return new GeoPoint(lat, lon);
    }

    /// <summary>到另一点的距离(海里)。</summary>
    public double DistanceTo(GeoPoint other) => other.ToLocal(this).Magnitude;

    /// <summary>指向另一点的方位角(度)。</summary>
    public double BearingTo(GeoPoint other) => other.ToLocal(this).HeadingDeg;

    public override string ToString()
    {
        char ns = LatDeg >= 0 ? 'N' : 'S';
        char ew = LonDeg >= 0 ? 'E' : 'W';
        return $"{Math.Abs(LatDeg):F4}°{ns} {Math.Abs(LonDeg):F4}°{ew}";
    }
}
