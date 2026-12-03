using SARDrift.Core.Drift;
using SARDrift.Core.Fusion;
using SARDrift.Core.Geo;
using SARDrift.Core.Search;

namespace SARDrift.Core.Agent;

/// <summary>
/// 一个搜救案例的有状态会话：保存最新推算结果、目击记录、融合结果与搜寻方案，
/// 供工具在多轮“口述 → 工具调用 → 修正 → 再规划”之间共享。
/// </summary>
public sealed class CaseSession
{
    public string CaseId { get; set; } = "SAR-CASE-0001";

    /// <summary>当前计划/裁决参考时刻（演示可注入固定时钟）。</summary>
    public DateTimeOffset Now { get; set; } = DateTimeOffset.Now;

    public DriftModelOptions Options { get; } = new();
    public TargetProfileTable Profiles { get; } = new();
    public DriftEngine Engine { get; }
    public SightingFusion Fusion { get; }
    public PatternPlanner Planner { get; } = new();

    public TargetKind? Target { get; set; }
    public WindObservation? Wind { get; set; }
    public CurrentObservation? Current { get; set; }

    /// <summary>当前锚点（最新 LKP 或融合目击点）。</summary>
    public GeoPoint? AnchorPosition { get; set; }
    public DateTimeOffset? AnchorTime { get; set; }
    /// <summary>原始落水时间。</summary>
    public DateTimeOffset? IncidentTime { get; set; }
    /// <summary>当前基点定位 1σ（米），随融合更新。</summary>
    public double DatumSigmaM { get; set; } = 800;
    /// <summary>是否已有高置信可靠修正点。</summary>
    public bool HasReliableFix { get; set; }

    public DriftResult? LatestDrift { get; set; }
    public FusionResult? LatestFusion { get; set; }
    public SearchPlan? LatestPlan { get; set; }

    public List<SightingReport> Reports { get; } = new();
    public List<FusionResult> FusionHistory { get; } = new();
    public List<DriftResult> DriftHistory { get; } = new();
    public List<SearchPlan> PlanHistory { get; } = new();
    public List<string> TurnTranscript { get; } = new();

    public CaseSession(string? caseId = null, DateTimeOffset? now = null,
        TargetProfileTable? profiles = null, DriftModelOptions? options = null)
    {
        if (caseId is not null) CaseId = caseId;
        if (now is { } n) Now = n;
        if (profiles is { } p) { /* 表由 Engine 持有；此处仅保留默认 */ }
        if (options is { } o) { /* Options 为 init 记录，替换需在构造前；演示用默认 */ }
        Engine = new DriftEngine(profiles);
        Fusion = new SightingFusion(Engine);
    }

    /// <summary>登记一次新的推算结果。</summary>
    public void RememberDrift(DriftResult result)
    {
        LatestDrift = result;
        DriftHistory.Add(result);
        Target = result.Scenario.Target;
        AnchorPosition = result.Scenario.AnchorPosition;
        AnchorTime = result.Scenario.AnchorTime;
        IncidentTime = result.Scenario.IncidentTime ?? result.Scenario.AnchorTime;
    }

    /// <summary>登记一次融合结果；接受时把重新推算结果设为最新。</summary>
    public void RememberFusion(FusionResult fusion, SightingReport report)
    {
        LatestFusion = fusion;
        Reports.Add(report);
        FusionHistory.Add(fusion);
        if (fusion.Status == FusionStatus.Accepted && fusion.Recomputed is { } r)
        {
            RememberDrift(r);
            DatumSigmaM = fusion.CorrectedSigmaMajorM;
            HasReliableFix = report.Quality is SightingQuality.Precise
                or SightingQuality.Radar or SightingQuality.AirVisual
                or SightingQuality.ConfirmedVisual && fusion.CorrectedSigmaMajorM < 1500;
        }
    }

    public void RememberPlan(SearchPlan plan)
    {
        LatestPlan = plan;
        PlanHistory.Add(plan);
    }
}
