using System.Text.Json.Nodes;
using SARDrift.Core.Agent;
using SARDrift.Core.Drift;
using SARDrift.Core.Fusion;
using SARDrift.Core.Geo;
using SARDrift.Core.Search;

namespace SARDrift.Core.Reporting;

/// <summary>把案例结果导出为 GeoJSON FeatureCollection，可直接导入海图/ GIS 或值班系统。</summary>
public static class GeoJsonWriter
{
    public static string Build(
        CaseSnapshot snapshot,
        SearchPlan? plan = null)
    {
        var fc = new JsonObject { ["type"] = "FeatureCollection" };
        var features = new JsonArray();

        // 起点/LKP
        AddPoint(features, snapshot.AnchorPosition, "最后已知位置/初始锚点",
            new { kind = snapshot.TargetName, time = snapshot.IncidentTime?.ToString("yyyy-MM-dd HH:mm") });

        // 漂移轨迹
        if (snapshot.Drift is { } d)
        {
            var line = new JsonObject
            {
                ["type"] = "Feature",
                ["properties"] = new JsonObject
                {
                    ["name"] = "漂移推算轨迹",
                    ["target"] = d.Profile.DisplayName,
                    ["meanSpeedMps"] = Math.Round(d.MeanSpeedMps, 3),
                },
                ["geometry"] = new JsonObject
                {
                    ["type"] = "LineString",
                    ["coordinates"] = new JsonArray(d.Track.Select(t =>
                        new JsonArray(Math.Round(t.Position.Longitude, 6), Math.Round(t.Position.Latitude, 6))).ToArray()),
                },
            };
            features.Add(line);

            AddPolygon(features, d.SearchPolygon, $"漂移搜索区（{d.Scenario.Options.Confidence * 100:F0}%置信椭圆）",
                new { areaKm2 = Math.Round(d.SearchAreaKm2, 2), semiMajorM = Math.Round(d.SearchEllipse.SemiMajorM, 0) });

            AddPoint(features, d.Endpoint, "推算当前位置（均值终点）",
                new { radius95M = Math.Round(d.SearchEllipse.SemiMajorM, 0) });
        }

        // 目击报告
        foreach (var r in snapshot.Reports)
        {
            AddPoint(features, r.Position, $"目击报告 {r.Id}（{r.QualityLabel}）",
                new { time = r.Time.ToString("yyyy-MM-dd HH:mm"), source = r.Source ?? "", sigmaM = r.EffectiveSigmaM });
        }

        // 融合后区域
        if (snapshot.Fusion is { Status: FusionStatus.Accepted, Recomputed: { } rf })
        {
            AddPoint(features, rf.SearchEllipse.Center, "目击修正后基点",
                new { sigmaMajorM = Math.Round(snapshot.Fusion.CorrectedSigmaMajorM, 0) });
            AddPolygon(features, rf.SearchPolygon, "目击融合修正后搜索区（95%）",
                new { areaKm2 = Math.Round(rf.SearchAreaKm2, 2) });
        }

        // 推荐搜寻方案航迹
        var recommended = plan?.Recommended;
        var pattern = recommended?.Pattern;
        if (pattern is not null)
        {
            var coords = new JsonArray();
            var wp = pattern.Waypoints;
            foreach (var p in wp)
                coords.Add(new JsonArray(Math.Round(p.Longitude, 6), Math.Round(p.Latitude, 6)));
            features.Add(new JsonObject
            {
                ["type"] = "Feature",
                ["properties"] = new JsonObject
                {
                    ["name"] = $"推荐{pattern.PatternName}（{recommended!.Asset.Name}）",
                    ["pattern"] = pattern.PatternCode,
                    ["asset"] = recommended.Asset.Name,
                    ["spacingM"] = Math.Round(pattern.TrackSpacingM, 1),
                    ["totalTrackKm"] = Math.Round(pattern.TotalTrackLengthM / 1000, 2),
                    ["durationHours"] = Math.Round(recommended.DurationHours, 2),
                },
                ["geometry"] = new JsonObject { ["type"] = "LineString", ["coordinates"] = coords },
            });

            AddPoint(features, pattern.Datum, $"{pattern.PatternName}基点",
                new { pattern = pattern.PatternCode });
        }

        fc["features"] = features;
        return fc.ToJsonString(AppJson.Options);
    }

    private static void AddPoint(JsonArray features, GeoPoint p, string name, object? props)
    {
        features.Add(new JsonObject
        {
            ["type"] = "Feature",
            ["properties"] = AppJson.ToNode(new { name, @class = "point", props }),
            ["geometry"] = new JsonObject
            {
                ["type"] = "Point",
                ["coordinates"] = new JsonArray(Math.Round(p.Longitude, 6), Math.Round(p.Latitude, 6)),
            },
        });
    }

    private static void AddPolygon(JsonArray features, IReadOnlyList<GeoPoint> polygon, string name, object? props)
    {
        var ring = new JsonArray();
        foreach (var p in polygon)
            ring.Add(new JsonArray(Math.Round(p.Longitude, 6), Math.Round(p.Latitude, 6)));
        // 闭合
        var first = polygon[0];
        ring.Add(new JsonArray(Math.Round(first.Longitude, 6), Math.Round(first.Latitude, 6)));

        features.Add(new JsonObject
        {
            ["type"] = "Feature",
            ["properties"] = AppJson.ToNode(new { name, @class = "search-area", props }),
            ["geometry"] = new JsonObject
            {
                ["type"] = "Polygon",
                ["coordinates"] = new JsonArray(ring),
            },
        });
    }
}

/// <summary>导出 GeoJSON 所需的案例快照（避免 Reporting 依赖 Agent 会话的具体类型）。</summary>
public sealed record CaseSnapshot
{
    public required GeoPoint AnchorPosition { get; init; }
    public string? TargetName { get; init; }
    public DateTimeOffset? IncidentTime { get; init; }
    public DriftResult? Drift { get; init; }
    public IReadOnlyList<SightingReport> Reports { get; init; } = Array.Empty<SightingReport>();
    public FusionResult? Fusion { get; init; }
}
