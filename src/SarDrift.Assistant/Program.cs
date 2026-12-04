using System.Text.Json;
using SarDrift.Core.Parsing;
using SarDrift.Core.Tools;

// 海上搜救漂移推算助手 —— 值班网离线模式: 由本地替身(LocalModelStub)模拟模型应答,
// 所有漂移计算由本地 SarTool 确定性完成, 不出内网。
var tool = new SarTool();
var model = new LocalModelStub();

Console.OutputEncoding = System.Text.Encoding.UTF8;
Console.WriteLine("=== 海上搜救漂移推算助手(离线本地替身模式)===");
Console.WriteLine("口述事件要素开始, 输入“帮助”查看示例, “退出”结束。");

while (true)
{
    Console.Write("\n值班员> ");
    var line = Console.ReadLine();
    if (line is null) break;
    var input = line.Trim();
    if (input.Length == 0) continue;
    if (input is "退出" or "exit" or "quit") break;

    ModelTurn turn;
    try
    {
        turn = model.Respond(input);
    }
    catch (Exception ex)
    {
        Console.WriteLine($"[替身] 解析失败: {ex.Message}");
        continue;
    }

    Console.WriteLine($"[替身] {turn.Narrative}");
    if (!turn.IsToolCall) continue;

    try
    {
        var result = Dispatch(turn);
        Console.WriteLine($"[工具 {turn.ToolName}]\n{result}");

        // 复合口述: 登记船机后自动接续制定方案
        if (turn.ToolName == "RegisterUnits" && model.ConsumePendingPlan() is { } planArgs)
        {
            var plan = tool.PlanSearch(JsonSerializer.SerializeToDocument(planArgs).RootElement);
            Console.WriteLine($"[工具 PlanSearch]\n{plan}");
        }
    }
    catch (Exception ex)
    {
        Console.WriteLine($"[工具] 执行失败: {ex.Message}");
    }
}

string Dispatch(ModelTurn turn)
{
    var args = turn.ArgsAsJson().RootElement;
    return turn.ToolName switch
    {
        "ComputeDrift" => tool.ComputeDrift(args),
        "AddSighting" => tool.AddSighting(args),
        "RegisterUnits" => tool.RegisterUnits(args),
        "PlanSearch" => tool.PlanSearch(args),
        "GetStatus" => tool.GetStatus(),
        _ => throw new InvalidOperationException($"未知工具 {turn.ToolName}"),
    };
}
