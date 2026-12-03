using SARDrift.Core.Agent;

// 海上搜救漂移推算助手（C# / .NET 11，全离线，本地替身模型）
var cliArgs = Environment.GetCommandLineArgs().Skip(1).ToArray();

if (cliArgs.Length == 0 || cliArgs[0] is "-h" or "--help" or "help")
{
    PrintHelp();
    return 0;
}

var command = cliArgs[0];
var rest = cliArgs.Skip(1).ToArray();
var outputDir = GetOption(rest, "--output-dir") ?? Path.Combine(Environment.CurrentDirectory, "output");
var modelKind = GetOption(rest, "--model") ?? "stub";

try
{
    switch (command)
    {
        case "demo":
            return await RunDemo(outputDir, modelKind);
        case "repl":
            return await RunRepl(modelKind);
        case "ask":
        {
            var text = GetOption(rest, "--text") ?? (rest.Length > 0 && !rest[0].StartsWith('-') ? string.Join(' ', rest) : null);
            if (string.IsNullOrWhiteSpace(text))
            {
                Console.Error.WriteLine("ask 需要 --text \"口述内容\" 或直接提供文本参数。");
                return 2;
            }
            return await RunOneShot(text, modelKind);
        }
        case "compare":
            return RunCompare();
        default:
            Console.Error.WriteLine($"未知命令：{command}");
            PrintHelp();
            return 2;
    }
}
catch (Exception ex)
{
    Console.Error.WriteLine("运行失败：" + ex.Message);
    Console.Error.WriteLine(ex.ToString());
    return 1;
}

static async Task<int> RunDemo(string outputDir, string modelKind)
{
    Console.OutputEncoding = System.Text.Encoding.UTF8;
    Console.WriteLine("============================================================");
    Console.WriteLine(" 海上搜救漂移推算助手 · 离线演示（C# / .NET 11）");
    Console.WriteLine($" 模型应答：{(modelKind == "ollama" ? "内网 Ollama 本地模型" : "本地替身 StubLocalModel（无外网调用）")}");
    Console.WriteLine("============================================================");

    if (modelKind == "ollama")
    {
        // 真实本地模型路径；演示脚本的确定性由工具与计算保证，模型负责措辞/工具选择。
        var session = new CaseSession("SAR-DEMO-OLLAMA", DemoScenario.FixedNow);
        var model = new OllamaLocalModel();
        var toolset = new DriftToolset(session);
        var assistant = new DriftAssistant(model, toolset.Tools);
        var script = DemoScenarioScriptText();
        foreach (var u in script)
        {
            Console.WriteLine($"\n===== 协调员口述 =====\n{u}");
            var reply = await assistant.HandleAsync(u);
            Console.WriteLine($"\n----- 助手答复 -----\n{reply}");
        }
        Console.WriteLine($"\n（Ollama 模式产物请结合会话状态；默认 stub 模式会写出完整报告文件。）");
        return 0;
    }

    var result = await DemoScenario.RunAsync(outputDir, Console.WriteLine);

    Console.WriteLine("\n\n==================== 三类目标同环境对比 ====================");
    Console.WriteLine($"{"目标",-8} {"系数",6} {"偏转角",6} {"漂移速度",8} {"平均去向",8} {"95%面积km²",10} {"95%长半轴m",11}");
    foreach (var r in result.Comparison)
    {
        Console.WriteLine($"{r.TargetName,-8} {r.LeewayFactor,6:F3} {r.LeewayAngleDeg,5:F0}° {r.LeewaySpeedMps,7:F2}m/s " +
                          $"{r.DriftBearingDeg,7:F0}° {r.AreaKm2,10:F1} {r.Radius95M,11:F0}");
        Console.WriteLine($"         终点：{r.EndpointText}");
    }

    Console.WriteLine("\n==================== 产物文件 ====================");
    foreach (var f in result.WrittenFiles)
        Console.WriteLine("  " + Path.GetFullPath(f));

    var final = result.Session.LatestPlan?.Recommended;
    Console.WriteLine("\n==================== 演示结论 ====================");
    Console.WriteLine($"案例 {result.Session.CaseId} 全流程完成：{result.Utterances.Count} 轮口述、" +
                      $"{result.ToolLog.Count} 次工具调用（全部本地执行）。");
    Console.WriteLine($"最终搜索区面积 {result.Session.LatestDrift?.SearchAreaKm2:F1} km²，" +
                      $"推荐 {result.Session.LatestPlan?.RecommendedPatternCode} 由 {final?.Asset.Name} 执行。");
    Console.WriteLine("DEMO_OK");
    return 0;
}

static async Task<int> RunRepl(string modelKind)
{
    Console.OutputEncoding = System.Text.Encoding.UTF8;
    var now = DateTimeOffset.Now;
    var session = new CaseSession("SAR-REPL-" + DateTime.Now.ToString("HHmmss"), now);
    ILanguageModel model = modelKind == "ollama" ? new OllamaLocalModel() : new StubLocalModel { Now = now };
    var assistant = new DriftAssistant(model, new DriftToolset(session).Tools);

    Console.WriteLine("海上搜救漂移推算助手（交互模式，全离线）。输入协调员口述后回车；输入 quit/exit 退出。");
    Console.WriteLine("示例：12月4日6点05分，救生筏在北纬30度12分30秒、东经122度45分20秒落水，东北风6级，海流流向东南0.4米每秒。");

    if (Console.IsInputRedirected)
    {
        foreach (var line in Console.In.ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var u = line.Trim();
            if (u.Length == 0) continue;
            if (u is "quit" or "exit" or "退出") break;
            Console.WriteLine($"\n> {u}");
            Console.WriteLine(await assistant.HandleAsync(u));
        }
        return 0;
    }

    while (true)
    {
        Console.Write("\n协调员> ");
        var line = Console.ReadLine();
        if (line is null) break;
        var u = line.Trim();
        if (u.Length == 0) continue;
        if (u is "quit" or "exit" or "退出") break;
        try { Console.WriteLine(await assistant.HandleAsync(u)); }
        catch (Exception ex) { Console.Error.WriteLine("处理出错：" + ex.Message); }
    }
    return 0;
}

static async Task<int> RunOneShot(string text, string modelKind)
{
    Console.OutputEncoding = System.Text.Encoding.UTF8;
    var now = DateTimeOffset.Now;
    var session = new CaseSession("SAR-ASK", now);
    ILanguageModel model = modelKind == "ollama" ? new OllamaLocalModel() : new StubLocalModel { Now = now };
    var assistant = new DriftAssistant(model, new DriftToolset(session).Tools);
    Console.WriteLine(await assistant.HandleAsync(text));
    return 0;
}

static int RunCompare()
{
    Console.OutputEncoding = System.Text.Encoding.UTF8;
    var session = new CaseSession("COMPARE", DemoScenario.FixedNow);
    var scenario = new SARDrift.Core.Drift.DriftScenario
    {
        CaseId = "COMPARE",
        Target = SARDrift.Core.Drift.TargetKind.SmallFishingBoat,
        AnchorPosition = DemoScenario.Lkp,
        AnchorTime = DemoScenario.Incident,
        IncidentTime = DemoScenario.Incident,
        EvaluationTime = DemoScenario.FixedNow,
        Wind = DemoScenario.DemoWind,
        Current = new SARDrift.Core.Drift.ConstantCurrentProvider(DemoScenario.DemoCurrent),
        Options = session.Options,
        AnchorPositionSigmaM = 1000,
        AnchorTimeSigmaMin = 15,
    };
    foreach (var kind in Enum.GetValues<SARDrift.Core.Drift.TargetKind>())
    {
        var p = session.Profiles.Get(kind);
        var r = session.Engine.Calculate(scenario with { Target = kind });
        Console.WriteLine($"{p.DisplayName,-6} 系数={p.LeewayFactor:F3} 偏转角={p.LeewayAngleDeg,4:F0}°±{p.LeewayAngleStdDeg:F0}° " +
                          $"漂移速度={r.MeanSpeedMps:F2}m/s 面积={r.SearchAreaKm2:F1}km² 95%长轴={r.SearchEllipse.SemiMajorM:F0}m");
    }
    return 0;
}

static string? GetOption(string[] args, string name)
{
    for (var i = 0; i < args.Length - 1; i++)
        if (args[i] == name) return args[i + 1];
    return null;
}

static IReadOnlyList<string> DemoScenarioScriptText() => new[]
{
    "一艘救生筏在北纬30度12分30秒、东经122度45分20秒，12月4日早上6点05分落水，东北风6级风速约12米每秒，海流流向东南135度流速0.4米每秒，现在上午10点，计算漂移划定搜索区。",
    "可用：救助直升机B-7312，扫海宽度1200米，航速110节，续航3.5小时；海巡1201轮，扫海宽度220米，航速14节，续航12小时。规划搜寻方式。",
};

static void PrintHelp()
{
    Console.WriteLine("""
        SARDrift — 海上搜救漂移推算助手（C# / .NET，全离线）

        用法:
          sar-drift demo [--output-dir <目录>] [--model stub|ollama]
              运行完整端到端演示（4 轮口述 + 工具调用 + 报告/GeoJSON 产物），默认 output/
          sar-drift repl [--model stub|ollama]
              交互式协调员口述会话（也可管道输入多行）
          sar-drift ask --text "<口述内容>" [--model stub|ollama]
              单句快速验证
          sar-drift compare
              三类目标漂移参数与搜索区对比
          sar-drift --help

        构建测试:
          dotnet build SARDrift.sln
          dotnet test tests/SARDrift.Core.Tests
        """);
}
