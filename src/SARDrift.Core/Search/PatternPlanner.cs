namespace SARDrift.Core.Search;

using SARDrift.Core.Geo;

/// <summary>待搜索区域描述（来自漂移推算/目击融合）。</summary>
public sealed record SearchAreaSpec
{
    public required GeoPoint Center { get; init; }
    /// <summary>保守覆盖半径（米，一般取 95% 置信椭圆长半轴）。</summary>
    public required double RadiusM { get; init; }
    /// <summary>区域面积（平方公里）。</summary>
    public double AreaKm2 { get; init; }
    /// <summary>基点定位 1σ 不确定度（米）：决定扇形是否适用。</summary>
    public double DatumSigmaM { get; init; }
    /// <summary>是否存在高置信度新近目击/精确定位（扇形适用的强信号）。</summary>
    public bool HasReliableFix { get; init; }
    /// <summary>区域来源说明（如“漂移 95% 置信椭圆”“09:20 直升机确认点修正后”）。</summary>
    public string Source { get; init; } = "";
}

/// <summary>一个“平台 × 模式”的候选方案评估。</summary>
public sealed record PatternOption
{
    public required SweepAsset Asset { get; init; }
    public required SearchPattern Pattern { get; init; }
    /// <summary>估算任务时长（小时）。</summary>
    public required double DurationHours { get; init; }
    /// <summary>是否在续航/时间窗内可行。</summary>
    public required bool Feasible { get; init; }
    /// <summary>不可行原因（可行时为 null）。</summary>
    public string? InfeasibleReason { get; init; }
    /// <summary>模式适配评分（0–1，越高越符合当前区域/基点特征）。</summary>
    public required double SuitabilityScore { get; init; }
    /// <summary>综合排名分（越高越优）。</summary>
    public required double RankScore { get; init; }
    public required string RecommendationReason { get; init; }
}

/// <summary>规划结果：全部候选 + 推荐方案。</summary>
public sealed record SearchPlan
{
    public required SearchAreaSpec Area { get; init; }
    public required IReadOnlyList<PatternOption> Options { get; init; }
    public PatternOption? Recommended { get; init; }
    /// <summary>推荐模式代码（ExpandingSquare/Sector）；无可行方案时为 null。</summary>
    public string? RecommendedPatternCode { get; init; }
    /// <summary>给协调员的中文决策说明。</summary>
    public required string DecisionSummary { get; init; }
    /// <summary>规划参数（覆盖系数、最大任务时长等）。</summary>
    public required PlanningOptions Parameters { get; init; }
}

/// <summary>规划参数。</summary>
public sealed record PlanningOptions
{
    /// <summary>覆盖系数 c：航迹间距 S = c × 扫海宽度 W（IAMSAR 常用 0.5–0.9，默认 0.75）。</summary>
    public double CoverageFactor { get; init; } = 0.75;
    /// <summary>单次任务可用时间窗（小时）；null 时用各平台续航。</summary>
    public double? AvailableWindowHours { get; init; }
    /// <summary>续航利用率上限（留余量），默认 0.9。</summary>
    public double EnduranceUtilization { get; init; } = 0.9;

    /// <summary>扇形模式适用的最大区域半径（米），默认 8 km。</summary>
    public double SectorMaxRadiusM { get; init; } = 8_000;
    /// <summary>扇形模式适用的最大基点 1σ（米），默认 1500。</summary>
    public double SectorMaxDatumSigmaM { get; init; } = 1_500;
}

/// <summary>
/// 搜寻方式规划器：对每艘/架可用船机，按其扫海宽度计算航迹间距，
/// 分别构建扩展方形与扇形方案，评估时长/可行性/模式适配性，
/// 按“先满足时间窗与续航，再按区域特征选模式，最后比效率”的规则给出推荐。
/// </summary>
public sealed class PatternPlanner
{
    /// <summary>为区域与可用力量生成全部候选并给出推荐。</summary>
    public SearchPlan Plan(
        SearchAreaSpec area,
        IReadOnlyList<SweepAsset> assets,
        PlanningOptions? options = null,
        string? forcedPattern = null)
    {
        var opt = options ?? new PlanningOptions();
        var optionsList = new List<PatternOption>();
        var forced = string.IsNullOrWhiteSpace(forcedPattern) ||
                     forcedPattern is "auto" or "自动" or "默认"
            ? null
            : forcedPattern;

        foreach (var asset in assets)
        {
            var spacing = asset.SweepWidthM * opt.CoverageFactor;

            var es = ExpandingSquareBuilder.Build(
                area.Center, area.RadiusM, asset.SweepWidthM, opt.CoverageFactor, spacing);
            es.TargetAreaKm2 = area.AreaKm2 > 0 ? area.AreaKm2 : GeoMath.PolygonAreaM2(
                es.Legs.SelectMany(l => new[] { l.Start, l.End }).Distinct().ToList()) / 1e6;

            var sector = SectorSearchBuilder.Build(
                area.Center, area.RadiusM, asset.SweepWidthM, opt.CoverageFactor, spacing);
            sector.TargetAreaKm2 = area.AreaKm2;

            optionsList.Add(Evaluate(asset, es, area, opt, PatternCode.ExpandingSquare));
            optionsList.Add(Evaluate(asset, sector, area, opt, PatternCode.Sector));
        }

        // 强制模式（协调员指定）
        IEnumerable<PatternOption> ranked;
        if (forced is not null)
        {
            var wantEs = forced is "es" or "expanding" or "expanding-square" or "ExpandingSquare"
                         || forced.Contains("扩展方形", StringComparison.Ordinal)
                         || forced.Contains("方形", StringComparison.Ordinal) && !forced.Contains("扇形", StringComparison.Ordinal);
            var code = wantEs ? PatternCode.ExpandingSquare : PatternCode.Sector;
            ranked = optionsList
                .Where(o => o.Pattern.PatternCode == code)
                .OrderByDescending(o => o.Feasible)
                .ThenBy(o => o.DurationHours);
        }
        else
        {
            ranked = optionsList
                .OrderByDescending(o => o.RankScore);
        }

        var rankedList = ranked.ToList();
        var recommended = rankedList.FirstOrDefault(o => o.Feasible) ?? rankedList.FirstOrDefault();

        var summary = BuildDecisionSummary(area, rankedList, recommended, opt, forced);

        return new SearchPlan
        {
            Area = area,
            Options = rankedList,
            Recommended = recommended,
            RecommendedPatternCode = recommended?.Pattern.PatternCode,
            DecisionSummary = summary,
            Parameters = opt,
        };
    }

    private static PatternOption Evaluate(
        SweepAsset asset, SearchPattern pattern, SearchAreaSpec area,
        PlanningOptions opt, string code)
    {
        var duration = pattern.EstimatedDurationHours(asset);

        double? timeLimit = opt.AvailableWindowHours;
        if (asset.EnduranceHours is { } e)
        {
            var endLimit = e * opt.EnduranceUtilization;
            timeLimit = timeLimit.HasValue ? Math.Min(timeLimit.Value, endLimit) : endLimit;
        }

        var feasible = timeLimit is null || duration <= timeLimit.Value;
        string? reason = null;
        if (!feasible && timeLimit is { } limit)
            reason = $"估算任务时长 {duration:F1}h 超过可用时限 {limit:F1}h（扫宽 {asset.SweepWidthM:F0}m、" +
                     $"航迹间距 {pattern.TrackSpacingM:F0}m、航迹总长 {pattern.TotalTrackLengthM / 1000:F0}km）。";

        var suitability = Suitability(code, area);
        // 排名分：可行性优先（不可行大幅扣分），适配性次之，时长越短越好（每小时扣 0.05）
        var rank = (feasible ? 100 : 0) + suitability * 40 - duration * 0.05;

        var rationale = BuildRationale(code, asset, pattern, area, suitability, feasible);

        return new PatternOption
        {
            Asset = asset,
            Pattern = pattern,
            DurationHours = duration,
            Feasible = feasible,
            InfeasibleReason = reason,
            SuitabilityScore = suitability,
            RankScore = rank,
            RecommendationReason = rationale,
        };
    }

    /// <summary>模式对当前区域/基点特征的适配度（0–1）。</summary>
    private static double Suitability(string code, SearchAreaSpec area)
    {
        if (code == PatternCode.Sector)
        {
            // 基点越准、区域越小越适合扇形
            var radiusScore = 1.0 - Math.Clamp(area.RadiusM / 12_000.0, 0, 1);       // 8km 内较好
            var sigmaScore = 1.0 - Math.Clamp(area.DatumSigmaM / 3_000.0, 0, 1);     // 1.5km 内较好
            var fixBonus = area.HasReliableFix ? 0.25 : 0.0;
            return Math.Clamp(0.45 * radiusScore + 0.35 * sigmaScore + fixBonus, 0.05, 1.0);
        }
        else
        {
            // 区域越大、基点越不确定，扩展方形越合适
            var radiusScore = Math.Clamp(area.RadiusM / 10_000.0, 0, 1);
            var sigmaScore = Math.Clamp(area.DatumSigmaM / 2_000.0, 0, 1);
            var noFixBonus = area.HasReliableFix ? 0.0 : 0.2;
            return Math.Clamp(0.5 * radiusScore + 0.3 * sigmaScore + noFixBonus, 0.1, 1.0);
        }
    }

    private static string BuildRationale(
        string code, SweepAsset asset, SearchPattern p, SearchAreaSpec area,
        double suitability, bool feasible)
    {
        var patternWhy = code == PatternCode.Sector
            ? $"扇形辐射航迹围绕可靠基点展开，外缘角间距按扫宽 {asset.SweepWidthM:F0}m 反算，" +
              $"适合半径 {area.RadiusM / 1000:F1}km、基点σ≈{area.DatumSigmaM:F0}m 的小而准区域"
            : $"扩展方形螺旋按航迹间距 {p.TrackSpacingM:F0}m（=扫宽×覆盖系数）外扩，" +
              $"对半径 {area.RadiusM / 1000:F1}km、基点σ≈{area.DatumSigmaM:F0}m 的面状不确定区覆盖稳妥";
        var feas = feasible ? $"预计 {p.EstimatedDurationHours(asset):F1} 小时可完成" : "但单平台时长不足";
        return $"{asset.Name}（{asset.KindLabel}，W={asset.SweepWidthM:F0}m，{asset.SpeedKnots:F0}节）：" +
               $"{patternWhy}；航迹总长 {p.TotalTrackLengthM / 1000:F0}km，{feas}，适配度 {suitability:F2}。";
    }

    private static string BuildDecisionSummary(
        SearchAreaSpec area, IReadOnlyList<PatternOption> ranked,
        PatternOption? recommended, PlanningOptions opt, string? forced)
    {
        if (recommended is null)
            return "没有可用船机方案。";

        if (!recommended.Feasible)
        {
            return $"现有船机按扫海宽度 W 计算航迹间距（S=W×{opt.CoverageFactor:F2}）后，" +
                   $"两种模式均无法在时限内覆盖半径 {area.RadiusM / 1000:F1}km 的搜索区：" +
                   $"{recommended.InfeasibleReason?.TrimEnd('。', '.')}。建议增派大扫宽航空器、多船分带并行，或按目击修正缩小区域。";
        }

        var top = recommended;
        var alt = ranked.FirstOrDefault(o => !ReferenceEquals(o, top) && o.Feasible &&
                                             o.Pattern.PatternCode != top.Pattern.PatternCode);
        var modeLogic = top.Pattern.PatternCode == PatternCode.Sector
            ? "当前存在高置信基点（最新目击/精确定位）且区域半径较小，扇形搜寻单位航迹覆盖效率最高"
            : "当前基点不确定度较大、搜索区为漂移置信面，扩展方形的螺旋航迹对不确定区覆盖最稳妥";

        var sb = new System.Text.StringBuilder();
        sb.Append($"推荐【{top.Pattern.PatternName}】由 {top.Asset.Name} 执行：{modeLogic}。");
        sb.Append($"按其扫海宽度 {top.Asset.SweepWidthM:F0}m 取航迹间距 {top.Pattern.TrackSpacingM:F0}m，" +
                  $"共 {top.Pattern.Legs.Count} 个航段、总航程 {top.Pattern.TotalTrackLengthM / 1000:F1}km，" +
                  $"预计 {top.DurationHours:F1} 小时完成。");
        if (alt is not null)
            sb.Append($" 备选：{alt.Pattern.PatternName}（{alt.Asset.Name}，约 {alt.DurationHours:F1}h）。");
        if (!string.IsNullOrWhiteSpace(forced))
            sb.Append("（协调员已指定模式，按指定模式排序。）");
        return sb.ToString();
    }

    private static class PatternCode
    {
        public const string ExpandingSquare = "ExpandingSquare";
        public const string Sector = "Sector";
    }
}
