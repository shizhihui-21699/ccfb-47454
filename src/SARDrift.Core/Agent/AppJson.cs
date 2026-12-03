using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.Unicode;

namespace SARDrift.Core.Agent;

/// <summary>统一的 JSON 选项：驼峰字段、缩进、不转义中文。</summary>
public static class AppJson
{
    public static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        Encoder = JavaScriptEncoder.Create(UnicodeRanges.All),
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
    };

    public static string Serialize(object? value) => JsonSerializer.Serialize(value, Options);

    public static JsonObject ToNode(object? value) =>
        JsonSerializer.SerializeToNode(value, Options)?.AsObject() ?? new JsonObject();

    public static T? Deserialize<T>(string json) => JsonSerializer.Deserialize<T>(json, Options);
}
