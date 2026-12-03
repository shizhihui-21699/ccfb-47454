using System.Text.Json.Nodes;
using SARDrift.Core.Search;

namespace SARDrift.Core.Agent;

/// <summary>
/// 本地替身模型（Local Stand-in Model）。
/// 值班网与外网物理隔离，云端大模型不可达；本类在进程内确定性地模拟
/// “模型理解口述 → 选择并构造工具调用 → 阅读工具结果 → 生成中文答复”的完整代理循环，
/// 使整条链路（含工具契约、多轮链式调用、报告生成）在离线环境下可运行、可测试。
/// 替换为内网本地大模型时只需实现 <see cref="ILanguageModel"/>（见 OllamaLocalModel 示例）。
/// </summary>
public sealed class StubLocalModel : ILanguageModel
{
    private int _callSeq;

    /// <summary>参考时钟（演示注入固定时刻；交互模式用真实时钟）。</summary>
    public DateTimeOffset Now { get; set; } = DateTimeOffset.Now;

    public string Name => "stub-local-model（离线替身）";

    public Task<ModelReply> CompleteAsync(
        IReadOnlyList<ChatMessage> messages,
        IReadOnlyList<ToolSpec> tools,
        CancellationToken cancellationToken = default)
    {
        var last = messages[^1];

        if (last.Role == "tool")
            return Task.FromResult(HandleToolResult(messages, last.Content));

        if (last.Role == "user")
            return Task.FromResult(HandleUserUtterance(messages, last.Content));

        // 系统/其它消息：给出兜底应答
        return Task.FromResult(ModelReply.TextOnly(
            "我是海上搜救漂移推算助手（本地替身）。请提供：落水时间、最后已知位置（经纬度）、" +
            "遇险目标类型（落水人员/救生筏/小渔船），以及风向风速、海流和可用船机扫海宽度。"));
    }

    private ModelReply HandleUserUtterance(IReadOnlyList<ChatMessage> messages, string utterance)
    {
        var nlu = ChineseNlu.Extract(utterance, Now);

        return nlu.Intent switch
        {
            "drift" => ModelReply.Calls(new[]
            {
                new ToolCall(NewCallId(), "calculate_drift", BuildDriftArgs(nlu, Now)),
            }, "（替身模型：抽取案情要素，调用漂移计算工具）"),

            "sighting" when nlu.Sighting is not null => ModelReply.Calls(new[]
            {
                new ToolCall(NewCallId(), "merge_sighting", BuildSightingArgs(nlu.Sighting)),
            }, "（替身模型：识别目击报告，调用合并修正工具）"),

            "assets" when nlu.Assets.Count > 0 => ModelReply.Calls(new[]
            {
                new ToolCall(NewCallId(), "plan_search", BuildPlanArgs(nlu.Assets, utterance)),
            }, "（替身模型：识别可用船机扫海宽度，调用搜寻规划工具）"),

            _ => ModelReply.TextOnly(BuildClarification(nlu)),
        };
    }

    /// <summary>工具结果返回后：若目击融合后还要求规划，则链式调用 plan_search；否则生成答复。</summary>
    private ModelReply HandleToolResult(IReadOnlyList<ChatMessage> messages, string toolJson)
    {
        JsonObject? result;
        try { result = JsonNode.Parse(toolJson) as JsonObject; }
        catch { result = null; }

        var tool = result?["tool"]?.GetValue<string>() ?? "";

        if (tool == "merge_sighting" && result?["ok"]?.GetValue<bool>() == true)
        {
            var latestUser = messages.LastOrDefault(m => m.Role == "user")?.Content ?? "";
            if (WantsPlanning(latestUser))
            {
                // 从历史中最近一条含扫海宽度的口述恢复可用力量
                var assetText = messages
                    .Where(m => m.Role == "user" && m.Content.Contains("扫海宽度", StringComparison.Ordinal))
                    .Select(m => m.Content)
                    .LastOrDefault();
                var assets = assetText is not null ? ChineseNlu.Extract(assetText, Now).Assets : null;
                if (assets is { Count: > 0 })
                {
                    return ModelReply.Calls(new[]
                    {
                        new ToolCall(NewCallId(), "plan_search", BuildPlanArgs(assets, latestUser)),
                    }, "（替身模型：融合修正完成，按最新搜索区调用搜寻规划工具）");
                }
            }
        }

        var answer = result is not null ? AnswerComposer.Compose(result) : toolJson;
        return ModelReply.TextOnly(answer);
    }

    private static bool WantsPlanning(string text) =>
        text.Contains("搜寻", StringComparison.Ordinal) ||
        text.Contains("搜索", StringComparison.Ordinal) ||
        text.Contains("方案", StringComparison.Ordinal) ||
        text.Contains("扇形", StringComparison.Ordinal) ||
        text.Contains("扩展方形", StringComparison.Ordinal) ||
        text.Contains("怎么找", StringComparison.Ordinal) ||
        text.Contains("如何搜", StringComparison.Ordinal);

    private static JsonObject BuildDriftArgs(NluExtraction nlu, DateTimeOffset now)
    {
        var args = new JsonObject
        {
            ["target"] = nlu.Target?.ToString() ?? "SmallFishingBoat",
            ["incidentTime"] = (nlu.IncidentTime ?? now).ToString("o"),
            ["evaluationTime"] = (nlu.StatedNow ?? now).ToString("o"),
        };
        if (nlu.Position is { } p)
            args["lastKnownPosition"] = new JsonObject { ["lat"] = p.Latitude, ["lon"] = p.Longitude };
        if (nlu.Wind is { } w)
            args["wind"] = new JsonObject
            {
                ["directionFromDeg"] = w.DirectionFromDeg,
                ["speedMps"] = w.SpeedMps,
                ["directionStdDeg"] = w.DirectionStdDeg,
                ["speedStdMps"] = w.SpeedStdMps,
            };
        if (nlu.Current is { } c)
            args["current"] = new JsonObject
            {
                ["directionTowardDeg"] = c.DirectionTowardDeg,
                ["speedMps"] = c.SpeedMps,
                ["directionStdDeg"] = c.DirectionStdDeg,
                ["speedStdMps"] = c.SpeedStdMps,
            };
        return args;
    }

    private static JsonObject BuildSightingArgs(SightingDraft s) => new()
    {
        ["time"] = s.Time.ToString("o"),
        ["position"] = new JsonObject { ["lat"] = s.Position.Latitude, ["lon"] = s.Position.Longitude },
        ["quality"] = s.Quality.ToString(),
        ["positionSigmaM"] = s.SigmaM,
        ["source"] = s.Source,
        ["note"] = s.Note,
    };

    private static JsonObject BuildPlanArgs(IReadOnlyList<SweepAsset> assets, string userUtterance)
    {
        var arr = new JsonArray();
        foreach (var a in assets)
        {
            arr.Add(new JsonObject
            {
                ["name"] = a.Name,
                ["kind"] = a.Kind,
                ["sweepWidthM"] = a.SweepWidthM,
                ["speedKnots"] = a.SpeedKnots,
                ["enduranceHours"] = a.EnduranceHours,
                ["turnOverheadSecondsPerLeg"] = a.TurnOverheadSecondsPerLeg,
            });
        }
        var pattern =
            userUtterance.Contains("扇形", StringComparison.Ordinal) ? "sector" :
            userUtterance.Contains("扩展方形", StringComparison.Ordinal) ? "expanding-square" :
            "auto";
        return new JsonObject
        {
            ["pattern"] = pattern,
            ["assets"] = arr,
        };
    }

    private static string BuildClarification(NluExtraction nlu)
    {
        var missing = new List<string>();
        if (nlu.Target is null) missing.Add("遇险目标类型（落水人员/救生筏/小渔船）");
        if (nlu.IncidentTime is null) missing.Add("落水时间");
        if (nlu.Position is null) missing.Add("最后已知位置（经纬度，可口述度分秒）");
        return "指令要素不全，暂时无法调用漂移计算工具。请补充：" +
               (missing.Count > 0 ? string.Join("、", missing) : "更多现场环境信息（风向风速、海流）") +
               "。例如：“12月4日6点05分，小渔船在北纬30度12分30秒、东经122度45分20秒遇险，东北风6级，海流流向东南、流速0.4米每秒。”";
    }

    private string NewCallId() => $"local-call-{Interlocked.Increment(ref _callSeq)}";
}
