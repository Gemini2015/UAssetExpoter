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
| 语义 diff | **默认结构化双栏**：左 base / 右 mine 同构结构化树逐行对齐（section → 对象/图/节点 → 属性 → 列表项/值），缩进/折叠、`+` 仅右 / `−` 仅左 / `~` 双侧值 + 词级高亮、派生折叠；实体头「展开完整对象」显示两侧完整结构化内容与未变上下文；顶部切换**精简 / 完整**，「平铺两栏」开关保留 v4 扁平行对照；支持搜索、类别过滤、复制路径、深链接 |
| 节点列表 | 节点级增删/移动/属性变化（按函数图分组、过滤/搜索/明细、盲区提示）；默认「只看真实改动」 |
| Node Graph | 节点 + pin + 连线并排/叠加 diff；6 类变更高亮、上一处/下一处、聚焦变更、搜索、pin/连线明细；默认「只看真实改动」 |

**图 diff 噪声治理（R1）**：UE 重新保存资产会重排导入/导出表、重建 pin/节点对象，产生大量"看起来变了但语义没变"的
序列化噪声。图 diff 默认做以下归一化（噪声不再计入变更，也不影响退出码）：

- **对象引用解析**：节点 tagged properties 里的对象引用（`FunctionReference.MemberParent`、`EventReference.MemberParent`、
  `MacroGraphReference.*`、`Enum`、`DelegateOwnerClass`、`TargetType` 等）解析为稳定路径（如
  `/Script/Engine.KismetMathLibrary`），不再输出会随存档重编号漂移的裸 package index（如 `-32`）；
  未解析引用输出稳定占位 `<unresolved>`。
- **`ExportName` display-only**：节点内部对象名（`K2Node_CallFunction_4` → `_7`）只用于展示/匹配兜底，不算属性变化，
  差异归入 `noise.nameOnly` 计数。
- **引脚语义/显示分离**：语义字段 = `name` / `direction` / `category` / `subCategory` / `containerType` /
  `defaultValue` / `defaultObject`（其中 `category`/`subCategory` 来自 `UEdGraphPin.PinType`，pin 类型变化属真实改动）；
  显示元数据 = `friendlyName` / `isHidden` / `isNotConnectable`，后者差异归入
  `noise.pinMetadataOnly`。引脚值做归一化比较（`""` ↔ `None`、`0` ↔ `0.000000`、`1.0` ↔ `1`）。
- **身份兜底**：节点仍优先按 `nodeGuid` 匹配；引脚按 `pinGuid` → `name+direction` 两趟匹配；连线用**匹配后的逻辑身份**
  （节点配对 + 引脚配对）比较无向边，GUID 漂移不再产生假 `linksAdded/linksRemoved`。
- **集合语义**：`CustomPinProperties` 等数组属性按集合（多重集）比较，元素重排不算差异，元素增删仍算真实变化。
- **噪声计数**：`GraphDiffSummary` 增加 `NoisePositionOnly` / `NoiseNameOnly` / `NoisePinMetadataOnly`；
  HTML payload 的 `graphSummary` 增加 `noise: { positionOnly, nameOnly, pinMetadataOnly, total }` 与
  `meaningfulTotal = max(0, TotalChanges - positionOnly)`（position-only 节点计入 `nodesPositionChanged`，
  另外两类本就不在 legacy 计数内，只减一次避免双重扣减）。

真实项目语料实测（23 对可做图 diff 的蓝图/ABP 资产，修复前后同一批报告）：图 diff 变更事实 121 → 63，
其中噪声 58 → 0（噪声占比 47.9% → 0%），"有变更但全是噪声"的报告 5 → 0，真实改动 63/63 保留。

**语义 diff 图覆盖噪声治理（R2）**：语义 diff（结构化双栏/console/JSON）里与图 diff 重复的序列化噪声
归入新分类 `graphCovered`（中文「图覆盖」），精简模式隐藏、完整模式仍可见（`category=graphCovered`）：

- 图节点/图导出对象：导出名命中 `K2Node_` / `AnimGraphNode_` / `AnimState*` / `AnimGraph*` / `EdGraph*` /
  `AnimationGraph*` / `AnimationState*` / `AnimBlueprintExtension_*` 前缀的对象差异（节点重建、导出名漂移、编译派生扩展数据等）；
- 图导出的节点引用列表（`OtherExports[Name=<图导出>].Properties.Nodes[...]`）；
- 图派生统计（`Graphs[...].NodeCount/FunctionFlags/Type`）；
- `Functions[...]` 导出名尾号槽位漂移（去掉末尾 `_\d+` 后相同才算噪声；真实函数改名仍保留为语义）。

真实项目语料 27 对实测：精简可见语义变更 **9335 → 8809**（隐藏 526 条图覆盖噪声；ABP 79→8、
bp_tutorialmanager 70→0、bp_player 74→11），**真实改动误藏 0 条**（GT 110/110），完整模式变更集合、
`HasChanges`、退出码、摘要原始计数逐对不变；非蓝图输出不受影响（YAML 逐字节一致；JSON 仅新增固定分类键）。
两个边界：`bp_tutorialmanager` 语义视图为 0，真实改动由图 diff（graphSummary 19）展示；`.Properties.Nodes[`
规则对 ControlRig 也会生效（隐藏的是节点引用槽位，节点本体/Links/DefaultProperties 语义仍可见，完整模式仍可查）。

**精简 / 完整模式**：

- 精简（默认）：隐藏 UE 序列化机制噪声 —— imports 按值集合比较（只报真正新增/删除，消除索引漂移）、
  `PathSegmentStartIndex/PathSegmentCount` 等簿记、`RawSerialHash/ExtrasHash/Payloads.*` 等字节兜底（聚合计数）、
  `Package.ImportCount/ExportCount/RecordedEngineVersion` 等存档派生元信息，以及 **`graphCovered` 图覆盖噪声**（R2）。
- 完整：历史行为全量展示。模式只影响展示，不影响退出码（有任一原始差异即 exit 1）。
- 命令行对应参数 `--diff-mode=concise|full`（默认 concise），HTML 内切换不重新生成报告，选择本地记忆。

**结构化双栏（默认视图）**：

- **S0 客户端结构化树**：前端从内嵌 `semantic.changes[]` 的 path 层级现场构树（0 新增 payload），
  默认只展开有变更的分支；实体/属性/值层级 + 逐行左右对齐是「结构化」的核心。
- **S1 服务端快照**：对**被 diff 触及的对象**内嵌完整结构化快照（gzip+base64，报告仅 +0.3%/+2.2%），
  实体头「展开完整对象」时渲染两侧完整内容；未变节点灰显为上下文（受「只看变更」开关控制），
  `s=base` 删除实体右栏灰显「（已删除）」、`s=mine` 新增实体左栏灰显「（base 不存在）」。
- 派生/内部数据（编译缓存、匿名 RigVM pin 等）折叠成 `◇ … N 项`；Changed/Removed 行不会被默认折叠。
- 打开报告默认落在结构化双栏（无语义差异时回退概览）；平铺两栏保留为一键切换的高级模式。

**ABP 动画蓝图**：动画图（AnimationGraph / AnimationStateGraph / AnimationStateMachineGraph /
AnimationTransitionGraph）与 `AnimGraphNode_*` / `AnimStateNode` / `AnimStateTransitionNode` 节点同样进入
节点列表与 Node Graph；语义 diff 额外提供 `StateMachines` 语义节（机器 / EntryState / 状态 / 过渡 from→to /
过渡规则图节点 / 状态绑定动画节点 / 位置 / ErrorMsg）。ABP_10001 实测：**60 图 / 277 节点 / 529 pins / 450 条有向连线**。

非蓝图资产（DataTable/网格/纹理等）只有语义 diff 可用，图视图显示降级说明；空图/cooked 资产同样有明确提示。

> 本节截图使用脱敏后的演示数据：内容路径统一为 `/Game/Demo/...`，资产名替换为
> `BP_Sample_Player` / `ABP_Sample_Anim` / `CR_Sample_Rig`，不代表真实工程目录结构与命名。

![概览：语义与图差异 dashboard](images/blueprint-graph-diff-overview.png)

![结构化双栏语义 diff：默认视图（左 base / 右 mine 同构树逐行对齐）](images/structured-two-pane.png)

![展开完整对象：两侧完整结构化内容 + 灰色未变上下文](images/structured-expanded-object.png)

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
| 结构化 / 平铺两栏切换 | 语义页「结构化双栏 / 平铺两栏」开关 |
| 展开完整对象 / 上下文 | 实体头「展开完整对象」按钮；「只看变更」开关控制未变上下文显示 |
| Node Graph 缩放 | 滚轮 / `+` `-`；`0` 看全图（Fit） |
| 聚焦变更节点包围盒 | `F` |
| 上一处 / 下一处变更 | `[` / `]`（按钮显示 `i/N`） |
| 节点搜索 | `/`（Enter 定位） |
| 只看真实改动（节点列表 / Node Graph，默认开启） | 工具栏开关；关闭后显示噪声项并标注原因；选择本地记忆 |
| 「函数图」下拉过滤（Node Graph） | 随「只看变更 / 只看真实改动」收起无变化图；当前图被隐藏自动切到第一个有变更图；下拉旁显示「已隐藏 N 个无变化图」；深链接目标以「（筛选外）」保留 |
| 清除选中 | `Esc` |
| 语义 diff 搜索 / 类别过滤 / 复制路径 | 页面控件 |

Node Graph 默认**聚焦变更节点包围盒**（大图/有变更时），避免整图 Fit 后太小；可 `0` 看全图。
并排模式下两侧缩放/平移同步；可切换叠加（Overlay）模式、只看有变更的节点。
报告支持深链接：`#overview`、`#semantic`、`#semantic:binary`、`#semantic:changed:full`（附带模式）、
`#level2`、`#level3:<图序号>`（自动化/截图用）；结构化视图专属：`#semantic:struct`、`#semantic:flat`、
`#semantic:struct:entity:<urlencoded entityKey>`（自动展开该实体完整对象快照）。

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
   （如 `Transition (AnimStateTransitionNode_3)`）；所有图节点的对象引用属性统一解析为稳定路径
   （R1；此前仅动画图解引用），标题启发式会跳过裸索引等未解析值；
4. **ABP 状态机语义**：`AnimGraph/AnimStateMachineExtractor` 由 StateMachineGraph / 状态与过渡节点 /
   过渡 Extras pin 连线还原 `StateMachines` 语义节（states + from→to + 规则图节点摘要 + 绑定动画节点），
   进入导出树后由既有 DiffEngine 自动参与语义 diff；
5. **图语义 diff**：按 `nodeGuid` 匹配节点、`pinGuid`→`name+direction` 匹配 pin；`ExportName` display-only，
   引脚语义/显示字段分离并做值归一化，连线按匹配后逻辑身份比较无向边（R1 噪声治理），输出
   `GraphDiffSummary`（含 `NoisePositionOnly/NoiseNameOnly/NoisePinMetadataOnly` 噪声计数）；
6. **结构化双栏**：前端从 `semantic.changes[]` 的 path 层级现场构建结构化树（S0，0 新增 payload：
   实体/属性/值层级、逐行对齐、折叠/派生折叠/友好值）；服务端 `Presentation/SnapshotBundleBuilder` 对
   被 diff 触及的对象生成完整结构化快照（marked JSON tree，变更叶子 `["@",left,right,rawRef]`），
   gzip+base64 后作为 `presentation.snapshots` 附加进内嵌 JSON（缺省时不出现，旧报告兼容），供
   「展开完整对象/上下文」使用；
7. **报告**：把两侧数据、图 diff 摘要、**完整语义变更条目（含精简/完整两种口径）**与结构化快照内嵌进单文件 HTML
   （内嵌压缩后的 viewer 资源），浏览器端渲染结构化双栏/平铺两栏/图视图与交互；报告内嵌图文档会裁剪等价默认值以减小体积。

性能（UE 5.6.1、本机实测）：131 节点蓝图解码约 7–12ms/资产；ABP_10001（60 图 / 277 节点）图提取与
图 diff 约 0.5–1s/资产；HTML 报告生成 ABP 约 2.3s / CR 约 2.3s（含图提取与快照构建；快照构建本身
ABP 0.8ms / CR 5.5ms）；报告体积 ABP 约 1.17MB（含全部动画节点图数据）、CR_10001 约 503KB、
普通蓝图/DataTable 报告通常 100–500KB；结构化视图首屏 DOM 行 ABP 126 / CR 190。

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
- 节点标题为启发式（如函数/变量 member name），仅用于展示，不参与差异判定；R1 对象引用解析后
  常见节点（CallFunction / MacroInstance 等）标题已可读，未解析引用会退化为 `ExportName`；
- **噪声口径**：仅 `ExportName` 漂移、仅引脚显示元数据变化属于纯噪声，不计入 `HasChanges`（CLI 退出码为 0），
  但仍出现在 `graphSummary.noise` 计数中；仅节点位置变化会计入 `nodesPositionChanged`（`meaningfulTotal`
  会扣除 positionOnly），报告默认「只看真实改动」时折叠显示；节点身份仍以 `nodeGuid` 为主，
  GUID 发生变化（而非引脚/连线 GUID）的节点仍按新增/删除处理；
- 大图可读性：Node Graph 默认聚焦变更包围盒，可 `F`/`[` `]`/缩放/搜索；超大蓝图（上千节点）渲染性能有限；
- 同名动画图（35 个 `Transition`）显示为 `Transition (AnimStateTransitionNode_N)`（稳定、可读，但与编辑器内图名不同）；
- **结构化双栏范围**：完整对象快照只对「被 diff 触及的对象」内嵌（单实体 ≤16KB；`AnimBlueprintExtension_*`
  等编译派生实体不嵌），未改动对象只显示变更行与祖先层级；CR 匿名 RigVM pin 在 P0 显示导出名（`A#38`），
  可读 owner 名（如 `AddShoulderL.A`）属 P1 元数据增强；
- **P2 规划**：最早期版本「导出两份 YAML 用外部工具看结构化文本」仍可用 `diff --gui`；内置「原始 YAML 全文
  两栏」对照模式尚未实现（P2），当前以对象/属性语义树替代全文文本对照；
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
| `src/UAssetExporter/Presentation/` | S1 结构化快照构建（`SnapshotBundleBuilder`/`ExportTreeNavigator`/`ReportValueFormatter`） |
| `src/UAssetExporter/BlueprintGraph/Render/GraphHtmlReport.cs` | HTML 报告生成入口（内嵌 JSON：完整语义 changes + 双模式计数 + 图文档 + 结构化快照 + 摘要） |
| `src/UAssetExporter/Resources/GraphViewer/` | 内嵌 viewer 资源（压缩产物：模板/JS/CSS，含结构化双栏/平铺两栏/图视图；不设体积硬上限） |
| `src/UAssetExporter/TortoiseDiffSetup.cs` | Tortoise diff viewer 注册（`--tortoise` 命令） |
| `tools/graph-viewer/` | viewer **可读源码**（`app.js`/`structured.cjs`/`diff.js`） + terser/csso 压缩脚本（改 UI 时改这里） |
| `tests/UAssetExporter.Tests/Graph*Tests.cs`、`AnimGraphTests.cs`、`DiffModeTests.cs`、`PresentationSnapshotTests.cs` | 图提取/图 diff/HTML/ABP/精简模式/S1 快照回归测试 |

## 6. 验证

- 解码结果已与 UE 编辑器 commandlet 导出的 ground truth 在 8 个资产上逐项一致（图/节点/pin/连线与位置：
  311 节点 / 1249 pin / 662 有向连线）；`title`（启发式 vs 引擎运行时文本）与 1 处夹具缺依赖导致的
  `defaultObject` 空值为**已知非语义差异**，详见 `docs/blueprint-diff-feasibility.md` §6.1；
- ABP_10001 真实版本对：图提取 60 图 / 277 节点 / 529 pins / 450 条有向连线；状态机未改的版本对
  `StateMachines` 差异 = 0、Locomotion 图 JSON 两侧一致；lead 提供的「交换过渡 pin 块」mutant 在默认精简模式
  输出 8 条 from→to 语义变化（exit 1），Node Graph 同时报告 pin/连线变化；
- **结构化双栏（第五轮 P0）**：ABP_10001 默认结构化视图 126 行 / 11 实体组（默认激活 semantic tab），
  CR_10001 190 行 / 39 实体组；`presentation.snapshots` ABP 9 实体 / 46 个变更 4 元组 / 559 节点
  （gzip 2,468B → base64 3,292 字符）、CR 151 实体 / 803 个 4 元组 / 1,662 节点（gzip 8,276B → base64 11,036 字符）；
  报告增量 ABP +0.30% / CR +2.24%；实体快照 join 100%（ABP 9/9、CR_10001 151/151、CR_10003 151/151），
  rawRef 抽查越界 0；平铺两栏回归 79/803 行 `.sem-row`，稳定标记与文案保留；无语义差异回退概览；
- 生产化回归：`dotnet test tests/UAssetExporter.Tests` 全绿 —— **188 用例**（174 基线 + 14 新增），
  覆盖提取基线、图 diff、HTML 结构化双栏/平铺两栏/双模式/体积/无外链、CLI 退出码矩阵、Tortoise 模式、
  ABP 状态机、CR 安全解析等价性、S1 快照 schema/rawRef/确定性等；另有前端 `node --test` 19 用例；
- 独立验证由独立代理执行（构建/测试/CLI/Tortoise/HTML headless/体积与性能/代码审查），
  本轮证据见 `artifacts/tmp/verify/round5/REPORT.md`（本地记录，不入库）。