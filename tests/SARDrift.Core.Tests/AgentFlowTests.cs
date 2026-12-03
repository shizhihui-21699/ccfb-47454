using System.Text.Json.Nodes;
using SARDrift.Core.Agent;
using SARDrift.Core.Fusion;
using Xunit;
using Xunit.Abstractions;

namespace SARDrift.Core.Tests;

public class AgentFlowTests
{
    private readonly ITestOutputHelper _out;
    public AgentFlowTests(ITestOutputHelper output) => _out = output;

    [Fact]
    public async Task Full_Demo_Flow_Runs_Offline_And_Chains_To_Sector_Plan()
    {
        var dir = Path.Combine(Path.GetTempPath(), "sar-drift-demo-" + Guid.NewGuid().ToString("N"));
        try
        {
            var result = await DemoScenario.RunAsync(dir);

            // 4 轮口述全部产生答复
            Assert.Equal(4, result.Utterances.Count);
            Assert.Equal(4, result.Replies.Count);
            Assert.All(result.Replies, r => Assert.False(string.IsNullOrWhiteSpace(r)));

            // 工具调用序列：calculate_drift → plan_search → merge_sighting → merge_sighting → plan_search(链式)
            var toolNames = result.ToolLog.Select(t => t.ToolName).ToList();
            _out.WriteLine("工具序列：" + string.Join(" → ", toolNames));
            Assert.Contains("calculate_drift", toolNames);
            Assert.Equal(2, toolNames.Count(n => n == "merge_sighting"));
            Assert.Equal(2, toolNames.Count(n => n == "plan_search"));

            // 任何工具结果都不能是错误信封
            foreach (var log in result.ToolLog)
            {
                var node = JsonNode.Parse(log.ResultJson)?.AsObject();
                if (node?["ok"]?.GetValue<bool>() == false)
                    _out.WriteLine($"工具错误 {log.ToolName}: {node["error"]}");
                Assert.NotEqual(false, node?["ok"]?.GetValue<bool>());
            }

            // 两份目击均被接受并修正
            Assert.Equal(2, result.Session.Reports.Count);
            Assert.Equal(FusionStatus.Accepted, result.Session.LatestFusion!.Status);

            // 最终按 U4 指定的“扇形”链规划，且推荐方案可行
            var plan = result.Session.LatestPlan!;
            Assert.Equal("Sector", plan.RecommendedPatternCode);
            Assert.True(plan.Recommended!.Feasible);

            // 产物文件齐全
            Assert.True(File.Exists(Path.Combine(dir, "search-case.geojson")), "缺少 search-case.geojson");
            Assert.True(File.Exists(Path.Combine(dir, "漂移推算报告.md")), "缺少报告 md");
            Assert.True(File.Exists(Path.Combine(dir, "agent-trace.json")), "缺少 trace json");

            // GeoJSON 是合法 FeatureCollection
            var geo = await File.ReadAllTextAsync(Path.Combine(dir, "search-case.geojson"));
            var fc = JsonNode.Parse(geo)!.AsObject();
            Assert.Equal("FeatureCollection", fc["type"]!.GetValue<string>());
            Assert.True(fc["features"]!.AsArray().Count >= 5);
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { /* 临时目录清理失败无害 */ }
        }
    }

    [Fact]
    public async Task StubModel_Answers_Clarification_When_Input_Incomplete()
    {
        var model = new StubLocalModel { Now = DemoScenario.FixedNow };
        var reply = await model.CompleteAsync(
            new List<ChatMessage> { ChatMessage.User("你好") },
            Array.Empty<ToolSpec>());
        Assert.Empty(reply.ToolCalls);
        Assert.Contains("落水时间", reply.Text);
    }
}
