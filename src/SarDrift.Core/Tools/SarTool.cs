using System.Text.Json;
using System.Text.Json.Serialization;
using SarDrift.Core.Domain;
using SarDrift.Core.Drift;
using SarDrift.Core.Fusion;
using SarDrift.Core.Geo;
using SarDrift.Core.Planning;

namespace SarDrift.Core.Tools;

/// <summary>一次搜救事件的会话状态。</summary>
public sealed class SarSession
{
    public DriftRequest? Incident { get; set; }
    public DriftResult? LastDrift { get; set; }
    public FusedDatum? Fused { get; set; }
    public List<SightingReport> Sightings { get; } = new();
    public List<SearchUnit> Units { get; } = new();
    public DriftOptions Options { get; set; } = DriftOptions.Default;

    /// <summary>当前有效基准点与误差: 有融合结果用融合, 否则用航迹推算。</summary>
    public (GeoPoint Datum, double ErrorNm) CurrentDatum() =>
        Fused is { } f ? (f.Datum, f.ErrorNm)
        : LastDrift is { } d ? (d.DatumCenter, d.SearchRadiusNm)
        : throw new InvalidOperationException("尚未建立事件, 无法确定基准点");
}

/// <summary>
/// 漂移计算工具集: 模型(或本地替身)以 JSON 参数调用的确定性工具。
/// 对应真实部署中的 MCP/函数调用接口, 全部计算在值班网本地完成。
/// </summary>
public sealed class SarTool
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new JsonStringEnumConverter() },
    };

    public SarSession Session { get; } = new();

    /// <summary>建立事件并完成一次漂移推算, 划定初始搜索区。</summary>
    public string ComputeDrift(JsonElement args)
    {
        var req = new DriftRequest(
            LastKnownPosition: new GeoPoint(args.GetProperty("lat").GetDouble(), args.GetProperty("lon").GetDouble()),
            LastKnownTime: args.GetProperty("lkpTime").GetDateTimeOffset(),
            TargetTime: args.GetProperty("targetTime").GetDateTimeOffset(),
            Target: Enum.Parse<DistressTargetType>(args.GetProperty("target").GetString()!, ignoreCase: true),
            Wind: new WindInput(args.GetProperty("windFromDeg").GetDouble(), args.GetProperty("windKnots").GetDouble()),
            Current: new CurrentInput(
                args.TryGetProperty("currentSetDeg", out var cs) ? cs.GetDouble() : 0,
                args.TryGetProperty("currentDriftKnots", out var cd) ? cd.GetDouble() : 0),
            PositionErrorNm: args.TryGetProperty("positionErrorNm", out var pe) ? pe.GetDouble() : 0.5,
            TimeErrorHours: args.TryGetProperty("timeErrorHours", out var te) ? te.GetDouble() : 0.25,
            Options: Session.Options);

        Session.Incident = req;
        Session.LastDrift = DriftCalculator.Compute(req);
        Session.Fused = null; // 新推算使旧融合失效, 目击报告保留待重新融合
        var r = Session.LastDrift;

        return Json(new
        {
            目标类型 = LeewayTable.For(req.Target).DisplayName,
            漂移时长小时 = Math.Round(r.DurationHours, 2),
            海流 = Desc(r.SeaCurrentKnots, "节"),
            风生流 = Desc(r.WindCurrentKnots, "节"),
            风致漂移 = Desc(r.LeewayVelocityKnots, "节"),
            左偏分支 = Branch(r.LeftBranch),
            右偏分支 = Branch(r.RightBranch),
            基准点 = r.DatumCenter.ToString(),
            搜索半径海里 = Math.Round(r.SearchRadiusNm, 2),
        });
    }

    /// <summary>录入一条目击报告并与既有推算合并修正。</summary>
    public string AddSighting(JsonElement args)
    {
        EnsureIncident();
        var sighting = new SightingReport(
            new GeoPoint(args.GetProperty("lat").GetDouble(), args.GetProperty("lon").GetDouble()),
            args.GetProperty("time").GetDateTimeOffset(),
            args.TryGetProperty("reliability", out var rel) ? rel.GetDouble() : 0.7,
            args.TryGetProperty("positionErrorNm", out var pe) ? pe.GetDouble() : 0.3,
            args.TryGetProperty("source", out var src) ? src.GetString() ?? "" : "");
        Session.Sightings.Add(sighting);

        var inc = Session.Incident!;
        var at = args.TryGetProperty("fuseAt", out var fa) ? fa.GetDateTimeOffset() : inc.TargetTime;
        var dr = Session.LastDrift!;
        Session.Fused = DatumFuser.Fuse(
            Session.Sightings, at, inc.Target, inc.Wind, inc.Current,
            dr.DatumCenter, dr.SearchRadiusNm, Session.Options);

        var f = Session.Fused;
        return Json(new
        {
            已收录目击 = Session.Sightings.Count,
            融合基准点 = f.Datum.ToString(),
            融合误差海里 = Math.Round(f.ErrorNm, 2),
            相对航迹推算修正 = $"东 {f.CorrectionFromDeadReckoning.East:F2} / 北 {f.CorrectionFromDeadReckoning.North:F2} 海里",
            各目击权重 = f.Contributions.Select(c => new
            {
                来源 = c.Report.Source,
                权重 = Math.Round(c.Weight, 3),
                正推误差海里 = Math.Round(c.ProjectedErrorNm, 2),
            }),
        });
    }

    /// <summary>登记可用船机(扫海宽度与航速)。</summary>
    public string RegisterUnits(JsonElement args)
    {
        Session.Units.Clear();
        foreach (var u in args.GetProperty("units").EnumerateArray())
        {
            Session.Units.Add(new SearchUnit(
                u.GetProperty("name").GetString()!,
                u.GetProperty("sweepWidthNm").GetDouble(),
                u.GetProperty("speedKnots").GetDouble()));
        }
        return Json(new { 已登记船机 = Session.Units.Select(u => $"{u.Name}(扫海{u.SweepWidthNm}海里/{u.SpeedKnots}节)") });
    }

    /// <summary>按当前基准点与可用船机制定搜寻方案。</summary>
    public string PlanSearch(JsonElement args)
    {
        EnsureIncident();
        if (Session.Units.Count == 0)
            throw new InvalidOperationException("尚未登记可用船机");

        var (datum, err) = Session.CurrentDatum();
        double radius = args.TryGetProperty("radiusNm", out var rr) ? rr.GetDouble() : Math.Max(err, 0.5);
        SearchPatternType? pattern = null;
        if (args.TryGetProperty("pattern", out var pp) && pp.ValueKind == JsonValueKind.String)
            pattern = Enum.Parse<SearchPatternType>(pp.GetString()!, ignoreCase: true);

        var plan = SearchPlanner.Plan(new SearchPlanRequest(
            datum, radius, Session.Units,
            CoverageFactor: args.TryGetProperty("coverageFactor", out var cf) ? cf.GetDouble() : 1.0,
            FirstLegHeadingDeg: args.TryGetProperty("firstLegHeadingDeg", out var fh) ? fh.GetDouble() : 0,
            Pattern: pattern));

        return Json(new
        {
            搜寻方式 = plan.Pattern == SearchPatternType.ExpandingSquare ? "扩展方形" : "扇形",
            选择理由 = plan.Rationale,
            扫海间距海里 = Math.Round(plan.TrackSpacingNm, 2),
            总航程海里 = Math.Round(plan.TotalTrackNm, 1),
            预计完成小时 = Math.Round(plan.EstimatedHours, 1),
            航段 = plan.Legs,
            航点 = plan.Waypoints.Select(w => w.ToString()),
        });
    }

    /// <summary>当前事件状态摘要。</summary>
    public string GetStatus()
    {
        if (Session.Incident is null)
            return Json(new { 状态 = "尚无事件" });
        var (datum, err) = Session.CurrentDatum();
        return Json(new
        {
            落水时刻 = Session.Incident!.LastKnownTime.ToString("yyyy-MM-dd HH:mm"),
            推算至 = Session.Incident.TargetTime.ToString("yyyy-MM-dd HH:mm"),
            当前基准点 = datum.ToString(),
            误差海里 = Math.Round(err, 2),
            目击报告数 = Session.Sightings.Count,
            已登记船机 = Session.Units.Count,
        });
    }

    private void EnsureIncident()
    {
        if (Session.Incident is null || Session.LastDrift is null)
            throw new InvalidOperationException("尚未建立事件, 请先完成漂移推算");
    }

    private static object Branch(DriftSolution s) => new
    {
        基准点 = s.Datum.ToString(),
        漂移距离海里 = Math.Round(s.DriftDistanceNm, 2),
        总或然误差海里 = Math.Round(s.TotalErrorNm, 2),
    };

    private static string Desc(Vec2 v, string unit) => $"{v.Magnitude:F2} {unit} @ {v.HeadingDeg:F0}°";

    private static string Json(object o) => JsonSerializer.Serialize(o, JsonOpts);
}
