# 蓝图 node graph diff / 完整 uasset diff 可视化

> 本文说明 UAssetExporter 的 HTML 可视化 diff 能力：如何生成、报告里有什么、如何交互、支持范围与限制。
> 设计依据与可行性论证见 `docs/blueprint-diff-feasibility.md`（Round-1 调研报告）。

## 1. 能力概览

`UAssetExporter diff` 支持生成**单文件自包含 HTML 报告**（无需服务器、无外网依赖，双击即可用浏览器查看）：

| 入口 | 用途 |
|---|---|
| `diff --format=html --output=report.html` | 通用：显式生成 HTML 报告（CI/手动） |
| `diff --output=report.html`（无 `--format`） | 自动按 html 处理 |
| `diff --tortoise` | TortoiseSVN/TortoiseGit 集成：生成报告到 `%TEMP%` 并用默认浏览器打开；退出码恒 0 |
| `UAssetExporter setup` | 注册 Tortoise diff viewer（命令带 `--tortoise`）；升级后需重跑一次 |

报告提供**完整的 uasset diff**，四个视图：

| 视图 | 内容 |
|---|---|
| 概览 | 语义差异与图差异摘要、分类计数、当前「精简/完整」模式与隐藏条数、前 10 条变更直达、图 diff 每图计数 |
| 语义 diff | **Tortoise 风格左右两栏**（左 base / 右 mine，按对象分段对齐、Changed 词级高亮、单滚动容器同步滚动；Added 仅右、Removed 仅左）；支持搜索、类别过滤、复制路径、深链接；顶部一键切换**精简 / 完整**（默认精简，不重新生成报告） |
| 节点列表 | 节点级增删/移动/属性变化（按函数图分组、过滤/搜索/明细、盲区提示） |
| Node Graph | 节点 + pin + 连线并排/叠加 diff；6 类变更高亮、上一处/下一处、聚焦变更、搜索、pin/连线明细 |

**精简 / 完整模式**：

- 精简（默认）：隐藏 UE 序列化机制噪声 —— imports 按值集合比较（只报真正新增/删除，消除索引漂移）、
  `PathSegmentStartIndex/PathSegmentCount` 等簿记、`RawSerialHash/ExtrasHash/Payloads.*` 等字节兜底（聚合计数）、
  `Package.ImportCount/ExportCount/RecordedEngineVersion` 等存档派生元信息。
- 完整：历史行为全量展示。模式只影响展示，不影响退出码（有任一原始差异即 exit 1）。
- 命令行对应参数 `--diff-mode=concise|full`（默认 concise），HTML 内切换不重新生成报告，选择本地记忆。

**ABP 动画蓝图**：动画图（AnimationGraph / AnimationStateGraph / AnimationStateMachineGraph /
AnimationTransitionGraph）与 `AnimGraphNode_*` / `AnimStateNode` / `AnimStateTransitionNode` 节点同样进入
节点列表与 Node Graph；语义 diff 额外提供 `StateMachines` 语义节（机器 / EntryState / 状态 / 过渡 from→to /
过渡规则图节点 / 状态绑定动画节点 / 位置 / ErrorMsg）。ABP_10001 实测：**60 图 / 277 节点 / 529 pins / 450 条有向连线**。

非蓝图资产（DataTable/网格/纹理等）只有语义 diff 可用，图视图显示降级说明；空图/cooked 资产同样有明确提示。

![概览：语义与图差异 dashboard](images/blueprint-graph-diff-overview.png)

![语义 diff：Tortoise 风格左右两栏（默认精简）](images/semantic-diff-two-pane.png)

## 2. 快速开始

### 2.1 TortoiseSVN / TortoiseGit

```powershell
# 用发布后的 exe 运行一次（会注册 .uasset / .umap 的 diff viewer）
UAssetExporter.exe setup
```

之后在 TortoiseSVN/TortoiseGit 中对 `.uasset`/`.umap` 执行 **Diff**，会自动生成 HTML 报告并用默认浏览器打开。
报告位于 `%TEMP%\UAssetExporter\tortoise\<8位hash>\diff.html`（同一资产对重复 diff 覆盖同一文件）。

- 升级到本版本后请**重新运行 setup** 迁移旧命令（旧注册命令不带 `--tortoise`）。
- 不想自动打开浏览器（无头/测试）：设置环境变量 `UASSET_EXPORTER_DISABLE_GUI=1`，只生成报告。
- 仍可手动使用旧外部 diff 工具模式：`diff --gui`。

### 2.2 命令行

```powershell
# 生成单文件 HTML 报告
UAssetExporter diff --base=old.uasset --mine=new.uasset --format=html --output=diff.html

# --output 以 .html/.htm 结尾时自动按 html 处理
UAssetExporter diff --base=old.uasset --mine=new.uasset --output=diff.html

# Tortoise 模式（打开浏览器；DISABLE_GUI=1 时只写文件）
UAssetExporter diff --base=old.uasset --mine=new.uasset --tortoise
```

- 退出码：`0` 无差异；`1` 有差异（语义 diff 或图 diff 任一有变化）；`2` 解析/生成错误。
  `--tortoise` 模式除参数错误（2）外恒返回 0（Tortoise 兼容）。
- `--tortoise` 与 `--format/--output/--quiet/--gui` 互斥。
- 报告写入 `--output` 指定路径；未指定时输出到 stdout（建议总是给 `--output`）。

### 2.3 报告交互

| 操作 | 快捷键 |
|---|---|
| 切 tab（概览/语义 diff/节点列表/Node Graph） | `1` `2` `3` `4` |
| 语义 diff 精简 / 完整切换 | 顶部「精简 / 完整」按钮或语义页说明条按钮 |
| Node Graph 缩放 | 滚轮 / `+` `-`；`0` 看全图（Fit） |
| 聚焦变更节点包围盒 | `F` |
| 上一处 / 下一处变更 | `[` / `]`（按钮显示 `i/N`） |
| 节点搜索 | `/`（Enter 定位） |
| 清除选中 | `Esc` |
| 语义 diff 搜索 / 类别过滤 / 复制路径 | 页面控件 |

Node Graph 默认**聚焦变更节点包围盒**（大图/有变更时），避免整图 Fit 后太小；可 `0` 看全图。
并排模式下两侧缩放/平移同步；可切换叠加（Overlay）模式、只看有变更的节点。
报告支持深链接：`#overview`、`#semantic`、`#semantic:binary`、`#semantic:changed:full`（附带模式）、
`#level2`、`#level3:<图序号>`（自动化/截图用）。

![Node Graph：默认聚焦变更、连线变更明细](images/blueprint-graph-diff-level3.png)
![ABP 状态机图 diff：Locomotion 状态机（左 base / 右 mine）](images/anim-state-machine-graph.png)

## 3. 工作原理

1. **解析**：统一 `Parsing/AssetLoader` 两阶段安全解析（先包级结构，再按 UAssetAPI 相同依赖顺序逐导出）；
   ControlRig 的 `RigVMLink`/`RigHierarchy`/`RigVM` 等无自定义序列化支持的类 fail-closed 保留原始字节；
2. **语义 diff**：原有对象树比较（CDO/组件/导入/载荷等）→ `DiffReport`（Added/Removed/Changed/Ignored/Binary），
   并按「精简/完整」分类为 `semantic / imports / serialization / binaryFallback / derivedSaveMetadata`；
3. **图提取**：识别 `UEdGraph` 及 AnimationGraph 家族图导出与图节点（NodeGuid/NodePosX-Y/类名/属性；
   ABP 节点含 `AnimGraphNode_*` / `AnimStateNode` / `AnimStateTransitionNode`），
   从 `NormalExport.Extras` 静态解码每个节点的 `UEdGraphPin` 数组与 `LinkedTo` 拓扑
   （pin 身份 = `(nodeGuid, pinGuid)`），形成 `GraphDocument`；动画图同名图按外层节点名唯一化
   （如 `Transition (AnimStateTransitionNode_3)`），动画节点对象引用解析为稳定路径；
4. **ABP 状态机语义**：`AnimGraph/AnimStateMachineExtractor` 由 StateMachineGraph / 状态与过渡节点 /
   过渡 Extras pin 连线还原 `StateMachines` 语义节（states + from→to + 规则图节点摘要 + 绑定动画节点），
   进入导出树后由既有 DiffEngine 自动参与语义 diff；
5. **图语义 diff**：按 `nodeGuid` 匹配节点、`(nodeGuid,pinGuid)` 匹配 pin、无向逻辑边去重后比较连线，
   输出 `GraphDiffSummary`；
6. **报告**：把两侧数据、图 diff 摘要、**完整语义变更条目（含精简/完整两种口径）**内嵌进单文件 HTML
   （内嵌压缩后的 viewer 资源），浏览器端渲染两栏语义 diff 与交互。报告内嵌图文档会裁剪等价默认值以减小体积。

性能（UE 5.6.1、本机实测）：131 节点蓝图解码约 7–12ms/资产；ABP_10001（60 图 / 277 节点）图提取与
图 diff 约 0.5–1s/资产；典型蓝图报告约 460KB，ABP 报告约 1.1MB（含全部动画节点图数据），非蓝图报告约 115KB；
CR_10001 语义 diff 约 1–2s / 峰值 63MB（原先 UAssetAPI 内存放大无法生成）。

## 4. 支持范围与限制

- **只支持编辑器保存的 loose `.uasset`**：cooked/发布包中蓝图图数据会被剥离，无法做 node graph diff；
- **ABP 动画蓝图**：AnimationGraph 家族图类是图 diff 的一等公民；但「不可见 + 未连线 + 无默认值」的隐藏占位 pin
  （如 `K2Node_PromotableOperator.ErrorTolerance`）会被过滤以避免跨保存环境的 GUID 伪差异；
  过渡规则图目前只提供节点摘要（规则图内部连线变化看 Node Graph 视图）；
- **ControlRig**：`RigVMLink`/`RigHierarchy`/`RigVM` 等 UAssetAPI 无自定义序列化支持的类按原始字节处理
  （`RawSerialHash`），不参与图解码；其余导出正常语义解析；
- 实测引擎版本：**UE 5.6.1**（`--engine-version=5.0..5.6` 走同一解码器与版本门控，旧版布局未实测覆盖）；
  包内缺失 CustomVersion 条目时按“现代布局假设 + warning”解析（fail-open），关键布局不可识别时失败并告警；
- `--ignore/--ignore-file/--ignore-payloads` **只作用于语义 diff**，不改变图 diff；
- 非蓝图资产：报告正常生成，图视图显示降级提示；语义 diff 完整可用；
- 节点标题为启发式（如函数/变量 member name），仅用于展示，不参与差异判定；
- 大图可读性：Node Graph 默认聚焦变更包围盒，可 `F`/`[` `]`/缩放/搜索；超大蓝图（上千节点）渲染性能有限；
- 同名动画图（35 个 `Transition`）显示为 `Transition (AnimStateTransitionNode_N)`（稳定、可读，但与编辑器内图名不同）；
- Tortoise 模式依赖系统默认浏览器；报告写在 `%TEMP%` 下（同资产对覆盖同一文件），不会自动清理；
- 报告为单文件自包含：不得引入外链；如用浏览器“打印为 PDF”可得到静态存档；
- 不做三路合并（merge）。

## 5. 相关文件

| 路径 | 说明 |
|---|---|
| `src/UAssetExporter/BlueprintGraph/` | 静态解码、图提取、图语义 diff（`GraphCodec/PinDecoder/VersionGates/BlueprintGraphExtractor/GraphDiffEngine`） |
| `src/UAssetExporter/AnimGraph/` | ABP 动画状态机语义提取（`AnimStateMachineExtractor`：机器/状态/过渡 from→to/规则图/绑定动画节点） |
| `src/UAssetExporter/Parsing/` | 统一加载入口 `AssetLoader` + 两阶段安全解析（ControlRig 病态类回退、内存预算） |
| `src/UAssetExporter/Diff/` | 对象树 diff、精简/完整分类（`ConciseDiffRules/DiffClassification`）、格式化器 |
| `src/UAssetExporter/BlueprintGraph/Render/GraphHtmlReport.cs` | HTML 报告生成入口（内嵌 JSON：完整语义 changes + 双模式计数 + 图文档 + 摘要） |
| `src/UAssetExporter/Resources/GraphViewer/` | 内嵌 viewer 资源（压缩产物：模板/JS/CSS，含两栏语义 diff 与模式切换） |
| `src/UAssetExporter/TortoiseDiffSetup.cs` | Tortoise diff viewer 注册（`--tortoise` 命令） |
| `tools/graph-viewer/` | viewer **可读源码** + terser/csso 压缩脚本（改 UI 时改这里） |
| `tests/UAssetExporter.Tests/Graph*Tests.cs`、`AnimGraphTests.cs`、`DiffModeTests.cs` | 图提取/图 diff/HTML/ABP/精简模式回归测试 |

## 6. 验证

- 解码结果已与 UE 编辑器 commandlet 导出的 ground truth 在 8 个资产上逐项一致（图/节点/pin/连线与位置：
  311 节点 / 1249 pin / 662 有向连线）；`title`（启发式 vs 引擎运行时文本）与 1 处夹具缺依赖导致的
  `defaultObject` 空值为**已知非语义差异**，详见 `docs/blueprint-diff-feasibility.md` §6.1；
- ABP_10001 真实版本对：图提取 60 图 / 277 节点 / 529 pins / 450 条有向连线；状态机未改的版本对
  `StateMachines` 差异 = 0、Locomotion 图 JSON 两侧一致；lead 提供的「交换过渡 pin 块」mutant 在默认精简模式
  输出 8 条 from→to 语义变化（exit 1），Node Graph 同时报告 pin/连线变化；
- 生产化回归：`dotnet test tests/UAssetExporter.Tests` 全绿 —— **174 用例**（基线 119 + 本轮新增 55），
  覆盖提取基线、图 diff、HTML 两栏/双模式/体积/无外链、CLI 退出码矩阵、Tortoise 模式、ABP 状态机、
  CR 安全解析等价性与精简/完整分类；约 68s；
- 独立验证由独立代理执行（构建/测试/CLI/Tortoise/HTML 截图/CR 内存与耗时/代码审查），
  本轮证据见 `artifacts/tmp/verify/REPORT.md`（本地记录，不入库）。