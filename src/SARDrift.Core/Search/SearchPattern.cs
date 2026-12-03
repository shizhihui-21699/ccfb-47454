namespace SARDrift.Core.Search;

/// <summary>可用船机平台。扫海宽度（sweep width W）是传感器在给定发现概率下
/// 单次航过能覆盖的横向宽度，是决定航迹间距与搜寻方式的关键参数。</summary>
public sealed record SweepAsset
{
    public required string Name { get; init; }
    /// <summary>平台类别：ship 船舶 / helicopter 直升机 / fixedwing 固定翼 / uav 无人机。</summary>
    public required string Kind { get; init; }

    /// <summary>有效扫海宽度 W（米）。</summary>
    public required double SweepWidthM { get; init; }

    /// <summary>巡航速度（节）。</summary>
    public required double SpeedKnots { get; init; }

    /// <summary>续航/可任务时长（小时）；null 表示不受续航限制。</summary>
    public double? EnduranceHours { get; init; }

    /// <summary>每航段转弯/进入损耗（秒），默认 20s。</summary>
    public double TurnOverheadSecondsPerLeg { get; init; } = 20.0;

    public double SpeedMps => Geo.GeoMath.KnotsToMps(SpeedKnots);

    public string KindLabel => Kind.ToLowerInvariant() switch
    {
        "ship" or "vessel" or "boat" => "船舶",
        "helicopter" or "heli" => "直升机",
        "fixedwing" or "fixed-wing" or "aircraft" => "固定翼飞机",
        "uav" or "drone" => "无人机",
        _ => Kind,
    };
}

/// <summary>一条搜寻航段（起点→终点）。</summary>
public sealed record SearchLeg
{
    public required int Index { get; init; }
    public required Geo.GeoPoint Start { get; init; }
    public required Geo.GeoPoint End { get; init; }
    public required double LengthM { get; init; }
    /// <summary>该航段航向方位角（度）。</summary>
    public required double HeadingDeg { get; init; }
    /// <summary>航段角色说明（如“扩展方形 第3边（长2S）”）。</summary>
    public required string Role { get; init; }
}

/// <summary>一种搜寻方案（几何航迹 + 统计）。</summary>
public sealed class SearchPattern
{
    public required string PatternCode { get; init; }   // ExpandingSquare / Sector
    public required string PatternName { get; init; }    // 扩展方形搜寻 / 扇形搜寻
    public required Geo.GeoPoint Datum { get; init; }
    public required double AreaRadiusM { get; init; }
    public required double SweepWidthM { get; init; }
    public required double TrackSpacingM { get; init; }
    public required double CoverageFactor { get; init; }
    public required IReadOnlyList<SearchLeg> Legs { get; init; }

    /// <summary>总航迹长度（米，含连接/转弯航段）。</summary>
    public double TotalTrackLengthM => Legs.Sum(l => l.LengthM);

    /// <summary>理论扫海面积（平方公里）= 航迹长 × 扫宽。</summary>
    public double SweptAreaKm2 => TotalTrackLengthM * SweepWidthM / 1_000_000.0;

    /// <summary>按平台速度估算的飞行/航行时长（小时，含转弯损耗）。</summary>
    public double EstimatedDurationHours(SweepAsset asset)
    {
        var travelSec = TotalTrackLengthM / Math.Max(0.1, asset.SpeedMps);
        var turnSec = Legs.Count * asset.TurnOverheadSecondsPerLeg;
        return (travelSec + turnSec) / 3600.0;
    }

    /// <summary>方案覆盖的目标面积（平方公里，由规划器填入）。</summary>
    public double TargetAreaKm2 { get; set; }

    /// <summary>扫海面积/目标面积比（&gt;1 表示含计划重叠）。</summary>
    public double CoverageRatio => TargetAreaKm2 > 0 ? SweptAreaKm2 / TargetAreaKm2 : double.NaN;

    /// <summary>航点序列（含起点），用于 GeoJSON/航迹输出。</summary>
    public IReadOnlyList<Geo.GeoPoint> Waypoints
    {
        get
        {
            var pts = new List<Geo.GeoPoint>(Legs.Count + 1) { Legs[0].Start };
            pts.AddRange(Legs.Select(l => l.End));
            return pts;
        }
    }
}
