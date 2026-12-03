using System.Text;
using System.Text.Json.Nodes;

namespace SARDrift.Core.Agent;

/// <summary>
/// 内网本地大模型适配器（示例）：把 <see cref="ILanguageModel"/> 对接到本机/内网
/// Ollama（或兼容 /api/chat 的推理服务），全程不经过外网。
/// 值班网部署时可运行 <c>ollama serve</c> 并拉取中文工具调用模型（如 qwen2.5），
/// CLI 加 <c>--model ollama</c> 即可用真实本地模型替换 <see cref="StubLocalModel"/>；
/// 工具契约与编排循环完全不变。未部署 Ollama 时默认使用离线替身，演示与测试不受影响。
/// </summary>
public sealed class OllamaLocalModel : ILanguageModel
{
    private readonly HttpClient _http;
    private readonly string _model;
    private readonly string _endpoint;

    public OllamaLocalModel(
        string? endpoint = null,
        string? model = null,
        HttpMessageHandler? handler = null)
    {
        _endpoint = (endpoint ?? Environment.GetEnvironmentVariable("SARDRIFT_OLLAMA_URL")
                     ?? "http://127.0.0.1:11434").TrimEnd('/');
        _model = model ?? Environment.GetEnvironmentVariable("SARDRIFT_OLLAMA_MODEL") ?? "qwen2.5:7b";
        _http = handler is null ? new HttpClient { Timeout = TimeSpan.FromMinutes(5) } : new HttpClient(handler);
    }

    public string Name => $"ollama-local:{_model}@{_endpoint}";

    public async Task<ModelReply> CompleteAsync(
        IReadOnlyList<ChatMessage> messages,
        IReadOnlyList<ToolSpec> tools,
        CancellationToken cancellationToken = default)
    {
        var payload = new JsonObject
        {
            ["model"] = _model,
            ["stream"] = false,
            ["messages"] = new JsonArray(messages.Select(MapMessage).ToArray()),
        };
        if (tools.Count > 0)
        {
            var toolArr = new JsonArray();
            foreach (var t in tools)
            {
                JsonNode? schema;
                try { schema = JsonNode.Parse(t.JsonSchema); }
                catch { schema = new JsonObject(); }
                toolArr.Add(new JsonObject
                {
                    ["type"] = "function",
                    ["function"] = new JsonObject
                    {
                        ["name"] = t.Name,
                        ["description"] = t.Description,
                        ["parameters"] = schema,
                    },
                });
            }
            payload["tools"] = toolArr;
        }

        using var content = new StringContent(payload.ToJsonString(), Encoding.UTF8, "application/json");
        using var resp = await _http.PostAsync($"{_endpoint}/api/chat", content, cancellationToken);
        resp.EnsureSuccessStatusCode();
        var body = await resp.Content.ReadAsStringAsync(cancellationToken);
        var root = JsonNode.Parse(body)?.AsObject()
                   ?? throw new InvalidOperationException("Ollama 返回无法解析。");
        var msg = root["message"]?.AsObject() ?? throw new InvalidOperationException("Ollama 返回缺少 message。");

        var text = msg["content"]?.GetValue<string>() ?? "";
        var calls = new List<ToolCall>();
        if (msg["tool_calls"] is JsonArray tcArr)
        {
            var seq = 0;
            foreach (var tc in tcArr)
            {
                var fn = tc!["function"]!.AsObject();
                var name = fn["name"]?.GetValue<string>() ?? "";
                var args = fn["arguments"] as JsonObject ?? new JsonObject();
                calls.Add(new ToolCall($"ollama-call-{++seq}", name, args));
            }
        }
        return new ModelReply(text, calls);
    }

    private static JsonObject MapMessage(ChatMessage m)
    {
        var o = new JsonObject { ["role"] = m.Role == "tool" ? "tool" : m.Role, ["content"] = m.Content };
        if (m.ToolCalls is { Count: > 0 })
        {
            var arr = new JsonArray();
            foreach (var c in m.ToolCalls)
            {
                arr.Add(new JsonObject
                {
                    ["function"] = new JsonObject
                    {
                        ["name"] = c.Name,
                        ["arguments"] = c.Arguments,
                    },
                });
            }
            o["tool_calls"] = arr;
        }
        return o;
    }
}
