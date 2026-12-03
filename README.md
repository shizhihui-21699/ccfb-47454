# SARDrift · 海上搜救漂移推算助手（C# / .NET 11，全离线）

面向海上搜救中心值班场景的漂移推算与搜寻规划助手：协调员用中文口述
**落水/遇险时间、最后已知位置、遇险目标类型**，本地模型（替身）按工具契约调用
漂移计算工具，按目标类型取不同的**风致漂移系数与偏转角**，叠加**海流**与
**风生流（Ekman）**，积分出漂移轨迹与随时间扩大的不确定度，划定置信搜索区；
陆续到达的**目击报告**经 Kalman 融合/离群拒绝后修正基点并重算；最后按可用
船机的**扫海宽度**计算航迹间距，在**扩展方形**与**扇形搜寻**之间给出可执行方案。

值班网与外网物理隔离：**运行期零网络调用**。模型层是可替换的 `ILanguageModel`
抽象，开箱用确定性的 `StubLocalModel`（本地替身，内含中文 NLU 与工具调用循环），
也可换成内网部署的 Ollama 本地大模型（`OllamaLocalModel`，仅访问 127.0.0.1/内网）。

---

## 1. 快速开始

要求：.NET SDK 11（本机已验证 `11.0.100`；目标框架 `net11.0`，仅用 BCL + 缓存的 xUnit）。

```bash
# 一键：构建 + 运行端到端演示，产物写入 output/
./scripts/run-demo.sh

# 运行全部 40 个单元/集成测试（xUnit，离线）
./scripts/run-tests.sh

# 或手动：
dotnet build SARDrift.sln -c Release
dotnet test  tests/SARDrift.Core.Tests/SARDrift.Core.Tests.csproj
dotnet run --project src/SARDrift.Cli -c Release -- demo --output-dir output
```

CLI 命令：

| 命令 | 作用 |
|---|---|
| `demo [--output-dir output] [--model stub\|ollama]` | 4 轮口述端到端演示，打印全过程并写出报告/GeoJSON/工具轨迹 |
| `repl [--model stub\|ollama]` | 交互式值班会话（也支持管道多行输入） |
| `ask --text "…"` | 单句快速验证 |
| `compare` | 同一环境下三类目标的漂移参数与搜索区对比 |
| `--help` | 帮助 |

> 直接运行 `bin/.../sar-drift` apphost 时，Homebrew 安装的 .NET 可能需要
> `export DOTNET_ROOT=/opt/homebrew/Cellar/dotnet/11.0.100/libexec`；
> 用 `dotnet run` 或 `dotnet sar-drift.dll` 不受影响（脚本即采用此方式）。

演示产物（`output/`，已随仓库生成一份示例）：

- `漂移推算报告.md` —— 完整值班报告：口述与模型答复、三类目标参数对比、
  轨迹与不确定度增长表、目击融合台账、方案对比与全部航段、工具调用审计。
- `search-case.geojson` —— FeatureCollection：LKP、漂移轨迹、初始/修正后搜索区多边形、
  目击点、推荐搜寻航迹与基点，可直接导入海图/GIS。
- `agent-trace.json` —— 4 轮对话、5 次工具调用的参数与结果留痕。

演示案例（固定时钟 `2026-12-04 10:00 +08:00`，舟山外海）的数值故事：

| 阶段 | 结果 |
|---|---|
| 06:05 小渔船 LKP（30°12′30″N, 122°45′20″E），北风 10.5 m/s、海流 132°/0.45 m/s | 4h 合成漂移 ~0.93 m/s、去向 ~172°；95% 椭圆长半轴 **9.6 km**、面积 **233 km²** |
| 可用力量：海巡1201轮 W=220m/14kn、救助直升机B-7312 W=1200m/110kn、闽连渔6688 W=150m/9kn | 初始大区域推荐 **扩展方形（直升机）**：S=900m，48 段/540km/2.9h，在 3.15h 续航限内；船舶单平台时长不足 |
| S01 08:40 商船目视（σ≈400m） | d²=0.01 采纳，Kalman 修正 277m，重算区缩小到长半轴 **3.4 km / 27.8 km²** |
| S02 09:20 直升机确认 + GPS（σ≈100m） | d²=0.18 采纳，修正后基点 σ≈99m；重算区 **长半轴 1.66 km / 6.8 km²** |
| 链式触发 `plan_search`（口述指定“扇形”） | 推荐 **扇形搜寻（直升机）**：18 条径向航迹、27 段/35km/0.32h；海巡船扇形 4.8h 亦可行 |

---

## 2. 解决方案结构

```
SARDrift.sln
Directory.Build.props            # nullable / implicit usings / LangVersion
scripts/run-demo.sh, run-tests.sh
src/
  SARDrift.Core/                 # 纯领域库，无第三方运行时依赖
    Geo/
      GeoPoint.cs                # WGS84 点、中文度分秒格式化
      GeoMath.cs                 # 大圆距离/方位、局部 ENU 投影、多边形面积、节换算
      CoordinateParser.cs        # 中文度分秒/符号DMS/十进制坐标对（含中文数字）
      ChineseNumeral.cs          # “三十度十二分”→ 数值
    Drift/
      TargetProfile.cs           # TargetKind 枚举 + 三类目标剖面表 + 中文类型识别
      Environment.cs            # WindObservation（风向为来向）、CurrentObservation（流向为去向）、ICurrentProvider
      DriftScenario.cs           # 推算输入（锚点/时刻/环境/模型参数/初始协方差）
      UncertaintyModel.cs         # 四类误差源 → ENU 协方差 → 置信椭圆/多边形
      DriftEngine.cs             # 时间步积分三分量速度 + 逐点协方差
      DriftResult.cs            # 轨迹、椭圆、任意时刻 PredictionAt（供融合）
    Fusion/
      SightingReport.cs          # 目击报告 + 质量分级噪声
      SightingFusion.cs         # 马氏门限 + 二维 Kalman（Joseph 协方差）+ 换锚重算
    Search/
      SearchPattern.cs           # SearchLeg/SearchPattern/SweepAsset 统计
      PatternBuilders.cs         # ExpandingSquareBuilder / SectorSearchBuilder
      PatternPlanner.cs          # 按扫宽算间距、双模式评估、可行性/适配度排名与推荐
    Agent/
      ModelProtocol.cs           # ILanguageModel / ToolSpec / ToolCall / ChatMessage
      ChineseTimeParser.cs       # 中文时间（月日时分、中文数字、上下午、N小时前、HH:MM、防编号误匹配）
      ChineseCompass.cs          # 十六方位中文 ↔ 方位角（最长匹配）
      ChineseNlu.cs              # 口述 → NluExtraction（意图/要素/目击/船机）
      AppJson.cs                 # 驼峰、缩进、不转义中文的 JSON 选项
      CaseSession.cs             # 案例有状态会话（推算史/融合史/方案史）
      DriftToolset.cs            # 5 个工具：list_target_types/calculate_drift/merge_sighting/plan_search/get_case
      StubLocalModel.cs          # 本地替身：NLU→工具调用→（链式）→中文答复
      AnswerComposer.cs          # 工具结果 → 协调员可读中文报告
      OllamaLocalModel.cs        # 可选：内网 Ollama /api/chat 工具调用适配器
      DriftAssistant.cs          # 模型↔工具循环编排 + 调用留痕
      DemoScenario.cs            # 确定性端到端演示脚本与产物导出
    Reporting/
      GeoJsonWriter.cs           # CaseSnapshot → GeoJSON FeatureCollection
      MarkdownReport.cs          # 值班 Markdown 报告
  SARDrift.Cli/
    Program.cs                   # demo / repl / ask / compare 命令
tests/
  SARDrift.Core.Tests/           # xUnit 40 个测试（地理/时间/NLU/漂移/不确定度/融合/搜寻/端到端）
output/                          # 演示产物（gitignore，可随时重新生成）
```

---

## 3. 漂移推算模型

### 3.1 坐标与矢量约定

- 地理坐标 WGS84 经纬度；所有矢量运算在以参考点为原点的**局部 ENU 平面**
  （东-East、北-North，米）内进行；距离用 Haversine 校验。
- 方位角自正北顺时针 `[0,360)`。
- **风向**沿用气象惯例为“来向”（北风=0°），风的运动去向 = 来向 + 180°。
- **海流流向**按海洋学惯例为“去向”，直接作为速度方位。代码在类型注释与
  NLU 解析中显式区分，避免风向/流向混用。

### 3.2 三类目标的风致漂移参数（核心难点）

`TargetProfileTable` 内置三类剖面（可通过构造函数注入自定义标定表覆盖）：

| 目标 | 风致漂移系数 \(k_L\)（速度=\(k_L W\)） | 名义偏转角 \(\alpha\)（相对风去向，顺时针为正） | 偏转角 1σ | 系数 1σ | 典型 LKP σ |
|---|---:|---:|---:|---:|---:|
| 落水人员 PersonInWater | 0.020（2%） | +6° | 22° | 0.006 | 600 m |
| 救生筏 LifeRaft | 0.030（3%） | +18° | 14° | 0.008 | 800 m |
| 小渔船 SmallFishingBoat | 0.045（4.5%） | −12° | 18° | 0.012 | 1000 m |

数值取 IAMSAR《国际航空和海上搜寻救助手册》/ USCG Leeway 资料的经验量级
（落水人员约 1%–3%、带篷救生筏约 2%–5%、小渔船约 3%–7%），**仅用于离线开箱演示**；
正式值班必须替换为本辖区、本目标（含是否带海锚/载态）的标定参数。
中文识别按关键词特异性匹配（“救生筏/气胀筏”→筏；“渔船/小船”且排除
海巡/商船/货船等→小渔船；“落水人员/落水者/船员”→人员）。

### 3.3 速度叠加与积分

每个时间步（默认 10 min，末步裁剪到截止时刻）：

\[
\vec v = \underbrace{k_L W\,u(\theta_W+\alpha)}_{\text{目标风致漂移 Leeway}}
       + \underbrace{k_C W\,u(\theta_W+180^\circ+\beta_E)}_{\text{风生流（Ekman）}}
       + \underbrace{\vec c}_{\text{海流场}}
\]

- 风生流系数默认 \(k_C=0.025\)（风速的 2.5%）；北半球表层流相对风去向
  右偏 \(\beta_E=45^\circ\)（默认；南半球可改参数）。
- 海流由 `ICurrentProvider` 提供：内置 `ConstantCurrentProvider`（一次报告恒定）
  与 `DelegatingCurrentProvider`（可接潮流正弦、网格插值、本地海图数据）。
- 位置按 `p += v·Δt` 积分，记录每个时刻的分量矢量、速率与协方差。

### 3.4 误差随漂移时长扩大

`UncertaintyModel` 在 ENU 平面合成四类独立误差源为 2×2 协方差 \(C(t)\)：

1. **锚点定位误差** \(C_0\)：LKP 口述/报告精度，或目击 Kalman 后验协方差（可各向异性）；
2. **时间误差**（口述落水时刻默认 σ=15 min）：沿平均漂移方向叠加 \((\bar v\,\sigma_t)^2\)；
3. **风/流参数误差**（系数、风速、风向、偏转角、流速流向的不确定度）：
   每个分量按 \(C_v=\sigma_s^2 uu^\mathsf T+(s\sigma_\theta)^2u_\perp u_\perp^\mathsf T\)
   合成速度协方差，位置项为 \(t^2 C_v\) —— **系统性参数偏差随漂移时长平方增长（σ∝t）**；
4. **湍流扩散**：随机游走 \(2Kt\,I\)（默认 \(K=8\ \mathrm{m^2/s}\)，σ∝√t）。

由协方差特征分解得到置信椭圆；置信度默认 95%（二维卡方阈值 \(\chi^2=-2\ln(1-p)=5.991\)，
半轴 \(a,b=\sqrt{\chi^2\lambda_{1,2}}\)），离散为 72 点多边形输出搜索区与面积。
测试 `Uncertainty_Grows_With_Duration` 等锁定了增长性质。

### 3.5 目击报告合并修正（闭环）

`SightingFusion.Fuse(current, report, now)`：

1. 在目击时刻对当前漂移结果做线性插值 + 协方差重算，得到先验 \((\hat x,C)\)；
2. 量测噪声 \(R=\sigma_{\rm obs}^2 I\)，σ 按质量分级
   （GPS/AIS 50 m、雷达 150 m、空目视 200 m、船舶清晰目视 400 m、一般目视 800 m、疑似 1500 m，
   报告可显式给 `positionSigmaM`，如“定位误差约100米”）；
3. 计算新息马氏距离 \(d^2=y^\mathsf T(C+R)^{-1}y\)，超过门限（默认 χ²₉₉%=9.21）
   判为**离群/可疑报告**，挂起不修正；
4. 通过门限则做二维 Kalman 更新，后验协方差用 **Joseph 形式**保证对称半正定；
5. 把修正位置与后验协方差作为**新锚点**、目击时刻作为新锚点时刻，调用 `DriftEngine`
   向当前时刻重新积分 —— 形成“推算 → 目击修正 → 再推算”的滚动闭环。
   案例中两份报告使 95% 半径 9.6 km → 3.4 km → 1.66 km。

### 3.6 搜寻方式规划（按扫海宽度选择）

航迹间距 \(S=c\,W\)，\(W\) 为平台有效扫海宽度，覆盖系数 \(c\) 默认 0.75（IAMSAR 常用 0.5–0.9）。

- **扩展方形 Expanding Square**：从基点出发同向 90° 左转的方形螺旋，
  边长序列 \(S,S,2S,2S,3S,3S,\dots\)，平行航带间距恰为 \(S\)；
  外扩至覆盖置信半径后再加 1 个环。适合基点不确定度大、区域为面状的首次搜索。
- **扇形 Sector（辐射状）**：以可靠基点为中心布置径向航迹，角步长
  \(\Delta\theta\le S/R\)（外缘相邻径向间距不超过航迹间距，单步≤20°），
  路线为“径向飞出 → 外缘短弦 → 相邻径向返回基点”的连续星形，每条径向航迹
  恰好作为搜索航迹飞过一次。适合目击/精确定位后的小而准区域。
- `PatternPlanner` 对每个平台×每种模式计算航段数、总航程、扫海面积、
  按平台航速与转弯损耗估算时长，并对照续航（×0.9 余量）/时间窗判定可行性；
  排名分 = 可行性基础分 + 模式适配度（扇形随半径/基点 σ 减小、有可靠修正点而升高；
  扩展方形随区域变大、基点变不确定而升高）×40 − 时长惩罚。
  规则结论：**大不确定面区 → 扩展方形（优先大扫宽直升机）；高置信小基点 → 扇形**；
  单平台超时则明确给出“增派大扫宽航空器/多船分带/继续目击修正”的建议。
  协调员可强制 `pattern=sector|expanding-square`。

---

## 4. 本地模型与工具调用架构（离线替身）

值班网不连外网，系统把“模型”抽象为接口，工具是纯 C# 本地函数：

```
协调员口述(中文)
   │  DriftAssistant.HandleAsync（工具调用循环，最多 8 轮，全程留痕）
   ▼
ILanguageModel.CompleteAsync(messages, toolSpecs)
   ├─ StubLocalModel（默认，进程内确定性“本地替身”）
   │     ChineseNlu.Extract → 意图识别 + 实体抽取（时间/坐标/目标/风/流/目击/船机）
   │     → 构造 ToolCall(JSON 参数)
   │     工具结果返回后：merge 成功且口述要求规划时，自动链式调用 plan_search
   │     → AnswerComposer 把工具 JSON 组织成中文值班答复
   └─ OllamaLocalModel（可选，--model ollama）
         POST http://127.0.0.1:11434/api/chat（可由 SARDRIFT_OLLAMA_URL/MODEL 覆盖）
         支持 Ollama function-calling 协议；部署 qwen2.5 等中文工具模型即可替换替身
   ▼
DriftToolset（5 个 ITool，全部本地执行，无任何网络）
   list_target_types · calculate_drift · merge_sighting · plan_search · get_case
   ▼
CaseSession（有状态案例）→ DriftEngine / SightingFusion / PatternPlanner
```

- 工具参数采用宽容解析（`Args`）：坐标支持 `{lat,lon}`、`"lat,lon"`、
  中文度分秒文本；时间支持 ISO 8601 与中文表达；枚举支持中文名与枚举名。
- 编排层对工具异常返回错误信封，模型/答复层不会因单点异常崩溃；
  `DriftAssistant.InvocationLog` 记录每次调用的参数与结果 JSON，便于值班审计与评测。
- 中文 NLU 已覆盖：中文数字坐标（“北纬三十度十二分”）、度分秒符号与
  N/S/E/W 后缀、`M月D日H时m分`、上下午/“半”、`N小时前`、蒲福风级、
  节↔m/s、十六方位最长匹配、`扫海宽度X米/航速Y节/续航Z小时` 多船机切分、
  目击质量与“定位误差约100米”。时间解析专门处理了报告编号 `S01：08时40分`
  中全角冒号被误判为时刻的陷阱（有回归测试）。

在 ASP.NET / 值班系统中托管也很直接：

```csharp
var session   = new CaseSession(caseId, clock);
var model     = new StubLocalModel { Now = clock };          // 或 new OllamaLocalModel()
var assistant = new DriftAssistant(model, new DriftToolset(session).Tools);
var answer    = await assistant.HandleAsync(coordinatorUtterance);
```

---

## 5. 测试与验证

`tests/SARDrift.Core.Tests`（xUnit 2.9.3 + Microsoft.NET.Test.Sdk，依赖均在本机 NuGet 缓存）：

- `GeoMathTests`：大圆距离/方位、ENU 投影往返、方位矢量约定、四种中文坐标格式、南北/东西半球；
- `ChineseTimeParserTests`：月日时分、中文数字、相对时间、下午校正、“半”；
- `NluTests`：完整案情抽取、三船机字段（含“8小时续航”数量在前）、目击质量/σ、
  蒲福风级与节换算、事件时间不被句尾“现在”覆盖；
- `DriftModelTests`：三类剖面差异与中文识别、三分量叠加、不确定度随时长增长、
  多边形有效性、风速敏感性；
- `FusionTests`：近距目击采纳且区域缩小、30 km 偏离判离群、精确定位后验更紧、窗口外拒绝；
- `SearchPatternTests`：扩展方形覆盖半径与间距、扇形外缘间距约束、
  小而准区域选扇形、大不确定区域选扩展方形、窄扫宽单平台不可行、强制模式；
- `AgentFlowTests`：**跑完整 `DemoScenario`**，断言 4 轮对话、5 次工具调用、
  无错误信封、两份目击均采纳、最终链式推荐可行扇形、三类产物文件与 GeoJSON 合法。

当前结果：**40/40 通过（Debug 与 Release 均验证）**；`dotnet build SARDrift.sln -c Release`
0 警告 0 错误；`scripts/run-demo.sh` 端到端退出码 0 并产出全部文件。

---

## 6. 部署与二次开发说明

- **离线部署**：运行期不需要网络。构建机首次还原 NuGet 需能访问 nuget.org 或使用
  本地包缓存（本机 `~/.nuget/packages` 已有 xUnit 全套）；部署到值班网时可在
  有网机器 `dotnet publish -c Release` 后拷贝 `publish/` 与 .NET 11 运行时
  （或 self-contained 发布）。
- **参数标定**：把 `TargetProfileTable.Defaults` 替换为本辖区/本单位漂移试验或
  历史搜救反演得到的系数与偏转角；`DriftModelOptions` 可调步长、风生流系数/偏角、
  扩散系数、置信度、门限、默认 σ。
- **环境数据接入**：实现 `ICurrentProvider`（如读取本地潮汐表/海流网格 JSON），
  风场可按需要扩展为时间/空间相关的 `IWindProvider`（当前 `WindObservation` 为单次观测）。
- **接入真实本地模型**：值班网内部署 Ollama/vLLM/llama.cpp 后用
  `--model ollama`（或在宿主程序中直接 `new OllamaLocalModel(endpoint, model)`）；
  工具 JSON Schema 已随 `ToolSpec.JsonSchema` 提供，新增工具实现 `ITool` 并加入
  `DriftToolset.Tools` 即可被模型发现与调用。
- **接值班系统**：Core 是普通 .NET 类库，可被 ASP.NET Core API、Worker Service、
  WPF/WinForms 值班终端或脚本引用；`Reporting.GeoJsonWriter`/`MarkdownReport`
  可直接复用为对外/归档输出。

> 免责声明：本仓库中的漂移系数、偏转角与扩散参数为公开资料量级的教学/演示默认值，
> 不构成实际搜救决策依据；真实任务以现场气象海况、标定模型和搜救指挥决策为准。
