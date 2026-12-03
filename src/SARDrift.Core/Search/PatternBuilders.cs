namespace SARDrift.Core.Search;

using SARDrift.Core.Geo;

/// <summary>
/// 扩展方形搜寻（Expanding Square Search，IAMSAR 常用 CSS/ES）。
/// 从基点出发，按固定航迹间距 S 做同向 90° 转弯的方形螺旋：
/// 各边长度依次为 S, S, 2S, 2S, 3S, 3S, …，相邻平行航带间距恰为 S。
/// 适用于基点不确定度较大、搜索区为面状的情形。
/// </summary>
public static class ExpandingSquareBuilder
{
    /// <summary>
    /// 构建覆盖半径 <paramref name="radiusM"/>（通常取置信椭圆长半轴，按保守圆域）的扩展方形。
    /// </summary>
    /// <param name="datum">螺旋基点（搜索区中心/最佳估计点）。</param>
    /// <param name="radiusM">需要覆盖的最大半径（米）。</param>
    /// <param name="trackSpacingM">航迹间距 S（米）= 扫海宽度 × 覆盖系数。</param>
    /// <param name="startBearingDeg">起始边航向（度），默认正北。</param>
    /// <param name="marginRings">在外扩达到半径后额外增加的环数（默认 1，保证边缘覆盖）。</param>
    public static SearchPattern Build(
        GeoPoint datum,
        double radiusM,
        double sweepWidthM,
        double coverageFactor,
        double? trackSpacingM = null,
        double startBearingDeg = 0.0,
        int marginRings = 1)
    {
        var s = trackSpacingM ?? sweepWidthM * coverageFactor;
        if (s <= 0) throw new ArgumentOutOfRangeException(nameof(trackSpacingM), "航迹间距必须为正。");
        if (radiusM <= 0) throw new ArgumentOutOfRangeException(nameof(radiusM), "搜索半径必须为正。");

        var legs = new List<SearchLeg>();
        var current = datum;
        var maxExtent = 0.0;
        var extraRingsLeft = marginRings;
        var reached = false;

        // 安全上限：半径再大也按 S 估算腿数并留余量
        var maxLegs = Math.Clamp((int)Math.Ceiling(radiusM / s) * 8 + 64, 32, 4096);

        for (var i = 0; i < maxLegs; i++)
        {
            var unit = i / 2 + 1;              // 边长以 S 为单位：1,1,2,2,3,3,...
            var length = unit * s;
            var heading = GeoMath.NormalizeBearing(startBearingDeg - 90.0 * i); // 每次左转 90°

            var end = GeoMath.Offset(current, heading, length);
            var legLength = GeoMath.DistanceM(current, end);

            legs.Add(new SearchLeg
            {
                Index = i + 1,
                Start = current,
                End = end,
                LengthM = legLength,
                HeadingDeg = heading,
                Role = $"扩展方形第 {i + 1} 边（{unit}×S ≈ {length:F0}m，航向 {heading:F0}°）",
            });

            // 更新相对基点的最大外包尺度
            var (e, n) = GeoMath.Project(datum, end);
            maxExtent = Math.Max(maxExtent, Math.Max(Math.Abs(e), Math.Abs(n)));
            var (ce, cn) = GeoMath.Project(datum, current);
            maxExtent = Math.Max(maxExtent, Math.Max(Math.Abs(ce), Math.Abs(cn)));

            current = end;

            // 达到目标半径后，每完成一个四环（4 条边 = 一个扩展环）消耗一次余量
            if (!reached && maxExtent >= radiusM)
            {
                reached = true;
            }
            if (reached && i % 4 == 3)
            {
                extraRingsLeft--;
                if (extraRingsLeft < 0) break;
            }
        }

        return new SearchPattern
        {
            PatternCode = "ExpandingSquare",
            PatternName = "扩展方形搜寻",
            Datum = datum,
            AreaRadiusM = radiusM,
            SweepWidthM = sweepWidthM,
            TrackSpacingM = s,
            CoverageFactor = coverageFactor,
            Legs = legs,
        };
    }
}

/// <summary>
/// 扇形搜寻（Sector Search，辐射状径向航迹）。
/// 以精确基点为中心布置若干条径向航段，相邻径向航迹在外缘 R 处的间距
/// 不超过航迹间距 S：角步长 Δθ ≈ S/R（弧度）。航迹按
/// “沿径向飞出 → 外缘短弦连接 → 沿相邻径向返回基点”的连续星形路线组织，
/// 每条径向航段都作为正式搜索航迹被飞过一次。
/// 适用于目击/精确定位后、面积小且基点可靠的情形。
/// </summary>
public static class SectorSearchBuilder
{
    /// <summary>
    /// 构建扇形（或全圆）辐射搜寻方案。
    /// </summary>
    /// <param name="datum">扇形基点（精确位置，如最新目击点）。</param>
    /// <param name="radiusM">扇形半径 R（米）。</param>
    /// <param name="sectorAngleDeg">扇形张角（度）；360 表示全圆。</param>
    /// <param name="startBearingDeg">扇形起始方位角（度）。</param>
    public static SearchPattern Build(
        GeoPoint datum,
        double radiusM,
        double sweepWidthM,
        double coverageFactor,
        double? trackSpacingM = null,
        double sectorAngleDeg = 360.0,
        double startBearingDeg = 0.0)
    {
        var s = trackSpacingM ?? sweepWidthM * coverageFactor;
        if (s <= 0) throw new ArgumentOutOfRangeException(nameof(trackSpacingM), "航迹间距必须为正。");
        if (radiusM <= 0) throw new ArgumentOutOfRangeException(nameof(radiusM), "扇形半径必须为正。");
        sectorAngleDeg = Math.Clamp(sectorAngleDeg, 1.0, 360.0);

        var isFullCircle = sectorAngleDeg >= 359.999;

        // 角步长由外缘间距 ≤ S 决定，并限制单步不超过 20°（航迹不至于过稀）
        var rawDelta = Math.Min(GeoMath.ToRadians(20.0), s / radiusM);

        List<double> bearings;
        if (isFullCircle)
        {
            var n = Math.Max(4, (int)Math.Ceiling(2.0 * Math.PI / rawDelta));
            var delta = 360.0 / n;
            bearings = Enumerable.Range(0, n)
                .Select(k => GeoMath.NormalizeBearing(startBearingDeg + delta * k))
                .ToList();
        }
        else
        {
            var intervals = Math.Max(2, (int)Math.Ceiling(GeoMath.ToRadians(sectorAngleDeg) / rawDelta));
            var delta = sectorAngleDeg / intervals;
            bearings = Enumerable.Range(0, intervals + 1)
                .Select(k => GeoMath.NormalizeBearing(startBearingDeg + delta * k))
                .ToList();
        }

        var outers = bearings.Select(b => GeoMath.Offset(datum, b, radiusM)).ToList();

        var legs = new List<SearchLeg>();
        var legIndex = 0;

        SearchLeg AddLeg(GeoPoint a, GeoPoint b, string role)
        {
            legIndex++;
            var len = GeoMath.DistanceM(a, b);
            var heading = GeoMath.BearingTo(a, b);
            var leg = new SearchLeg
            {
                Index = legIndex,
                Start = a,
                End = b,
                LengthM = len,
                HeadingDeg = heading,
                Role = role,
            };
            legs.Add(leg);
            return leg;
        }

        // 连续星形路线：偶数编号辐条沿径向飞出，经外缘短弦转到下一辐条，
        // 再沿该辐条返回基点；每条径向航迹恰好作为搜索航迹飞过一次。
        for (var i = 0; i < bearings.Count; i += 2)
        {
            AddLeg(datum, outers[i],
                $"扇形径向 {i + 1}/{bearings.Count}（方位 {bearings[i]:F0}°，R={radiusM:F0}m）");

            if (i + 1 < bearings.Count)
            {
                AddLeg(outers[i], outers[i + 1],
                    $"扇形外缘连接弦（相邻径向角间距 {AngleSpacing(bearings, i):F1}°）");
                AddLeg(outers[i + 1], datum,
                    $"扇形径向 {i + 2}/{bearings.Count}（方位 {bearings[i + 1]:F0}° 返回基点）");
            }
        }

        return new SearchPattern
        {
            PatternCode = "Sector",
            PatternName = "扇形搜寻",
            Datum = datum,
            AreaRadiusM = radiusM,
            SweepWidthM = sweepWidthM,
            TrackSpacingM = s,
            CoverageFactor = coverageFactor,
            Legs = legs,
        };
    }

    private static double AngleSpacing(IReadOnlyList<double> bearings, int i)
    {
        if (i + 1 >= bearings.Count) return 0;
        return Math.Abs(GeoMath.BearingDifference(bearings[i], bearings[i + 1]));
    }
}
