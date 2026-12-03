using System.Text;
using System.Text.Json.Nodes;

namespace SARDrift.Core.Agent;

/// <summary>
/// 本地替身模型的“应答生成”：把工具返回的结构化结果组织成协调员可读的中文报告。
/// 真实本地大模型会基于同一 JSON 结果生成自然语言；替身用确定性模板保证离线、
/// 可复现、可测试。
/// </summary>
public static class AnswerComposer
{
    public static string Compose(JsonObject result)
    {
        // 工具执行异常时编排层返回错误信封：优先如实呈报，避免替身答复崩溃
        if (result["ok"]?.GetValue<bool>() == false && result["error"] is JsonNode err)
            return $"【工具调用失败】{result["tool"]?.GetValue<string>()}: {err.GetValue<string>()}";

        var tool = result["tool"]?.GetValue<string>() ?? "";
        return tool switch
        {
            "calculate_drift" => DriftAnswer(result),
            "merge_sighting" => SightingAnswer(result),
            "plan_search" => PlanAnswer(result),
            "list_target_types" => ProfileAnswer(result),
            "get_case" => CaseAnswer(result),
            _ => result.ToJsonString(),
        };
    }

    private static string DriftAnswer(JsonObject r)
    {
        var sb = new StringBuilder();
        var drift = r["drift"]!.AsObject();
        var target = drift["target"]!.AsObject();
        var env = drift["environment"]!.AsObject();
        var mean = drift["meanDrift"]!.AsObject();
        var area = drift["searchArea"]!.AsObject();

        sb.AppendLine("【漂移推算结果】");
        sb.AppendLine($"目标：{target["name"]}（风致漂移系数 {target["leewayFactor"]}，名义偏转角 {target["leewayAngleDeg"]}°）");
        sb.AppendLine($"时段：{drift["incidentTime"]} → {drift["evaluationTime"]}（共 {drift["durationHours"]} 小时）");
        var anchor = drift["anchor"]!.AsObject();
        sb.AppendLine($"起点（锚点）：{anchor["position"]!["text"]?.GetValue<string>()}");
        sb.AppendLine("环境叠加分量：");
        foreach (var c in drift["components"]!.AsArray())
        {
            var co = c!.AsObject();
            sb.AppendLine($"  · {co["name"]}：方位 {co["bearingDeg"]}°，速度 {co["speedMps"]} m/s");
        }
        sb.AppendLine($"合成漂移：平均 {mean["speedMps"]} m/s、去向 {mean["bearingDeg"]}°，轨迹长 {mean["trackLengthKm"]} km；");
        sb.AppendLine($"推算终点：{drift["endpoint"]!["text"]?.GetValue<string>()}");
        sb.AppendLine();
        sb.AppendLine($"【划定搜索区（{Math.Round(area["confidence"]!.GetValue<double>() * 100)}% 置信椭圆）】");
        sb.AppendLine($"中心：{area["center"]!["text"]?.GetValue<string>()}");
        sb.AppendLine($"长半轴 {area["semiMajorM"]} m / 短半轴 {area["semiMinorM"]} m，长轴方位 {area["orientationDeg"]}°；");
        sb.AppendLine($"面积约 {area["areaKm2"]} km²，等效半径 {area["equivalentRadiusM"]} m。");
        sb.AppendLine();
        sb.AppendLine("【不确定度随时间增长（长轴 1σ / 95% 半轴，米）】");
        sb.AppendLine("  时刻   已漂(h)  位置(北纬/东经)                 漂移速度  σ长轴   95%长轴");
        foreach (var t in drift["trackHourly"]!.AsArray())
        {
            var to = t!.AsObject();
            var pos = to["position"]!.AsObject();
            sb.AppendLine($"  {to["time"],-5}  {to["elapsedHours"],6:F2}  {pos["lat"],-10} {pos["lon"],-10} " +
                          $"{to["driftSpeedMps"],6:F2}   {to["sigmaMajorM"],6:F0}  {to["ellipseMajor95M"],6:F0}");
        }
        sb.AppendLine();
        sb.AppendLine(drift["note"]?.GetValue<string>() ?? "");
        return sb.ToString().TrimEnd();
    }

    private static string SightingAnswer(JsonObject r)
    {
        var sb = new StringBuilder();
        var status = r["status"]?.GetValue<string>() ?? "";
        sb.AppendLine("【目击报告合并修正】");
        sb.AppendLine(r["message"]?.GetValue<string>() ?? "");
        var rep = r["report"]!.AsObject();
        sb.AppendLine($"报告 {rep["id"]}：{rep["time"]} 于 {rep["position"]!["text"]?.GetValue<string>()}，" +
                      $"质量={rep["qualityLabel"]}（σ≈{rep["sigmaM"]}m），来源：{rep["source"]?.GetValue<string>() ?? "未注明"}。");
        sb.AppendLine($"马氏距离 d²={r["mahalanobisSquared"]}（门限 {r["gateThreshold"]}）；" +
                      $"修正点：{r["correctedPosition"]!["text"]?.GetValue<string>()}，" +
                      $"修正后基点长轴 1σ≈{r["correctedSigmaMajorM"]} m。");
        if (status == "Accepted" && r["updatedDrift"] is JsonNode ud)
        {
            var area = ud.AsObject()["searchArea"]!.AsObject();
            sb.AppendLine($"修正后搜索区：{area["areaKm2"]} km²，95% 长半轴 {area["semiMajorM"]} m，" +
                          $"中心 {area["center"]!["text"]?.GetValue<string>()}。");
        }
        else if (status != "Accepted")
        {
            sb.AppendLine("该报告未纳入修正，建议核实来源与坐标后再报。");
        }
        return sb.ToString().TrimEnd();
    }

    private static string PlanAnswer(JsonObject r)
    {
        var sb = new StringBuilder();
        sb.AppendLine("【搜寻方式规划】");
        sb.AppendLine(r["decision"]?.GetValue<string>() ?? "");
        var area = r["area"]!.AsObject();
        sb.AppendLine($"搜索区：半径 {area["radiusM"]} m、面积 {area["areaKm2"]} km²、基点σ≈{area["datumSigmaM"]} m" +
                      $"（可靠基点={area["hasReliableFix"]}），来源：{area["source"]}。");
        sb.AppendLine();
        sb.AppendLine("候选方案对比（按综合排名）：");
        sb.AppendLine("  平台                 模式           扫宽W(m) 间距S(m) 航段 航程(km) 时长(h) 可行 适配");
        foreach (var o in r["options"]!.AsArray())
        {
            var oo = o!.AsObject();
            var a = oo["asset"]!.AsObject();
            var feasible = (bool?)oo["feasible"] == true;
            var recommended = (bool?)oo["isRecommended"] == true;
            var feasibleLabel = feasible ? "是" : "否";
            var star = recommended ? "  ★推荐" : "";
            sb.AppendLine($"  {a["name"],-16} {oo["patternName"],-8} {a["sweepWidthM"],8:F0} " +
                          $"{oo["trackSpacingM"],8:F0} {oo["legCount"],5} {oo["totalTrackKm"],9:F1} " +
                          $"{oo["durationHours"],7:F2} {feasibleLabel,-3} {oo["suitability"],4:F2}{star}");
            if (!feasible && oo["infeasibleReason"] is JsonNode reason)
                sb.AppendLine($"      └ {reason.GetValue<string>()}");
        }

        var rec = r["options"]!.AsArray().Cast<JsonNode?>()
            .FirstOrDefault(o => o!.AsObject()["isRecommended"]?.GetValue<bool>() == true)?.AsObject();
        var legs = rec?["legs"] as JsonArray;
        if (legs is { Count: > 0 })
        {
            sb.AppendLine();
            sb.AppendLine($"推荐方案航点/航段（{rec!["patternName"]}，共 {legs.Count} 段，以下列出前 12 段，完整航点见报告与 GeoJSON）：");
            var shown = 0;
            foreach (var l in legs)
            {
                if (shown++ >= 12)
                {
                    sb.AppendLine($"  …… 其余 {legs.Count - 12} 段省略，详见 output/漂移推算报告.md 与 search-case.geojson");
                    break;
                }
                var lo = l!.AsObject();
                sb.AppendLine($"  {lo["index"],3}. {lo["role"]} | {lo["start"]!["text"]?.GetValue<string>()}" +
                              $" → {lo["end"]!["text"]?.GetValue<string>()}（{lo["lengthM"]}m）");
            }
        }
        return sb.ToString().TrimEnd();
    }

    private static string ProfileAnswer(JsonObject r) =>
        "目标漂移参数表（离线默认，可按本辖区标定覆盖）：\n" + r.ToJsonString();

    private static string CaseAnswer(JsonObject r) =>
        $"案例 {r["caseId"]}：目标={r["target"]}，目击 {r["reportCount"]} 份，" +
        $"最新面积 {r["latestAreaKm2"]} km²，推荐模式={r["recommendedPattern"]}。";
}
