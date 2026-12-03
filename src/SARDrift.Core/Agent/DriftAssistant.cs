using System.Text.Json.Nodes;

namespace SARDrift.Core.Agent;

/// <summary>
/// 漂移推算助手代理：维护对话历史，驱动“模型 → 工具调用 → 工具结果 → 模型”的
/// 工具调用循环（与云端 function-calling 代理同构，但模型可以是本地替身或内网本地大模型）。
/// </summary>
public sealed class DriftAssistant
{
    private readonly ILanguageModel _model;
    private readonly Dictionary<string, ITool> _tools;
    private readonly List<ChatMessage> _history = new();
    private readonly int _maxRounds;

    /// <summary>每一轮工具调用的审计记录（工具名、参数、结果摘要），供值班留痕/测试。</summary>
    public List<ToolInvocationRecord> InvocationLog { get; } = new();

    public DriftAssistant(
        ILanguageModel model,
        IEnumerable<ITool> tools,
        string? systemPrompt = null,
        int maxRounds = 8)
    {
        _model = model;
        _tools = tools.ToDictionary(t => t.Name, StringComparer.Ordinal);
        _maxRounds = maxRounds;
        _history.Add(ChatMessage.System(systemPrompt ?? DefaultSystemPrompt));
    }

    public IReadOnlyList<ChatMessage> History => _history;

    /// <summary>处理协调员的一句口述，返回模型最终中文答复。</summary>
    public async Task<string> HandleAsync(string utterance, CancellationToken cancellationToken = default)
    {
        _history.Add(ChatMessage.User(utterance));
        var specs = _tools.Values
            .Select(t => new ToolSpec(t.Name, t.Description, t.JsonSchema))
            .ToList();

        for (var round = 0; round < _maxRounds; round++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var reply = await _model.CompleteAsync(_history, specs, cancellationToken);

            if (reply.ToolCalls.Count == 0)
            {
                _history.Add(ChatMessage.Assistant(reply.Text));
                return reply.Text;
            }

            // 记录模型的工具调用意图
            _history.Add(ChatMessage.Assistant(reply.Text, reply.ToolCalls));

            foreach (var call in reply.ToolCalls)
            {
                if (!_tools.TryGetValue(call.Name, out var tool))
                {
                    var err = AppJson.Serialize(new { ok = false, error = $"未知工具：{call.Name}" });
                    _history.Add(ChatMessage.Tool(err, call.Id));
                    InvocationLog.Add(new ToolInvocationRecord(call.Id, call.Name, call.Arguments.ToJsonString(), err));
                    continue;
                }

                object? result;
                string resultJson;
                try
                {
                    result = await tool.InvokeAsync(call.Arguments, cancellationToken);
                    resultJson = AppJson.Serialize(result);
                }
                catch (Exception ex)
                {
                    resultJson = AppJson.Serialize(new { ok = false, tool = call.Name, error = ex.Message });
                }

                _history.Add(ChatMessage.Tool(resultJson, call.Id));
                InvocationLog.Add(new ToolInvocationRecord(call.Id, call.Name, call.Arguments.ToJsonString(), resultJson));
            }
        }

        var fallback = "工具调用轮次超限，请简化指令或检查工具参数。";
        _history.Add(ChatMessage.Assistant(fallback));
        return fallback;
    }

    /// <summary>默认系统提示：限定角色、工具使用纪律与离线约束。</summary>
    public const string DefaultSystemPrompt = """
        你是海上搜救中心的“漂移推算助手”，运行在与外网物理隔离的值班网上，所有计算由本地工具完成，禁止请求任何外部网络服务。
        你的工作流程：
        1. 从协调员口述中提取落水时间、最后已知位置、遇险目标类型（落水人员/救生筏/小渔船）、风向风速、海流流向流速、可用船机扫海宽度。
        2. 要素齐全时调用 calculate_drift 划定搜索区；目标类型不同，风致漂移系数与偏转角不同，必须按类型取值，并叠加海流与风生流。
        3. 收到目击报告时调用 merge_sighting 与推算结果合并修正；马氏距离超门限的报告应判为可疑，不得直接采用。
        4. 规划搜寻时调用 plan_search：按各船机扫海宽度取航迹间距（S=W×覆盖系数），基点可靠、区域小用扇形，区域大、不确定度高用扩展方形。
        5. 用简洁中文向协调员报告：关键数值、搜索区、方案选择理由与下一步建议；不确定度随漂移时长扩大，必须如实说明。
        缺要素时先追问，不要编造坐标或气象数据。
        """;
}

/// <summary>一次工具调用的留痕记录。</summary>
public sealed record ToolInvocationRecord(string CallId, string ToolName, string ArgumentsJson, string ResultJson);
