using SarDrift.Core.Geo;

namespace SarDrift.Core.Planning;

/// <summary>一艘可用船机(或飞机)。</summary>
public sealed record SearchUnit(
    string Name,
    /// <summary>扫海宽度(海里), 由目标类型、气象能见度与搜寻高度决定。</summary>
    double SweepWidthNm,
    /// <summary>搜寻航速(节)。</summary>
    double SpeedKnots);

public enum SearchPatternType { ExpandingSquare, SectorSearch }

public sealed record SearchPlanRequest(
    GeoPoint Datum,
    double RadiusNm,
    IReadOnlyList<SearchUnit> Units,
    /// <summary>覆盖系数: 扫海间距 = 覆盖系数 × 扫海宽度, 默认 1.0。</summary>
    double CoverageFactor = 1.0,
    /// <summary>首段航向(度), 通常取流向或下风方向。</summary>
    double FirstLegHeadingDeg = 0,
    /// <summary>显式指定搜寻方式; null 时按海区大小自动选择。</summary>
    SearchPatternType? Pattern = null);

public sealed record SearchPlan(
    SearchPatternType Pattern,
    double TrackSpacingNm,
    double TotalTrackNm,
    double EstimatedHours,
    IReadOnlyList<GeoPoint> Waypoints,
    IReadOnlyList<string> Legs,
    string Rationale);

/// <summary>
/// 搜寻方式规划器:
/// 基准点可靠、半径小(≤2海里)时用扇形搜寻(VS); 海区较大时用扩展方形(SS)。
/// 扫海间距 S = 覆盖系数 × 扫海宽度; 多船机并行时按数量折算完成时间。
/// </summary>
public static class SearchPlanner
{
    /// <summary>扇形/扩展方形自动选择的半径阈值(海里)。</summary>
    public const double SectorSearchMaxRadiusNm = 2.0;

    public static SearchPlan Plan(SearchPlanRequest req)
    {
        if (req.Units.Count == 0)
            throw new ArgumentException("至少需要一艘船机", nameof(req));
        if (req.RadiusNm <= 0)
            throw new ArgumentException("搜索半径必须为正", nameof(req));

        // 以最窄扫海宽度定间距, 保证覆盖最弱船机
        double sweep = req.Units.Min(u => u.SweepWidthNm);
        double spacing = req.CoverageFactor * sweep;
        if (spacing <= 0)
            throw new ArgumentException("扫海宽度必须为正", nameof(req));

        var pattern = req.Pattern
            ?? (req.RadiusNm <= SectorSearchMaxRadiusNm ? SearchPatternType.SectorSearch : SearchPatternType.ExpandingSquare);

        var (waypoints, legs) = pattern == SearchPatternType.SectorSearch
            ? SectorSearch(req.Datum, req.RadiusNm, req.FirstLegHeadingDeg)
            : ExpandingSquare(req.Datum, spacing, req.RadiusNm, req.FirstLegHeadingDeg);

        double total = 0;
        for (int i = 1; i < waypoints.Count; i++)
            total += waypoints[i - 1].DistanceTo(waypoints[i]);

        // 完成时间: 各船机并行, 按总航程 / 总航速折算
        double fleetSpeed = req.Units.Sum(u => u.SpeedKnots);
        double hours = total / fleetSpeed;

        string rationale = req.Pattern is null
            ? (pattern == SearchPatternType.SectorSearch
                ? $"搜索半径 {req.RadiusNm:F1} 海里 ≤ {SectorSearchMaxRadiusNm:F1} 海里, 基准点较可靠, 采用扇形搜寻"
                : $"搜索半径 {req.RadiusNm:F1} 海里 > {SectorSearchMaxRadiusNm:F1} 海里, 海区较大, 采用扩展方形搜寻")
            : $"按值班员指定采用{(pattern == SearchPatternType.SectorSearch ? "扇形" : "扩展方形")}搜寻";

        return new SearchPlan(pattern, spacing, total, hours, waypoints, legs, rationale);
    }

    /// <summary>
    /// 扩展方形: 从基准点出发, 段长按 S, S, 2S, 2S, 3S, 3S… 递增, 每段右转 90°。
    /// 生成到覆盖半径 ≥ R + S/2 为止。
    /// </summary>
    private static (IReadOnlyList<GeoPoint>, IReadOnlyList<string>) ExpandingSquare(
        GeoPoint datum, double spacing, double radius, double firstHeading)
    {
        var points = new List<GeoPoint> { datum };
        var legs = new List<string>();
        var current = datum;
        double heading = firstHeading;
        int legNo = 0;
        // 段长序列: S, S, 2S, 2S, 3S, 3S…; 半宽 ≈ kS/2, 需 ≥ R + S/2
        while (true)
        {
            legNo++;
            double len = spacing * ((legNo + 1) / 2);
            var next = current.Offset(Vec2.FromHeading(heading, len));
            points.Add(next);
            legs.Add($"第{legNo}段: 航向 {heading:F0}°, 航程 {len:F2} 海里");
            current = next;
            heading = (heading + 90.0) % 360.0;

            double halfWidth = spacing * ((legNo + 1) / 2) / 2.0;
            if (halfWidth >= radius + spacing / 2.0 || legNo >= 60)
                break;
        }
        return (points, legs);
    }

    /// <summary>
    /// 扇形搜寻: 以基准点为公共顶点作三个等边三角形(边长 R),
    /// 共 9 段, 每段右转 120°, 覆盖基准点周围 360°。
    /// </summary>
    private static (IReadOnlyList<GeoPoint>, IReadOnlyList<string>) SectorSearch(
        GeoPoint datum, double radius, double firstHeading)
    {
        var points = new List<GeoPoint> { datum };
        var legs = new List<string>();
        var current = datum;
        double heading = firstHeading;
        for (int leg = 1; leg <= 9; leg++)
        {
            var next = current.Offset(Vec2.FromHeading(heading, radius));
            points.Add(next);
            legs.Add($"第{leg}段: 航向 {heading:F0}°, 航程 {radius:F2} 海里");
            current = next;
            heading = (heading + 120.0) % 360.0;
        }
        return (points, legs);
    }
}
