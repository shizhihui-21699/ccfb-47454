namespace SARDrift.Core.Geo;

/// <summary>
/// WGS84 地理坐标（纬度/经度，单位：度）。纬度向北为正，经度向东为正。
/// </summary>
public readonly record struct GeoPoint(double Latitude, double Longitude)
{
    /// <summary>纬度（度），合法范围 [-90, 90]。</summary>
    public double Lat => Latitude;

    /// <summary>经度（度），合法范围 [-180, 180]。</summary>
    public double Lon => Longitude;

    public bool IsValid =>
        double.IsFinite(Latitude) && double.IsFinite(Longitude)
        && Latitude is >= -90 and <= 90
        && Longitude is >= -180 and <= 180;

    public override string ToString() =>
        $"{Latitude:F6}°, {Longitude:F6}°";

    /// <summary>格式化为中文口述/报告风格，例如 北纬30°12′30.0″ 东经122°45′20.0″。</summary>
    public string ToDmsChinese()
    {
        var latHemi = Latitude >= 0 ? "北纬" : "南纬";
        var lonHemi = Longitude >= 0 ? "东经" : "西经";
        return $"{latHemi}{ToDms(Abs(Latitude))} {lonHemi}{ToDms(Abs(Longitude))}";
    }

    private static string ToDms(double value)
    {
        var deg = (int)Math.Floor(value);
        var minutesTotal = (value - deg) * 60.0;
        var min = (int)Math.Floor(minutesTotal);
        var sec = (minutesTotal - min) * 60.0;

        // 消除二进制浮点误差（如 122 + 50/60 反算成 49分59.9999…秒），
        // 先按 0.01 秒舍入再处理进位，避免出现 “49分60.00秒”。
        sec = Math.Round(sec, 2, MidpointRounding.AwayFromZero);
        if (sec >= 60.0) { sec = 0.0; min++; }
        if (min >= 60) { min = 0; deg++; }

        return $"{deg}度{min:D2}分{sec:00.00}秒";
    }

    private static double Abs(double v) => v < 0 ? -v : v;
}
