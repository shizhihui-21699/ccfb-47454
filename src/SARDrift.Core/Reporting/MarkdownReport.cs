using System.Text;
using SARDrift.Core.Agent;
using SARDrift.Core.Drift;
using SARDrift.Core.Fusion;
using SARDrift.Core.Geo;
using SARDrift.Core.Search;

namespace SARDrift.Core.Reporting;

/// <summary>三类目标在同一环境下的对比行（用于说明系数/偏转角差异）。</summary>
public sealed record TargetComparisonRow(
    string TargetName,
    double LeewayFactor,
    double LeewayAngleDeg,
    double LeewaySpeedMps,
    double DriftBearingDeg,
    string EndpointText,
    double MeanSpeedMps,
    double AreaKm2,
    double Radius95M);

/// <summary>生成值班用 Markdown 漂移推算报告（离线、可归档）。</summary>
public static class MarkdownReport
{
    public static string Build(
        CaseSession session,
        IReadOnlyList<string> CoordinatorUtterances,
        IReadOnlyList<string> ModelReplies,
        IReadOnlyList<ToolInvocationRecord> toolLog,
        IReadOnlyList<TargetComparisonRow> comparison)
    {
        var sb = new StringBuilder();
        sb.AppendLine("# 海上搜救漂移推算辅助报告");
        sb.AppendLine();
        sb.AppendLine($"- 案例编号：{session.CaseId}");
        sb.AppendLine($"- 生成时刻（模拟值班时钟）：{session.Now:yyyy-MM-dd HH:mm zzz}");
        sb.AppendLine($"- 运行模式：全离线；语言模型应答由本地替身 `StubLocalModel` 提供（可替换内网 Ollama 本地模型）");
        sb.AppendLine($"- 计算引擎：SARDrift.Core.DriftEngine（时间步长 {session.Options.StepSeconds / 60:F0} min，" +
                      $"置信度 {session.Options.Confidence * 100:F0}%，扩散系数 K={session.Options.DiffusionCoefficientM2PerS} m²/s）");
        sb.AppendLine();

        // 1. 案情口述
        sb.AppendLine("## 1. 协调员口述记录");
        sb.AppendLine();
        for (var i = 0; i < CoordinatorUtterances.Count; i++)
        {
            sb.AppendLine($"**口述 {i + 1}：** {CoordinatorUtterances[i]}");
            sb.AppendLine();
            if (i < ModelReplies.Count)
            {
                sb.AppendLine($"> 助手应答（本地模型）：");
                sb.AppendLine(">");
                foreach (var line in ModelReplies[i].Replace("\r", "").Split('\n'))
                    sb.AppendLine($"> {line}");
                sb.AppendLine();
            }
        }

        // 2. 目标参数对比
        sb.AppendLine("## 2. 三类遇险目标风致漂移参数差异");
        sb.AppendLine();
        sb.AppendLine("| 目标类型 | 风致漂移系数 | 名义偏转角 | 风致漂移速度(风速10m/s) | 95%搜索区面积 | 95%长半轴 |");
        sb.AppendLine("|---|---:|---:|---:|---:|---:|");
        foreach (var row in comparison)
        {
            sb.AppendLine($"| {row.TargetName} | {row.LeewayFactor:F3} | {row.LeewayAngleDeg:F0}° | " +
                          $"{row.LeewaySpeedMps:F2} m/s | {row.AreaKm2:F1} km² | {row.Radius95M:F0} m |");
        }
        sb.AppendLine();
        sb.AppendLine("> 系数与偏转角为 IAMSAR/USCG 漂移资料量级的离线默认值，正式值班应由本辖区漂移标定数据替换 `TargetProfileTable`。");
        sb.AppendLine();

        // 3. 最终推算
        var d = session.LatestDrift;
        if (d is not null)
        {
            sb.AppendLine("## 3. 漂移推算与搜索区（最新状态）");
            sb.AppendLine();
            sb.AppendLine($"- 目标：**{d.Profile.DisplayName}**（系数 {d.Profile.LeewayFactor}，偏转角 {d.Profile.LeewayAngleDeg}°±{d.Profile.LeewayAngleStdDeg}°）");
            sb.AppendLine($"- 锚点：{d.Scenario.AnchorPosition.ToDmsChinese()}（{d.Scenario.AnchorTime:yyyy-MM-dd HH:mm}）");
            sb.AppendLine($"- 推算截止：{d.Scenario.EvaluationTime:yyyy-MM-dd HH:mm}，时长 {d.Scenario.DurationSeconds / 3600:F2} h");
            sb.AppendLine($"- 风：来向 {d.Scenario.Wind.DirectionFromDeg:F0}°，风速 {d.Scenario.Wind.SpeedMps:F1} m/s（去向 {d.Scenario.Wind.DirectionToDeg:F0}°）");
            var cur = d.Scenario.Current.Get(d.Scenario.AnchorPosition, d.Scenario.AnchorTime);
            if (cur is not null)
                sb.AppendLine($"- 海流：流向 {cur.DirectionTowardDeg:F0}°（去向），流速 {cur.SpeedMps:F2} m/s；" +
                              $"风生流按系数 {session.Options.WindDrivenCurrentFactor}、右偏 {session.Options.EkmanDeflectionDeg:F0}° 叠加");
            sb.AppendLine($"- 合成平均漂移：{d.MeanSpeedMps:F2} m/s，方位 " +
                          $"{GeoMath.EnuToBearing(d.MeanVelocityEnu.East, d.MeanVelocityEnu.North).BearingDeg:F0}°，轨迹长 {d.TrackLengthM / 1000:F1} km");
            sb.AppendLine($"- 均值终点：{d.Endpoint.ToDmsChinese()}");
            sb.AppendLine();
            sb.AppendLine("### 不确定度随漂移时长增长");
            sb.AppendLine();
            sb.AppendLine("| 时刻 | 已漂(h) | 纬度 | 经度 | 合成速度(m/s) | 长轴1σ(m) | 95%长半轴(m) |");
            sb.AppendLine("|---|---:|---:|---:|---:|---:|---:|");
            foreach (var t in d.Track)
            {
                if (Math.Abs(t.ElapsedHours % 1.0) > 0.01 && t != d.Track[^1]) continue; // 每小时+末点
                sb.AppendLine($"| {t.Time:HH:mm} | {t.ElapsedHours:F2} | {t.Position.Latitude:F5} | {t.Position.Longitude:F5} | " +
                              $"{Math.Sqrt(t.TotalVelocity.East * t.TotalVelocity.East + t.TotalVelocity.North * t.TotalVelocity.North):F2} | " +
                              $"{t.SigmaMajorM:F0} | {t.EllipseMajorM:F0} |");
            }
            sb.AppendLine();
            sb.AppendLine($"**搜索区：{d.Scenario.Options.Confidence * 100:F0}% 置信椭圆，长半轴 {d.SearchEllipse.SemiMajorM:F0} m、" +
                          $"短半轴 {d.SearchEllipse.SemiMinorM:F0} m、长轴方位 {d.SearchEllipse.OrientationDeg:F0}°、" +
                          $"面积 {d.SearchAreaKm2:F1} km²。** 多边形坐标见 `output/search-case.geojson`。");
            sb.AppendLine();
        }

        // 4. 目击融合
        sb.AppendLine("## 4. 目击报告合并修正");
        sb.AppendLine();
        if (session.Reports.Count == 0)
        {
            sb.AppendLine("（暂无目击报告）");
        }
        else
        {
            sb.AppendLine("| 编号 | 时间 | 位置 | 来源/质量 | σ(m) | 融合状态 | 马氏d² | 修正后95%长半轴(m) |");
            sb.AppendLine("|---|---|---|---|---:|---|---:|---:|");
            for (var i = 0; i < session.Reports.Count; i++)
            {
                var r = session.Reports[i];
                var f = i < session.FusionHistory.Count ? session.FusionHistory[i] : null;
                var status = f?.Status switch
                {
                    FusionStatus.Accepted => "已采纳并重算",
                    FusionStatus.RejectedOutlier => "离群拒绝",
                    FusionStatus.OutsideWindow => "超出窗口",
                    _ => "已处理",
                };
                var d2 = f is null || double.IsNaN(f.MahalanobisSquared) ? "-" : f.MahalanobisSquared.ToString("F2");
                var radius = f?.Recomputed is { } rf ? rf.SearchEllipse.SemiMajorM.ToString("F0") : "-";
                sb.AppendLine($"| {r.Id} | {r.Time:HH:mm} | {r.Position.Latitude:F5},{r.Position.Longitude:F5} | " +
                              $"{r.Source ?? "-"}/{r.QualityLabel} | {r.EffectiveSigmaM:F0} | {status} | {d2} | {radius} |");
            }
            sb.AppendLine();
            foreach (var f in session.FusionHistory)
                sb.AppendLine($"- {f.Message}");
        }
        sb.AppendLine();

        // 5. 搜寻方案
        var plan = session.LatestPlan;
        if (plan is not null)
        {
            sb.AppendLine("## 5. 搜寻方式选择与方案");
            sb.AppendLine();
            sb.AppendLine(plan.DecisionSummary);
            sb.AppendLine();
            sb.AppendLine("| 平台 | 类别 | 扫宽W(m) | 航速(节) | 模式 | 间距S(m) | 航段 | 航程(km) | 时长(h) | 可行 | 适配 |");
            sb.AppendLine("|---|---|---:|---:|---|---:|---:|---:|---:|:--:|---:|");
            foreach (var o in plan.Options)
            {
                sb.AppendLine($"| {o.Asset.Name} | {o.Asset.KindLabel} | {o.Asset.SweepWidthM:F0} | {o.Asset.SpeedKnots:F0} | " +
                              $"{o.Pattern.PatternName}{(ReferenceEquals(o, plan.Recommended) ? " ★" : "")} | " +
                              $"{o.Pattern.TrackSpacingM:F0} | {o.Pattern.Legs.Count} | {o.Pattern.TotalTrackLengthM / 1000:F1} | " +
                              $"{o.DurationHours:F2} | {(o.Feasible ? "是" : "否")} | {o.SuitabilityScore:F2} |");
            }
            sb.AppendLine();
            if (plan.Recommended is { } rec)
            {
                sb.AppendLine($"### 推荐方案航段（{rec.Pattern.PatternName} / {rec.Asset.Name}）");
                sb.AppendLine();
                sb.AppendLine("| # | 角色 | 航向° | 长度(m) | 起点 | 终点 |");
                sb.AppendLine("|---:|---|---:|---:|---|---|");
                foreach (var l in rec.Pattern.Legs)
                {
                    sb.AppendLine($"| {l.Index} | {l.Role} | {l.HeadingDeg:F0} | {l.LengthM:F0} | " +
                                  $"{l.Start.Latitude:F5},{l.Start.Longitude:F5} | {l.End.Latitude:F5},{l.End.Longitude:F5} |");
                }
                sb.AppendLine();
            }
        }

        // 6. 工具调用留痕
        sb.AppendLine("## 6. 模型工具调用留痕（离线代理审计）");
        sb.AppendLine();
        foreach (var log in toolLog)
        {
            sb.AppendLine($"- `{log.ToolName}`（{log.CallId}）参数：`{Truncate(log.ArgumentsJson, 300)}`");
        }
        sb.AppendLine();
        sb.AppendLine("---");
        sb.AppendLine("*本报告由 SARDrift 漂移推算助手自动生成；参数为经验默认值，实际搜救以现场指挥与本地标定数据为准。*");
        return sb.ToString();
    }

    private static string Truncate(string s, int max) =>
        s.Length <= max ? s : s[..max] + "…";
}
