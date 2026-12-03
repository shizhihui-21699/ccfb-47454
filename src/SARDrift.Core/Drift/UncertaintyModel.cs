namespace SARDrift.Core.Drift;

using SARDrift.Core.Geo;

/// <summary>二维对称协方差矩阵（局部 ENU，米²）。索引 [0]=East，[1]=North。</summary>
public sealed record Covariance2D(double Ee, double En, double Nn)
{
    public double this[int row, int col] =>
        (row, col) switch
        {
            (0, 0) => Ee,
            (1, 1) => Nn,
            _ => En,
        };

    public double[,] ToMatrix() => new[,] { { Ee, En }, { En, Nn } };

    public static Covariance2D Isotropic(double sigmaM) => new(sigmaM * sigmaM, 0, sigmaM * sigmaM);

    /// <summary>2×2 矩阵特征分解，返回 (特征值1, 特征值2, 主特征向量方位角deg)。</summary>
    public (double LambdaMajor, double LambdaMinor, double MajorBearingDeg) Eigen()
    {
        // 对称矩阵 [[a,b],[b,d]]
        var a = Ee;
        var b = En;
        var d = Nn;
        var trace = a + d;
        var diff = a - d;
        var discriminant = Math.Sqrt(Math.Max(0, diff * diff + 4 * b * b));
        var l1 = (trace + discriminant) / 2.0; // 较大特征值
        var l2 = (trace - discriminant) / 2.0;

        double bearing;
        if (Math.Abs(b) < 1e-12)
        {
            // 矩阵已对角：a 对应 East 轴（方位 90°），d 对应 North 轴（方位 0°）
            bearing = a >= d ? 90.0 : 0.0;
        }
        else
        {
            // 主特征向量：(b, l1 - a) in (East,North)（由 (a-l)e + b n = 0 => n = (l-a)/b * e）
            var eVec = b;
            var nVec = l1 - a;
            var (brg, _) = GeoMath.EnuToBearing(eVec, nVec);
            bearing = brg;
        }
        return (Math.Max(l1, 0), Math.Max(l2, 0), GeoMath.NormalizeBearing(bearing));
    }
}

/// <summary>置信椭圆（搜索区几何表达）。</summary>
public sealed record ConfidenceEllipse
{
    public required GeoPoint Center { get; init; }
    public required double Confidence { get; init; }
    public required double SemiMajorM { get; init; }
    public required double SemiMinorM { get; init; }
    /// <summary>长轴方位角（度，自正北顺时针）。</summary>
    public required double OrientationDeg { get; init; }
    /// <summary>置信水平对应的卡方阈值。</summary>
    public required double ChiSquare { get; init; }
    /// <summary>椭圆面积（平方公里）。</summary>
    public double AreaKm2 => Math.PI * SemiMajorM * SemiMinorM / 1_000_000.0;
    /// <summary>等效圆半径（面积与椭圆相等的圆半径，米）。</summary>
    public double EquivalentRadiusM => Math.Sqrt(SemiMajorM * SemiMinorM);

    /// <summary>离散化为多边形顶点（默认 72 点，闭合但不重复首点）。</summary>
    public IReadOnlyList<GeoPoint> ToPolygon(int segments = 72)
    {
        var (majorE, majorN) = GeoMath.BearingToEnu(OrientationDeg, 1.0);
        // 短轴方向 = 长轴顺时针 90°
        var (minorE, minorN) = GeoMath.BearingToEnu(GeoMath.NormalizeBearing(OrientationDeg + 90), 1.0);
        var pts = new List<GeoPoint>(segments);
        for (var i = 0; i < segments; i++)
        {
            var phi = 2.0 * Math.PI * i / segments;
            var e = SemiMajorM * Math.Cos(phi) * majorE + SemiMinorM * Math.Sin(phi) * minorE;
            var n = SemiMajorM * Math.Cos(phi) * majorN + SemiMinorM * Math.Sin(phi) * minorN;
            pts.Add(GeoMath.Unproject(Center, e, n));
        }
        return pts;
    }
}

/// <summary>
/// 不确定度增长模型。把四类误差源合成到局部 ENU 协方差：
/// <list type="number">
/// <item>锚点定位误差（LKP/目击修正）：初始协方差 C0，不随时长增长；</item>
/// <item>时间误差（口述落水时刻）：沿平均漂移方向叠加 V·σt 的位置不确定；</item>
/// <item>风/流参数误差（系数、风向、偏转角、流速流向）：系统性速度偏差，
/// 位置方差按 T²·Cov(v) 增长 —— 漂移越久误差越大；</item>
/// <item>湍流扩散：随机游走，方差 2K·T（σ ∝ √T）。</item>
/// </list>
/// </summary>
public static class UncertaintyModel
{
    /// <summary>
    /// 计算给定已漂移时长下的位置协方差。
    /// </summary>
    /// <param name="elapsedSeconds">自锚点起的漂移时长（秒）。</param>
    /// <param name="scenario">推算情景（含初始协方差与时间误差）。</param>
    /// <param name="profile">目标剖面（系数/偏转角不确定度）。</param>
    /// <param name="meanVelocityEnu">平均总漂移速度矢量 (East,North) m/s，用于时间误差定向。</param>
    /// <param name="componentVelocities">三个速度分量及其不确定度预算。</param>
    public static Covariance2D ComputeCovariance(
        double elapsedSeconds,
        DriftScenario scenario,
        TargetProfile profile,
        (double East, double North) meanVelocityEnu,
        IReadOnlyList<VelocityComponentBudget> componentVelocities)
    {
        var opt = scenario.Options;
        double ee = 0, en = 0, nn = 0;

        // 1) 锚点初始定位协方差
        if (scenario.InitialCovarianceEnu is { } c0)
        {
            ee += c0[0, 0];
            en += c0[0, 1];
            nn += c0[1, 1];
        }
        else
        {
            var sigma0 = scenario.AnchorPositionSigmaM ?? opt.DefaultPositionSigmaM;
            ee += sigma0 * sigma0;
            nn += sigma0 * sigma0;
        }

        var t = Math.Max(0, elapsedSeconds);

        // 2) 锚点时间误差 → 沿平均漂移方向
        var timeSigmaMin = scenario.AnchorTimeSigmaMin ?? opt.DefaultIncidentTimeSigmaMin;
        if (timeSigmaMin > 0 && t > 0)
        {
            var sigmaT = timeSigmaMin * 60.0; // 秒
            var (vBearing, vMag) = GeoMath.EnuToBearing(meanVelocityEnu.East, meanVelocityEnu.North);
            if (vMag > opt.MinSpeedMps)
            {
                var along = sigmaT * vMag; // 米（1σ）
                var (ae, an) = GeoMath.BearingToEnu(vBearing, along);
                // 协方差贡献 = along² * u uᵀ
                ee += ae * ae;
                en += ae * an;
                nn += an * an;
            }
        }

        // 3) 速度参数不确定度 → T²·Cov(v)
        if (t > 0)
        {
            double cve = 0, cvn = 0, cven = 0;
            foreach (var comp in componentVelocities)
            {
                // 速度矢量 v = s·u(θ)；速度协方差 = σs² u uᵀ + (s·σθ)² u⊥ u⊥ᵀ
                var (ue, un) = GeoMath.BearingToEnu(comp.BearingDeg, 1.0);
                var (pe, pn) = GeoMath.BearingToEnu(GeoMath.NormalizeBearing(comp.BearingDeg + 90), 1.0);
                var sigmaCross = comp.SpeedMps * GeoMath.ToRadians(comp.DirectionStdDeg);
                var wAlong = comp.SpeedStdMps * comp.SpeedStdMps;
                var wCross = sigmaCross * sigmaCross;
                cve += wAlong * ue * ue + wCross * pe * pe;
                cvn += wAlong * un * un + wCross * pn * pn;
                cven += wAlong * ue * un + wCross * pe * pn;
            }
            var t2 = t * t;
            ee += t2 * cve;
            en += t2 * cven;
            nn += t2 * cvn;
        }

        // 4) 湍流扩散（各向同性）
        var diffusionVar = 2.0 * opt.DiffusionCoefficientM2PerS * t;
        ee += diffusionVar;
        nn += diffusionVar;

        return new Covariance2D(ee, en, nn);
    }

    /// <summary>由协方差构造指定置信度的椭圆。</summary>
    public static ConfidenceEllipse BuildEllipse(GeoPoint center, Covariance2D cov, double confidence)
    {
        var (lambdaMajor, lambdaMinor, bearing) = cov.Eigen();
        var chi2 = -2.0 * Math.Log(1.0 - confidence);
        return new ConfidenceEllipse
        {
            Center = center,
            Confidence = confidence,
            ChiSquare = chi2,
            SemiMajorM = Math.Sqrt(chi2 * lambdaMajor),
            SemiMinorM = Math.Sqrt(chi2 * lambdaMinor),
            OrientationDeg = bearing,
        };
    }
}

/// <summary>
/// 一个漂移速度分量（风致漂移/风生流/海流）的名义矢量与不确定度预算。
/// </summary>
public sealed record VelocityComponentBudget(
    string Name,
    double BearingDeg,
    double SpeedMps,
    double SpeedStdMps,
    double DirectionStdDeg);
