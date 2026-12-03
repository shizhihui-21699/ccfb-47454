using System.Globalization;
using System.Text.Json.Nodes;
using SARDrift.Core.Drift;
using SARDrift.Core.Fusion;
using SARDrift.Core.Geo;
using SARDrift.Core.Search;

namespace SARDrift.Core.Agent;

/// <summary>工具参数宽容解析辅助：兼容驼峰/平铺/嵌套/字符串坐标。</summary>
internal static class Args
{
    public static string? Str(JsonObject a, params string[] names)
    {
        foreach (var n in names)
        {
            if (a.TryGetPropertyValue(n, out var v) && v is JsonNode node)
            {
                if (node is JsonValue jv && jv.TryGetValue<string>(out var s)) return s;
                return node.ToJsonString();
            }
        }
        return null;
    }

    public static double? Num(JsonObject a, params string[] names)
    {
        foreach (var n in names)
        {
            if (a.TryGetPropertyValue(n, out var v) && v is JsonNode node)
            {
                if (node is JsonValue jv)
                {
                    if (jv.TryGetValue<double>(out var d)) return d;
                    if (jv.TryGetValue<int>(out var i)) return i;
                    if (jv.TryGetValue<string>(out var s) &&
                        double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var ds))
                        return ds;
                }
            }
        }
        return null;
    }

    public static bool? Bool(JsonObject a, string name) =>
        a.TryGetPropertyValue(name, out var v) && v is JsonValue jv && jv.TryGetValue<bool>(out var b) ? b : null;

    /// <summary>解析坐标：嵌套 {latitude,longitude}/{lat,lon}、[lat,lon]、"lat,lon" 或中文文本。</summary>
    public static GeoPoint? Point(JsonObject a, params string[] names)
    {
        foreach (var n in names)
        {
            if (!a.TryGetPropertyValue(n, out var v) || v is not JsonNode node) continue;

            if (node is JsonObject obj)
            {
                var lat = Num(obj, "latitude", "lat", "Latitude", "y");
                var lon = Num(obj, "longitude", "lon", "lng", "Longitude", "x");
                if (lat is { } la && lon is { } lo)
                {
                    var p = new GeoPoint(la, lo);
                    if (p.IsValid) return p;
                }
            }
            if (node is JsonArray arr && arr.Count >= 2)
            {
                var lat = arr[0]?.GetValue<double>();
                var lon = arr[1]?.GetValue<double>();
                if (lat is { } la && lon is { } lo)
                {
                    var p = new GeoPoint(la, lo);
                    if (p.IsValid) return p;
                }
            }
            if (node is JsonValue jv && jv.TryGetValue<string>(out var s))
            {
                if (CoordinateParser.TryParse(s, out var p1)) return p1;
                var parts = s.Split(',', '，');
                if (parts.Length >= 2 &&
                    double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var la) &&
                    double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var lo))
                {
                    var p2 = new GeoPoint(la, lo);
                    if (p2.IsValid) return p2;
                }
            }
        }
        return null;
    }

    public static DateTimeOffset? Time(JsonObject a, params string[] names)
    {
        var s = Str(a, names);
        if (string.IsNullOrWhiteSpace(s)) return null;
        if (DateTimeOffset.TryParse(s, CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var dto))
            return dto.ToOffset(TimeSpan.FromHours(8)); // 值班中心采用北京时间
        return ChineseTimeParser.TryParse(s, DateTimeOffset.Now);
    }

    public static JsonObject? Obj(JsonObject a, string name) =>
        a.TryGetPropertyValue(name, out var v) && v is JsonObject o ? o : null;

    public static JsonArray? Array(JsonObject a, string name) =>
        a.TryGetPropertyValue(name, out var v) && v is JsonArray arr ? arr : null;
}

/// <summary>
/// 漂移助手暴露给模型的工具集：<c>list_target_types</c>、<c>calculate_drift</c>、
/// <c>merge_sighting</c>、<c>plan_search</c>、<c>get_case</c>。
/// 工具是纯 C# 实现，全部本地执行，不访问网络。
/// </summary>
public sealed class DriftToolset
{
    public CaseSession Session { get; }

    public DriftToolset(CaseSession session) => Session = session;

    public IReadOnlyList<ITool> Tools => new ITool[]
    {
        new ListTargetTypesTool(Session),
        new CalculateDriftTool(Session),
        new MergeSightingTool(Session),
        new PlanSearchTool(Session),
        new GetCaseTool(Session),
    };

    // ---------- 结果 DTO 映射 ----------

    internal static object PointDto(GeoPoint p) => new { lat = Math.Round(p.Latitude, 6), lon = Math.Round(p.Longitude, 6), text = p.ToDmsChinese() };

    internal static object EllipseDto(ConfidenceEllipse e) => new
    {
        center = PointDto(e.Center),
        confidence = e.Confidence,
        chiSquare = Math.Round(e.ChiSquare, 3),
        semiMajorM = Math.Round(e.SemiMajorM, 1),
        semiMinorM = Math.Round(e.SemiMinorM, 1),
        orientationDeg = Math.Round(e.OrientationDeg, 1),
        areaKm2 = Math.Round(e.AreaKm2, 2),
        equivalentRadiusM = Math.Round(e.EquivalentRadiusM, 1),
        polygon = e.ToPolygon(72).Select(PointDto).ToArray(),
    };

    internal static object DriftDto(DriftResult r)
    {
        var comps = r.ComponentBudgets();
        return new
        {
            caseId = r.Scenario.CaseId,
            target = new { code = r.Profile.Kind.ToString(), name = r.Profile.DisplayName,
                leewayFactor = r.Profile.LeewayFactor, leewayAngleDeg = r.Profile.LeewayAngleDeg },
            anchor = new
            {
                position = PointDto(r.Scenario.AnchorPosition),
                time = r.Scenario.AnchorTime.ToString("yyyy-MM-dd HH:mm:ss zzz", CultureInfo.InvariantCulture),
            },
            incidentTime = (r.Scenario.IncidentTime ?? r.Scenario.AnchorTime)
                .ToString("yyyy-MM-dd HH:mm:ss zzz", CultureInfo.InvariantCulture),
            evaluationTime = r.Scenario.EvaluationTime.ToString("yyyy-MM-dd HH:mm:ss zzz", CultureInfo.InvariantCulture),
            durationHours = Math.Round(r.Scenario.DurationSeconds / 3600.0, 2),
            environment = new
            {
                windDirectionFromDeg = r.Scenario.Wind.DirectionFromDeg,
                windDirectionToDeg = Math.Round(r.Scenario.Wind.DirectionToDeg, 1),
                windSpeedMps = r.Scenario.Wind.SpeedMps,
                oceanCurrent = r.Scenario.Current.Get(r.Scenario.AnchorPosition, r.Scenario.AnchorTime) is { } c
                    ? new { directionTowardDeg = c.DirectionTowardDeg, speedMps = c.SpeedMps } : null,
            },
            components = comps.Select(c => new
            {
                name = c.Name,
                bearingDeg = Math.Round(c.BearingDeg, 1),
                speedMps = Math.Round(c.SpeedMps, 3),
            }).ToArray(),
            meanDrift = new
            {
                speedMps = Math.Round(r.MeanSpeedMps, 3),
                bearingDeg = Math.Round(GeoMath.EnuToBearing(r.MeanVelocityEnu.East, r.MeanVelocityEnu.North).BearingDeg, 1),
                trackLengthKm = Math.Round(r.TrackLengthM / 1000.0, 2),
            },
            endpoint = PointDto(r.Endpoint),
            searchArea = EllipseDto(r.SearchEllipse),
            trackHourly = r.Track
                .Where((_, i) => i % Math.Max(1, (r.Track.Count / 12)) == 0 || i == r.Track.Count - 1)
                .Select(t => new
                {
                    time = t.Time.ToString("HH:mm", CultureInfo.InvariantCulture),
                    elapsedHours = Math.Round(t.ElapsedHours, 2),
                    position = PointDto(t.Position),
                    driftSpeedMps = Math.Round(
                        Math.Sqrt(t.TotalVelocity.East * t.TotalVelocity.East + t.TotalVelocity.North * t.TotalVelocity.North), 3),
                    sigmaMajorM = Math.Round(t.SigmaMajorM, 0),
                    ellipseMajor95M = Math.Round(t.EllipseMajorM, 0),
                }).ToArray(),
            note = "搜索区为置信椭圆多边形；不确定度随漂移时长按初始定位+时间误差+参数误差T²+扩散√T合成。",
        };
    }
}

internal sealed class ListTargetTypesTool(CaseSession session) : ITool
{
    public string Name => "list_target_types";
    public string Description => "列出三类遇险目标（落水人员/救生筏/小渔船）的风致漂移系数、偏转角与不确定度参数。";
    public string JsonSchema => """{"type":"object","properties":{}}""";
    public Task<object?> InvokeAsync(JsonObject arguments, CancellationToken ct = default)
    {
        object? result = session.Profiles.All.Select(p => new
        {
            code = p.Kind.ToString(),
            name = p.DisplayName,
            leewayFactor = p.LeewayFactor,
            leewayAngleDeg = p.LeewayAngleDeg,
            leewayAngleStdDeg = p.LeewayAngleStdDeg,
            leewayFactorStd = p.LeewayFactorStd,
            typicalPositionSigmaM = p.TypicalTargetSigmaM,
            notes = p.Notes,
        }).ToArray();
        return Task.FromResult<object?>(result);
    }
}

internal sealed class CalculateDriftTool(CaseSession session) : ITool
{
    public string Name => "calculate_drift";
    public string Description =>
        "根据目标类型、落水时间、最后已知位置与风/海流条件，积分计算漂移轨迹与随时间扩大的不确定度，划定置信搜索区。";
    public string JsonSchema => """
    {
      "type": "object",
      "required": ["target", "incidentTime", "lastKnownPosition"],
      "properties": {
        "target": {"type": "string", "description": "落水人员|救生筏|小渔船 或 PersonInWater|LifeRaft|SmallFishingBoat"},
        "incidentTime": {"type": "string", "description": "ISO8601 时间或中文时间"},
        "evaluationTime": {"type": "string"},
        "lastKnownPosition": {"description": "{lat,lon} 或 'lat,lon' 或中文坐标文本"},
        "positionSigmaM": {"type": "number"},
        "incidentTimeSigmaMin": {"type": "number"},
        "wind": {"type": "object", "properties": {"directionFromDeg": {"type":"number"}, "speedMps": {"type":"number"}, "directionStdDeg":{"type":"number"}, "speedStdMps":{"type":"number"}}},
        "windDirectionFromDeg": {"type": "number"},
        "windSpeedMps": {"type": "number"},
        "current": {"type": "object", "properties": {"directionTowardDeg": {"type":"number"}, "speedMps": {"type":"number"}, "directionStdDeg":{"type":"number"}, "speedStdMps":{"type":"number"}}},
        "currentDirectionTowardDeg": {"type": "number"},
        "currentSpeedMps": {"type": "number"}
      }
    }
    """;

    public Task<object?> InvokeAsync(JsonObject a, CancellationToken ct = default)
    {
        var kind = TargetProfileTable.ParseKind(Args.Str(a, "target", "targetType", "kind"))
                   ?? throw new ArgumentException("无法识别目标类型（应为 落水人员/救生筏/小渔船）。");
        var incident = Args.Time(a, "incidentTime", "fallTime", "time")
                       ?? throw new ArgumentException("缺少或无法解析落水时间。");
        var pos = Args.Point(a, "lastKnownPosition", "position", "location", "lkp")
                  ?? throw new ArgumentException("缺少或无法解析最后已知位置。");
        var eval = Args.Time(a, "evaluationTime", "now") ?? session.Now;

        var wind = ParseWind(a) ?? new WindObservation(0, 8);
        var current = ParseCurrent(a) ?? new CurrentObservation(90, 0.3);

        var profile = session.Profiles.Get(kind);
        var sigma0 = Args.Num(a, "positionSigmaM", "positionSigma") ?? profile.TypicalTargetSigmaM;
        var timeSigmaMin = Args.Num(a, "incidentTimeSigmaMin", "timeSigmaMin") ?? 15.0;

        var scenario = new DriftScenario
        {
            CaseId = session.CaseId,
            Target = kind,
            AnchorPosition = pos,
            AnchorTime = incident,
            IncidentTime = incident,
            EvaluationTime = eval,
            Wind = wind,
            Current = new ConstantCurrentProvider(current),
            Options = session.Options,
            AnchorPositionSigmaM = sigma0,
            AnchorTimeSigmaMin = timeSigmaMin,
        };

        var result = session.Engine.Calculate(scenario);
        session.RememberDrift(result);
        session.Wind = wind;
        session.Current = current;
        session.DatumSigmaM = sigma0;
        session.HasReliableFix = false;

        return Task.FromResult<object?>(new
        {
            ok = true,
            tool = Name,
            summary = $"已完成 {profile.DisplayName} 漂移推算：{incident:MM-dd HH:mm} 至 {eval:HH:mm}（{result.Scenario.DurationSeconds / 3600.0:F1}h），" +
                      $"合成漂移 {result.MeanSpeedMps:F2} m/s、方位 {GeoMath.EnuToBearing(result.MeanVelocityEnu.East, result.MeanVelocityEnu.North).BearingDeg:F0}°，" +
                      $"终点 {result.Endpoint.ToDmsChinese()}；95% 搜索区长半轴 {result.SearchEllipse.SemiMajorM:F0}m、面积 {result.SearchAreaKm2:F1} km²。",
            drift = DriftToolset.DriftDto(result),
        });
    }

    private static WindObservation? ParseWind(JsonObject a)
    {
        var wo = Args.Obj(a, "wind");
        var dir = wo is not null ? Args.Num(wo, "directionFromDeg", "directionFrom") : null;
        var spd = wo is not null ? Args.Num(wo, "speedMps", "speed") : null;
        dir ??= Args.Num(a, "windDirectionFromDeg", "windDirFrom", "windDirection");
        spd ??= Args.Num(a, "windSpeedMps", "windSpeed");
        if (dir is null && spd is null) return null;
        var dirStd = wo is not null ? Args.Num(wo, "directionStdDeg") : null;
        var spdStd = wo is not null ? Args.Num(wo, "speedStdMps") : null;
        return new WindObservation(dir ?? 0, spd ?? 8, dirStd ?? 10, spdStd ?? 1.5);
    }

    private static CurrentObservation? ParseCurrent(JsonObject a)
    {
        var co = Args.Obj(a, "current");
        var dir = co is not null ? Args.Num(co, "directionTowardDeg", "directionTo") : null;
        var spd = co is not null ? Args.Num(co, "speedMps", "speed") : null;
        dir ??= Args.Num(a, "currentDirectionTowardDeg", "currentDirTo", "currentDirection");
        spd ??= Args.Num(a, "currentSpeedMps", "currentSpeed");
        if (dir is null && spd is null) return null;
        var dirStd = co is not null ? Args.Num(co, "directionStdDeg") : null;
        var spdStd = co is not null ? Args.Num(co, "speedStdMps") : null;
        return new CurrentObservation(dir ?? 90, spd ?? 0.3, dirStd ?? 15, spdStd ?? 0.05);
    }
}

internal sealed class MergeSightingTool(CaseSession session) : ITool
{
    public string Name => "merge_sighting";
    public string Description => "把一份陆续收到的目击报告与当前漂移推算做 Kalman 合并修正（含离群拒绝），并以目击点为新基点重新推算搜索区。";
    public string JsonSchema => """
    {
      "type": "object",
      "required": ["time", "position"],
      "properties": {
        "id": {"type":"string"},
        "time": {"type":"string"},
        "position": {"description":"{lat,lon} 或 'lat,lon' 或中文坐标"},
        "quality": {"type":"string","description":"Precise|Radar|AirVisual|ConfirmedVisual|Visual|DistantSuspect"},
        "positionSigmaM": {"type":"number"},
        "source": {"type":"string"},
        "note": {"type":"string"}
      }
    }
    """;

    public Task<object?> InvokeAsync(JsonObject a, CancellationToken ct = default)
    {
        if (session.LatestDrift is null)
            throw new InvalidOperationException("尚未进行漂移推算，请先调用 calculate_drift。");

        var time = Args.Time(a, "time", "sightingTime", "reportTime") ?? session.Now;
        var pos = Args.Point(a, "position", "location")
                  ?? throw new ArgumentException("缺少目击位置。");
        var qualityStr = Args.Str(a, "quality", "qualityLabel") ?? "Visual";
        var quality = Enum.TryParse<SightingQuality>(qualityStr, ignoreCase: true, out var q)
            ? q : SightingQuality.Visual;
        var sigma = Args.Num(a, "positionSigmaM", "sigmaM");
        var id = Args.Str(a, "id") ?? $"S{session.Reports.Count + 1:D2}";

        var report = new SightingReport
        {
            Id = id,
            Time = time,
            Position = pos,
            Quality = quality,
            PositionSigmaM = sigma,
            Source = Args.Str(a, "source"),
            Note = Args.Str(a, "note"),
        };

        var fusion = session.Fusion.Fuse(session.LatestDrift, report, session.Now);
        session.RememberFusion(fusion, report);

        return Task.FromResult<object?>(new
        {
            ok = fusion.Status == FusionStatus.Accepted,
            tool = Name,
            status = fusion.Status.ToString(),
            message = fusion.Message,
            report = new { id = report.Id, time = report.Time.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture),
                position = DriftToolset.PointDto(report.Position), quality = report.Quality.ToString(),
                qualityLabel = report.QualityLabel, sigmaM = report.EffectiveSigmaM, source = report.Source },
            mahalanobisSquared = Math.Round(fusion.MahalanobisSquared, 3),
            gateThreshold = fusion.GateThreshold,
            predictedPosition = DriftToolset.PointDto(fusion.PredictedPosition),
            correctedPosition = DriftToolset.PointDto(fusion.CorrectedPosition),
            correctedSigmaMajorM = Math.Round(fusion.CorrectedSigmaMajorM, 1),
            updatedDrift = fusion.Recomputed is { } r ? DriftToolset.DriftDto(r) : null,
        });
    }
}

internal sealed class PlanSearchTool(CaseSession session) : ITool
{
    public string Name => "plan_search";
    public string Description => "按可用船机的扫海宽度计算航迹间距，构建并比较扩展方形与扇形搜寻方案，给出推荐。";
    public string JsonSchema => """
    {
      "type": "object",
      "required": ["assets"],
      "properties": {
        "pattern": {"type":"string","description":"auto|expanding-square|sector|扩展方形|扇形"},
        "radiusOverrideM": {"type":"number"},
        "coverageFactor": {"type":"number"},
        "availableWindowHours": {"type":"number"},
        "assets": {"type":"array","items":{
          "type":"object","required":["name","sweepWidthM","speedKnots"],
          "properties":{
            "name":{"type":"string"},"kind":{"type":"string"},
            "sweepWidthM":{"type":"number"},"speedKnots":{"type":"number"},
            "enduranceHours":{"type":"number"},"turnOverheadSecondsPerLeg":{"type":"number"}
          }}}
      }
    }
    """;

    public Task<object?> InvokeAsync(JsonObject a, CancellationToken ct = default)
    {
        if (session.LatestDrift is null)
            throw new InvalidOperationException("尚未进行漂移推算，无法规划搜索区。");

        var assets = ParseAssets(Args.Array(a, "assets"));
        if (assets.Count == 0)
            throw new ArgumentException("缺少可用船机 assets（至少需要 name/sweepWidthM/speedKnots）。");

        var d = session.LatestDrift;
        var radius = Args.Num(a, "radiusOverrideM", "radiusM") ?? d.SearchEllipse.SemiMajorM;
        var area = new SearchAreaSpec
        {
            Center = d.SearchEllipse.Center,
            RadiusM = radius,
            AreaKm2 = d.SearchAreaKm2,
            DatumSigmaM = session.DatumSigmaM,
            HasReliableFix = session.HasReliableFix,
            Source = session.LatestFusion?.Status == FusionStatus.Accepted
                ? $"目击融合修正后 {session.LatestFusion.Report.Time:HH:mm} 基点"
                : "漂移推算 95% 置信椭圆",
        };

        var opt = new PlanningOptions
        {
            CoverageFactor = Args.Num(a, "coverageFactor") ?? 0.75,
            AvailableWindowHours = Args.Num(a, "availableWindowHours"),
        };
        var forced = Args.Str(a, "pattern", "mode");
        var plan = session.Planner.Plan(area, assets, opt, forced);
        session.RememberPlan(plan);

        return Task.FromResult<object?>(PlanDto(plan));
    }

    internal static object PlanDto(SearchPlan plan) => new
    {
        ok = true,
        tool = "plan_search",
        decision = plan.DecisionSummary,
        recommendedPattern = plan.RecommendedPatternCode,
        area = new
        {
            center = DriftToolset.PointDto(plan.Area.Center),
            radiusM = Math.Round(plan.Area.RadiusM, 1),
            areaKm2 = Math.Round(plan.Area.AreaKm2, 2),
            datumSigmaM = Math.Round(plan.Area.DatumSigmaM, 1),
            hasReliableFix = plan.Area.HasReliableFix,
            source = plan.Area.Source,
        },
        parameters = new { coverageFactor = plan.Parameters.CoverageFactor },
        options = plan.Options.Select(o => new
        {
            asset = new { name = o.Asset.Name, kind = o.Asset.Kind, kindLabel = o.Asset.KindLabel,
                sweepWidthM = o.Asset.SweepWidthM, speedKnots = o.Asset.SpeedKnots,
                enduranceHours = o.Asset.EnduranceHours },
            patternCode = o.Pattern.PatternCode,
            patternName = o.Pattern.PatternName,
            trackSpacingM = Math.Round(o.Pattern.TrackSpacingM, 1),
            legCount = o.Pattern.Legs.Count,
            totalTrackKm = Math.Round(o.Pattern.TotalTrackLengthM / 1000.0, 2),
            sweptAreaKm2 = Math.Round(o.Pattern.SweptAreaKm2, 1),
            durationHours = Math.Round(o.DurationHours, 2),
            feasible = o.Feasible,
            infeasibleReason = o.InfeasibleReason,
            suitability = Math.Round(o.SuitabilityScore, 2),
            rankScore = Math.Round(o.RankScore, 2),
            rationale = o.RecommendationReason,
            isRecommended = ReferenceEquals(o, plan.Recommended),
            legs = ReferenceEquals(o, plan.Recommended)
                ? o.Pattern.Legs.Select(l => new
                {
                    index = l.Index,
                    role = l.Role,
                    headingDeg = Math.Round(l.HeadingDeg, 1),
                    lengthM = Math.Round(l.LengthM, 0),
                    start = DriftToolset.PointDto(l.Start),
                    end = DriftToolset.PointDto(l.End),
                }).ToArray()
                : null,
        }).ToArray(),
    };

    private static List<SweepAsset> ParseAssets(JsonArray? arr)
    {
        var list = new List<SweepAsset>();
        if (arr is null) return list;
        foreach (var item in arr)
        {
            if (item is not JsonObject o) continue;
            var width = Args.Num(o, "sweepWidthM", "sweepWidth", "w")
                        ?? throw new ArgumentException("船机缺少 sweepWidthM（扫海宽度）。");
            var kn = Args.Num(o, "speedKnots", "speed", "speedKn") ?? 10;
            list.Add(new SweepAsset
            {
                Name = Args.Str(o, "name") ?? $"平台{list.Count + 1}",
                Kind = Args.Str(o, "kind") ?? "ship",
                SweepWidthM = width,
                SpeedKnots = kn,
                EnduranceHours = Args.Num(o, "enduranceHours", "endurance"),
                TurnOverheadSecondsPerLeg = Args.Num(o, "turnOverheadSecondsPerLeg") ?? 20,
            });
        }
        return list;
    }
}

internal sealed class GetCaseTool(CaseSession session) : ITool
{
    public string Name => "get_case";
    public string Description => "查询当前案例状态（最新推算/融合/方案摘要与已收目击数）。";
    public string JsonSchema => """{"type":"object","properties":{}}""";
    public Task<object?> InvokeAsync(JsonObject arguments, CancellationToken ct = default) =>
        Task.FromResult<object?>(new
        {
            caseId = session.CaseId,
            now = session.Now.ToString("yyyy-MM-dd HH:mm zzz", CultureInfo.InvariantCulture),
            target = session.Target?.ToString(),
            reportCount = session.Reports.Count,
            acceptedReports = session.Reports.Count,
            hasDrift = session.LatestDrift is not null,
            latestAreaKm2 = session.LatestDrift?.SearchAreaKm2,
            latestRadiusM = session.LatestDrift?.SearchEllipse.SemiMajorM,
            hasPlan = session.LatestPlan is not null,
            recommendedPattern = session.LatestPlan?.RecommendedPatternCode,
        });
}
