namespace SARDrift.Core.Drift;

using SARDrift.Core.Geo;

/// <summary>
/// 风观测。气象惯例：风向为“来向”方位角（自正北顺时针，0=北风，90=东风）。
/// 风的运动去向 = <see cref="DirectionFromDeg"/> + 180°。
/// </summary>
public sealed record WindObservation(
    double DirectionFromDeg,
    double SpeedMps,
    double DirectionStdDeg = 10.0,
    double SpeedStdMps = 1.5)
{
    /// <summary>风的去向方位角（度）。</summary>
    public double DirectionToDeg => GeoMath.NormalizeBearing(DirectionFromDeg + 180.0);

    /// <summary>风矢量在局部 ENU 平面的分量（m/s，指向风的去向）。</summary>
    public (double East, double North) ToVector() =>
        GeoMath.BearingToEnu(DirectionToDeg, SpeedMps);

    /// <summary>中文十六/八方位风向名转“来向”方位角，例如“东北风”→45°。</summary>
    public static double? ChineseDirectionFrom(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        var t = name.Trim();
        // 去掉结尾“风”字
        if (t.EndsWith("风", StringComparison.Ordinal)) t = t[..^1];

        // 十六方位
        var sixteen = new Dictionary<string, double>
        {
            ["北"] = 0, ["北北东"] = 22.5, ["东北"] = 45, ["东东北"] = 67.5,
            ["东"] = 90, ["东东 南"] = 112.5, ["东南"] = 135, ["南东南"] = 157.5,
            ["南"] = 180, ["南西南"] = 202.5, ["西南"] = 225, ["西西南"] = 247.5,
            ["西"] = 270, ["西西北"] = 292.5, ["西北"] = 315, ["北西北"] = 337.5,
        };
        foreach (var (key, deg) in sixteen)
            if (t.Contains(key.Replace(" ", ""), StringComparison.Ordinal)) return deg;
        return null;
    }

    /// <summary>蒲福风级 → 10m 风速中值（m/s）。</summary>
    public static double? BeaufortSpeedMid(int level) => level switch
    {
        0 => 0.5, 1 => 1.5, 2 => 2.4, 3 => 4.4, 4 => 6.7, 5 => 9.4,
        6 => 12.3, 7 => 15.5, 8 => 18.9, 9 => 22.6, 10 => 26.5,
        11 => 30.6, 12 => 34.9, _ => null,
    };
}

/// <summary>
/// 海流观测/场。海流“流向”按海洋学惯例为流的<b>去向</b>方位角
/// （与风向“来向”相反，解析时注意区分）。
/// </summary>
public sealed record CurrentObservation(
    double DirectionTowardDeg,
    double SpeedMps,
    double DirectionStdDeg = 15.0,
    double SpeedStdMps = 0.05)
{
    public (double East, double North) ToVector() =>
        GeoMath.BearingToEnu(DirectionTowardDeg, SpeedMps);
}

/// <summary>海流场提供者：可按位置/时间返回海流矢量。值班网离线环境下
/// 通常由潮流表/定点观测/本地海图数据构造实现。</summary>
public interface ICurrentProvider
{
    CurrentObservation? Get(GeoPoint position, DateTimeOffset time);
}

/// <summary>恒定海流场（最常用的离线默认：一次报告的流向流速全程不变）。</summary>
public sealed class ConstantCurrentProvider : ICurrentProvider
{
    private readonly CurrentObservation _current;
    public ConstantCurrentProvider(CurrentObservation current) => _current = current;
    public CurrentObservation? Get(GeoPoint position, DateTimeOffset time) => _current;
}

/// <summary>用委托构造海流场（可接入潮流正弦、网格插值等）。</summary>
public sealed class DelegatingCurrentProvider : ICurrentProvider
{
    private readonly Func<GeoPoint, DateTimeOffset, CurrentObservation?> _fn;
    public DelegatingCurrentProvider(Func<GeoPoint, DateTimeOffset, CurrentObservation?> fn) => _fn = fn;
    public CurrentObservation? Get(GeoPoint position, DateTimeOffset time) => _fn(position, time);
}
