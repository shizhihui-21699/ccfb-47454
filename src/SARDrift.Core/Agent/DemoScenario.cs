using System.Text;
using SARDrift.Core.Drift;
using SARDrift.Core.Fusion;
using SARDrift.Core.Geo;
using SARDrift.Core.Reporting;
using SARDrift.Core.Search;

namespace SARDrift.Core.Agent;

/// <summary>
/// 开箱演示：一个完整的舟山外海小渔船遇险案例，包含
/// 口述案情 → 漂移工具划定搜索区 → 船机力量规划扩展方形 →
/// 两份目击报告陆续到达并融合修正 → 链式触发扇形搜寻规划 → 导出报告/GeoJSON。
/// 所有时刻与坐标固定/由同一引擎生成，保证离线可复现。
/// </summary>
public static class DemoScenario
{
    public static readonly DateTimeOffset FixedNow =
        new(2026, 12, 4, 10, 0, 0, TimeSpan.FromHours(8));

    public static readonly GeoPoint Lkp = new(30.208333, 122.755556); // 北纬30°12′30″ 东经122°45′20″
    public static readonly DateTimeOffset Incident =
        new(2026, 12, 4, 6, 5, 0, TimeSpan.FromHours(8));

    public static readonly WindObservation DemoWind =
        new(DirectionFromDeg: 10, SpeedMps: 10.5, DirectionStdDeg: 10, SpeedStdMps: 1.5);

    public static readonly CurrentObservation DemoCurrent =
        new(DirectionTowardDeg: 132, SpeedMps: 0.45, DirectionStdDeg: 15, SpeedStdMps: 0.05);

    public static readonly IReadOnlyList<SweepAsset> DemoAssets = new[]
    {
        new SweepAsset { Name = "海巡1201轮", Kind = "ship", SweepWidthM = 220, SpeedKnots = 14, EnduranceHours = 12 },
        new SweepAsset { Name = "救助直升机B-7312", Kind = "helicopter", SweepWidthM = 1200, SpeedKnots = 110, EnduranceHours = 3.5, TurnOverheadSecondsPerLeg = 15 },
        new SweepAsset { Name = "闽连渔6688", Kind = "ship", SweepWidthM = 150, SpeedKnots = 9, EnduranceHours = 8 },
    };

    private static readonly Encoding Utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

    public sealed record DemoRunResult(
        CaseSession Session,
        IReadOnlyList<string> Utterances,
        IReadOnlyList<string> Replies,
        IReadOnlyList<ToolInvocationRecord> ToolLog,
        IReadOnlyList<TargetComparisonRow> Comparison,
        string OutputDir,
        IReadOnlyList<string> WrittenFiles);

    public static async Task<DemoRunResult> RunAsync(string outputDir, Action<string>? emit = null)
    {
        Directory.CreateDirectory(outputDir);

        var session = new CaseSession("SAR-20261204-047454", FixedNow);
        var stub = new StubLocalModel { Now = FixedNow };
        var toolset = new DriftToolset(session);
        var assistant = new DriftAssistant(stub, toolset.Tools);

        // 先用同一套参数算基线，按预测位置生成带小偏差的目击坐标，
        // 使“报告—推算”融合故事在数值上自洽（真实系统中坐标来自报告本身）。
        var baselineScenario = new Drift.DriftScenario
        {
            CaseId = session.CaseId,
            Target = TargetKind.SmallFishingBoat,
            AnchorPosition = Lkp,
            AnchorTime = Incident,
            IncidentTime = Incident,
            EvaluationTime = FixedNow,
            Wind = DemoWind,
            Current = new ConstantCurrentProvider(DemoCurrent),
            Options = session.Options,
            AnchorPositionSigmaM = 1000,
            AnchorTimeSigmaMin = 15,
        };
        var baseline = session.Engine.Calculate(baselineScenario);

        var s1Time = new DateTimeOffset(2026, 12, 4, 8, 40, 0, TimeSpan.FromHours(8));
        var s2Time = new DateTimeOffset(2026, 12, 4, 9, 20, 0, TimeSpan.FromHours(8));
        var s1Pred = baseline.PredictionAt(s1Time).Position;
        var s2Pred = baseline.PredictionAt(s2Time).Position;
        var s1Pos = GeoMath.OffsetEnu(s1Pred, 220, -180);
        var s2Pos = GeoMath.OffsetEnu(s2Pred, 130, 90);

        var u1 =
            "指挥中心，我是值班协调员。一艘闽连渔字号小渔船在舟山外海遇险，船上3人，" +
            $"落水（遇险）时间是12月4日早上6点05分，最后已知位置是{Lkp.ToDmsChinese()}。" +
            "现在是上午10点整，请立刻调用漂移计算工具划定搜索区。" +
            "现场气象：风向10度（北偏东），风速约10.5米每秒；海流流向132度，流速0.45米每秒。";

        var u2 =
            "目前可用船机力量：海巡1201轮，扫海宽度220米，航速14节，续航12小时；" +
            "救助直升机B-7312，扫海宽度1200米，航速110节，续航3.5小时；" +
            "附近渔船闽连渔6688，扫海宽度150米，航速9节，8小时续航。请按扫海宽度安排搜寻方式。";

        var u3 =
            $"刚收到目击报告S01：{s1Time.Hour:D2}时{s1Time.Minute:D2}分，商船“浙普渔运”轮在 {s1Pos.ToDmsChinese()} " +
            "附近发现一艘小渔船，船上有人挥手，目标特征与遇险渔船一致，报告可信度较高，" +
            "请立即把目击报告与漂移推算合并修正。";

        var u4 =
            $"又收到目击报告S02：{s2Time.Hour:D2}时{s2Time.Minute:D2}分，救助直升机B-7312在 {s2Pos.ToDmsChinese()} " +
            "上空确认发现目标小渔船，直升机定位误差约100米。" +
            "请合并这份报告修正推算，并按最新搜索区确定扇形搜寻方案。";

        var utterances = new[] { u1, u2, u3, u4 };
        var replies = new List<string>();

        for (var i = 0; i < utterances.Length; i++)
        {
            emit?.Invoke($"\n===== 协调员口述 {i + 1} =====\n{utterances[i]}");
            var reply = await assistant.HandleAsync(utterances[i]);
            replies.Add(reply);
            emit?.Invoke($"\n----- 助手（本地替身模型）答复 {i + 1} -----\n{reply}");
        }

        // 三类目标同环境对比
        var comparison = BuildComparison(session, baselineScenario);

        // 导出产物
        var written = new List<string>();
        var geoJson = GeoJsonWriter.Build(
            new CaseSnapshot
            {
                AnchorPosition = session.AnchorPosition ?? Lkp,
                TargetName = session.Target?.ToString(),
                IncidentTime = session.IncidentTime,
                Drift = session.LatestDrift,
                Reports = session.Reports,
                Fusion = session.LatestFusion,
            },
            session.LatestPlan);
        var geoPath = Path.Combine(outputDir, "search-case.geojson");
        await File.WriteAllTextAsync(geoPath, geoJson, Utf8NoBom);
        written.Add(geoPath);

        var md = MarkdownReport.Build(session, utterances, replies, assistant.InvocationLog, comparison);
        var mdPath = Path.Combine(outputDir, "漂移推算报告.md");
        await File.WriteAllTextAsync(mdPath, md, Utf8NoBom);
        written.Add(mdPath);

        var trace = new
        {
            caseId = session.CaseId,
            clock = FixedNow,
            utterances,
            replies,
            toolCalls = assistant.InvocationLog,
            comparison,
            finalState = new
            {
                target = session.Target?.ToString(),
                latestAreaKm2 = session.LatestDrift?.SearchAreaKm2,
                latestRadius95M = session.LatestDrift?.SearchEllipse.SemiMajorM,
                reportCount = session.Reports.Count,
                recommendedPattern = session.LatestPlan?.RecommendedPatternCode,
                recommendedAsset = session.LatestPlan?.Recommended?.Asset.Name,
            },
        };
        var tracePath = Path.Combine(outputDir, "agent-trace.json");
        await File.WriteAllTextAsync(tracePath, AppJson.Serialize(trace), Utf8NoBom);
        written.Add(tracePath);

        return new DemoRunResult(session, utterances, replies, assistant.InvocationLog,
            comparison, outputDir, written);
    }

    private static IReadOnlyList<TargetComparisonRow> BuildComparison(CaseSession session, DriftScenario baseScenario)
    {
        var rows = new List<TargetComparisonRow>();
        foreach (var kind in Enum.GetValues<TargetKind>())
        {
            var profile = session.Profiles.Get(kind);
            var scenario = baseScenario with { Target = kind };
            var r = session.Engine.Calculate(scenario);
            var (brg, _) = GeoMath.EnuToBearing(r.MeanVelocityEnu.East, r.MeanVelocityEnu.North);
            rows.Add(new TargetComparisonRow(
                profile.DisplayName,
                profile.LeewayFactor,
                profile.LeewayAngleDeg,
                profile.LeewaySpeed(DemoWind.SpeedMps),
                brg,
                r.Endpoint.ToDmsChinese(),
                r.MeanSpeedMps,
                Math.Round(r.SearchAreaKm2, 2),
                Math.Round(r.SearchEllipse.SemiMajorM, 0)));
        }
        return rows;
    }
}
