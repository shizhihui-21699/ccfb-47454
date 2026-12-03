using System.Text.Json.Nodes;

namespace SARDrift.Core.Agent;

/// <summary>对话消息（角色：system/user/assistant/tool）。</summary>
public sealed record ChatMessage(
    string Role,
    string Content,
    IReadOnlyList<ToolCall>? ToolCalls = null,
    string? ToolCallId = null)
{
    public static ChatMessage System(string content) => new("system", content);
    public static ChatMessage User(string content) => new("user", content);
    public static ChatMessage Assistant(string content, IReadOnlyList<ToolCall>? calls = null) =>
        new("assistant", content, calls);
    public static ChatMessage Tool(string content, string? toolCallId = null) =>
        new("tool", content, null, toolCallId);
}

/// <summary>模型请求调用的工具。</summary>
public sealed record ToolCall(string Id, string Name, JsonObject Arguments);

/// <summary>模型一轮回复：自然语言文本与/或工具调用。</summary>
public sealed record ModelReply(string Text, IReadOnlyList<ToolCall> ToolCalls)
{
    public static ModelReply TextOnly(string text) => new(text, Array.Empty<ToolCall>());
    public static ModelReply Calls(IReadOnlyList<ToolCall> calls, string text = "") => new(text, calls);
}

/// <summary>工具契约（名称、说明、JSON Schema）。</summary>
public sealed record ToolSpec(string Name, string Description, string JsonSchema);

/// <summary>
/// 语言模型抽象。值班中心内网不连外网：生产可接入内网部署的本地大模型
/// （Ollama / vLLM / llama.cpp 的 localhost 或内网地址）；
/// 开箱演示使用 <see cref="StubLocalModel"/> 这个“本地替身”确定性应答。
/// </summary>
public interface ILanguageModel
{
    string Name { get; }

    Task<ModelReply> CompleteAsync(
        IReadOnlyList<ChatMessage> messages,
        IReadOnlyList<ToolSpec> tools,
        CancellationToken cancellationToken = default);
}

/// <summary>一个可被模型调用的漂移助手工具。</summary>
public interface ITool
{
    string Name { get; }
    string Description { get; }
    string JsonSchema { get; }

    /// <summary>执行工具，返回可 JSON 序列化的结果对象（由编排层序列化回模型）。</summary>
    Task<object?> InvokeAsync(JsonObject arguments, CancellationToken cancellationToken = default);
}
