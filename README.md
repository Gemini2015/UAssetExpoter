# UAssetExporter

将 Unreal Engine 的 `.uasset` / `.umap` 导出为可读 YAML，并直接对两个资产做**语义化 diff**，
便于版本对比、内容审查和接入 TortoiseSVN / TortoiseGit。

## 功能特性

- **导出**：uasset/umap → 结构化 YAML，覆盖属性、DataTable 行、蓝图节点、动画蓝图状态机、蓝图字节码、
  Import Table、包级载荷（BulkData / Trailer / AdditionalFiles）等。
- **内置 diff**：无需外部工具即可输出可读的语义化差异报告（console / text / markdown / json / html），
  带明确退出码（CI 可直接使用）、glob 忽略规则、二进制载荷单独分区。
- **精简 / 完整两种语义 diff 模式**：默认**精简**，自动隐藏 UE 序列化机制引入的噪声（imports 索引漂移、
  `PathSegmentStartIndex` 等簿记字段、`RawSerialHash` 等字节兜底、存档派生元信息），只留人类主动改动的语义差异；
  `--diff-mode=full` 可看全部历史行为数据。HTML 报告内可一键切换并显示隐藏条数。
- **结构化双栏语义 diff（默认视图）**：`diff --format=html` 生成的单文件 HTML 报告，语义 diff 默认即
  **结构化双栏**——左 BASE / 右 MINE 同构结构化树逐行对齐（对象 → 属性 → 列表项 → 值，缩进/折叠/词级高亮），
  每行人类可读（值友好化、原始值 tooltip）；派生/内部数据折叠成 `◇ … N 项`；实体头可「展开完整对象」查看
  两侧完整结构化内容与未变上下文（服务端压缩快照，gzip+base64 内嵌，报告体积仅 +0.3%/+2.2%）。
  平铺两栏（v4 的扁平行视图）完整保留为一键切换的高级模式。
- **蓝图 / 动画蓝图 node graph 可视化 diff**：同一份单文件 HTML 报告还提供档 2 节点列表 diff、
  档 3 节点/pin/连线拓扑 diff；ABP 的 AnimationGraph / AnimationStateMachineGraph / AnimationStateGraph /
  AnimationTransitionGraph 已在覆盖范围内（ABP_10001 实测 60 图 / 277 节点 / 450 条连线）；离线静态解析 Extras，
  无需 UE 编辑器；详见 [docs/blueprint-graph-diff.md](docs/blueprint-graph-diff.md)。
- **蓝图 diff 噪声治理（R1）**：图 diff 不再被 UE 序列化机制淹没——节点属性里的对象引用
  （`MemberParent` / `MacroGraphReference.*` / `Enum` 等）统一解析为稳定路径；`ExportName` 降级为 display-only；
  引脚按「语义字段 vs 显示元数据」分离并做值归一化（`""`/`None`、数值文本）；连线按**匹配后的逻辑身份**比较
  （GUID 漂移不再产生假增删）；`CustomPinProperties` 按集合比较（重排不算差异）。纯噪声不再计入变更
  （不影响 `HasChanges`/退出码），HTML 报告与 Node Graph/节点列表默认「只看真实改动」，并按
  `positionOnly / nameOnly / pinMetadataOnly` 分类计数。真实项目语料 23 对可图 diff 资产实测：噪声事实 **58 → 0**、
  纯噪声报告 **5 → 0**，63 条真实改动全部保留。
- **语义 diff 图覆盖噪声治理（R2）**：语义 diff 里与图 diff 重复的序列化噪声归入新分类 `graphCovered` 并在精简模式隐藏
  （完整模式仍可见）——图节点/图导出对象（`K2Node_*` / `AnimGraphNode_*` / `AnimState*` / `EdGraph*` /
  `AnimBlueprintExtension_*` 等）、图导出 `Nodes` 引用列表、`Graphs[...]` 派生统计、`Functions[...]` 导出名尾号漂移。
  真实项目语料 27 对实测：精简可见语义变更 **9335 → 8809**（隐藏 526 条图覆盖噪声；ABP 79→8、bp_tutorialmanager 70→0、
  bp_player 74→11），**真实改动误藏 0 条**（GT 110/110），完整模式/退出码/摘要原始计数逐对不变；非蓝图输出不受影响
  （JSON 仅新增固定分类键 `graphCovered`）。
- **ABP 动画状态机语义 diff**：导出树新增 `StateMachines` 语义节（状态机名 / EntryState / 状态 / 过渡 from→to /
  过渡规则图节点 / 状态绑定动画节点 / 位置 / ErrorMsg），默认精简模式即可看到状态机与过渡连线的真实变化，
  不再只有 `AnimBlueprintExtension_StateMachine.RawSerialHash`。
- **ControlRig 安全解析**：两阶段容错解析使 CR_10001 / CR_10003 从「UAssetAPI 内存放大 → 无法 diff」变为
  约 1–2s / 峰值几十 MB 的语义 diff（`RigVMLink` / `RigHierarchy` / `RigVM` 等 UAssetAPI 无法语义解码的类，
  fail-closed 回退为原始字节 hash，不再拖爆进程）。
- **兜底覆盖**：对 UAssetAPI 无法语义解码的二进制载荷输出稳定 hash（`RawDataHash` / `RawSerialHash` /
  `Payloads.*` / `ExtrasHash`），保证网格、纹理、音频等大块数据的变化不会被静默丢失。
- **InstancedStruct 语义解码**：UAssetAPI 1.1.0 对 `FInstancedStruct` 没有自定义序列化支持，只会给出整段字节
  （`RawStructPropertyData`）。工具按「结构体引用 + payload 长度 + tagged property 列表」把它解成
  `Struct` / `Properties` 语义节点，内部改动可见，且名字表 / 导入表索引漂移不再产生伪差异；布局不符时回退字节级 hash。
- **Tortoise 集成**：一条 `setup` 命令注册为 `.uasset` / `.umap` 的 diff viewer；Tortoise 里 Diff 打开的
  单文件报告默认即结构化双栏 + 精简的完整 diff（并可切平铺两栏/完整模式）。
- **健壮性**：解析看门狗 + 两阶段安全解析（内存预算 / 单导出容错）防止异常资产拖垮机器；临时文件并发安全；确定性输出。

### 导出覆盖范围

| 数据类型 | 导出方式 |
|---------|---------|
| Export 对象属性 | 完整序列化为 YAML（覆盖 UAssetAPI 1.1.0 全部 129 个 PropertyData 子类） |
| DataTable 行数据 | 完整序列化，行键排序，行增删/值变化均可检测 |
| 蓝图节点（K2Node/EdGraph） | 输出属性与 `Owner` 归属；`full` 模式额外输出未解码字节的 `ExtrasHash`（含 pin/连线数据） |
| 动画蓝图图（AnimGraph/StateMachine/Transition） | 识别 AnimationGraph 家族图类与 `AnimGraphNode_*` / `AnimState*Node` 节点，静态解码 pin/连线（ABP 60 图 / 277 节点 / 450 连线实测） |
| 动画状态机语义 | `StateMachines` 节：机器 / EntryState / states / from→to transitions / 规则图节点 / 绑定动画节点 / 位置 / ErrorMsg |
| ControlRig（RigVM） | 常规导出语义解析；`RigVMLink` / `RigHierarchy` / `RigVM` 三类 UAssetAPI 自定义序列化导出回退原始字节 hash（fail-closed，不拖爆内存） |
| 蓝图字节码 | `nodeCount` / `bytecodeSize` / `bytecodeHash`（`full` 模式额外输出节点类型列表） |
| Import Table（外部依赖） | 去重 + 排序后的完整路径列表（普通资产与蓝图都输出） |
| RawExport 原始数据 | `RawDataHash` + `RawDataSize`（如骨骼网格/静态网格主体数据） |
| 无法语义覆盖的 Export 字节 | `RawSerialHash` + `RawSerialSize` 兜底 |
| NormalExport 附加字节 | `ExtrasHash` + `ExtrasSize`（`full` 模式输出全部；`minimal` 模式仅不透明导出） |
| 包级载荷 | `Payloads.BulkData` / `Payloads.Trailer` / `Payloads.AdditionalFiles`（hash + 大小） |
| 包元信息 | `Package`（引擎版本、ObjectVersion、PackageFlags、Import/Export 数量） |
| 引用 | 硬引用 `TObjectPtr[...]`、软引用 `TSoftObjectPtr[...]`、Delegate/Weak/Class/Interface 等 |
| InstancedStruct（`FInstancedStruct`） | 原始字节解码为 `Struct`（内部结构体路径）+ `Properties`（tagged property 列表）；布局不符时回退字节级 hash |
| 大字节数组 / 未知二进制属性 | 确定性 hash + 大小（不再是无信息占位） |

### diff 能力

- 按对象模型递归比较（不是逐行文本 diff）：字典按键、列表按 `Owner/Name`、`Name` 或 `Name/Class`
  身份匹配；导出增删、属性改动、载荷变化分别归类。
- 输出分区：`Added` / `Removed` / `Changed` / `Binary payload changes`，末尾给出汇总。
- **精简 / 完整模式**（`--diff-mode=concise|full`，默认 `concise`）：
  - **精简**：隐藏 UE 序列化机制噪声 —— imports 改为按值集合比较（只报真正新增/删除的 import 路径，
    不再有索引漂移）、`PathSegmentStartIndex` / `PathSegmentCount` 等 FPropertyPathSegment 簿记、
    `RawSerialHash` / `ExtrasHash` / `Payloads.*` 等字节兜底差异（聚合为计数）、
    `Package.ImportCount/ExportCount/NameCount/RecordedEngineVersion` 等存档派生元信息；
    列表末尾显示「隐藏 N 条」及分类明细。
  - **完整**：历史行为，全量展示（含 `Imports[110]` 等按下标比较的条目与二进制分组）。
  - 只看**展示**、不改差异判定：两种模式下只要存在任一原始差异，退出码同为 `1`；`--ignore*` 仍优先于模式展示。
- **完整 uasset diff 可视化（`--format=html` / `--tortoise`）**：单文件 HTML 报告，四个视图：
  - **概览**：语义差异与图差异摘要、分类计数、当前模式与隐藏条数、前 10 条变更直达；
  - **语义 diff**：默认**结构化双栏**——左 BASE / 右 MINE 同一棵结构化树逐行对齐（对象/图/节点 → 属性 →
    列表项 → 值），`+` 仅右、`−` 仅左、`~` 两侧值 + 词级高亮，空侧细窄占位；支持缩进/折叠、派生折叠、
    搜索/分类过滤/复制路径/深链接，顶部可切换精简 / 完整（默认精简）；实体头「展开完整对象」显示两侧完整
    结构化内容与未变上下文（压缩快照）；「平铺两栏」开关保留 v4 的扁平行高级视图；
  - **节点列表**：节点增删/移动/属性变化（档 2）；
  - **Node Graph**：节点 + pin + 连线并排/叠加可视化，6 类变更高亮、上一处/下一处、聚焦变更、搜索与明细（档 3）；
    动画蓝图的状态机 / 动画 / 过渡图与蓝图函数图一并覆盖。
  非蓝图/空图/cooked 资产自动降级并提示。
- 退出码：`0` 无差异、`1` 有差异（语义 diff 或图 diff 任一有变化）、`2` 出错（报告模式；GUI/Tortoise 模式除参数错误（2）外恒返回 0）。
  忽略规则：`--ignore=<glob>`（可重复）、`--ignore-file=<path>`、`--ignore-payloads`（只作用于语义 diff，不影响图 diff）。

### 蓝图 / 动画蓝图 node graph 可视化 diff

`diff --format=html`（或 Tortoise 模式 `--tortoise`）会在语义 diff 之外，**离线静态解析**两个资产的蓝图图数据
（节点/pin/连线）并生成单文件自包含 HTML 报告：概览 / 完整语义 diff / 节点列表 / Node Graph 四个视图。
无需 UE 编辑器、无外网依赖，双击即可在浏览器中查看；非蓝图/空图资产自动降级。
动画蓝图（ABP）的 AnimationGraph、AnimationStateGraph、AnimationStateMachineGraph、AnimationTransitionGraph
以及 `AnimGraphNode_*` / `AnimStateNode` / `AnimStateTransitionNode` 等节点也在覆盖范围内，状态机与过渡连线变化
会同时出现在语义 diff（`StateMachines` 节）和 Node Graph 视图；ABP_10001 实测 60 图 / 277 节点 / 529 pins / 450 条有向连线。

图 diff 默认消除 UE 序列化噪声（R1）：节点对象引用解析为稳定路径、`ExportName` 仅展示、引脚语义字段与显示元数据分离、
连线按匹配后逻辑身份比较；节点列表与 Node Graph 默认「只看真实改动」，噪声项折叠并显示「已隐藏 N 处噪声」，
概览卡片显示「真实改动 Y / 噪声 Z」。纯噪声（仅内部命名/引脚显示元数据变化）在图 diff 层面不计入
`HasChanges`，因此也不影响依赖图 diff 的退出码（语义 diff 仍按原口径判定）。

Node Graph 的「函数图」下拉会按过滤开关自动收起无变化图：默认（「只看真实改动」开）只列出有真实改动的图，
勾选「只看变更」可把仅有噪声变化的图也列出来；当前查看的图被过滤时自动切到第一个有变更的图，
下拉旁显示「已隐藏 N 个无变化图」；深链接 `#level3:<图序号>` 指向的无变化图会以「（筛选外）」保留，便于自动化截图。
详见 [docs/blueprint-graph-diff.md](docs/blueprint-graph-diff.md)。

> 本节截图使用脱敏后的演示数据：内容路径统一为 `/Game/Demo/...`，资产名替换为
> `BP_Sample_Player` / `ABP_Sample_Anim` / `CR_Sample_Rig`，不代表真实工程目录结构与命名。

![概览：语义与图差异 dashboard](docs/images/blueprint-graph-diff-overview.png)

![Node Graph diff：默认聚焦变更，显示连线变动与明细](docs/images/blueprint-graph-diff-level3.png)

![ABP 动画状态机图 diff：Locomotion 状态机（左 base / 右 mine）](docs/images/anim-state-machine-graph.png)

### 结构化双栏语义 diff（默认视图）

`--format=html` / `--tortoise` 报告的语义 diff 默认是**结构化双栏**：左右两侧同一棵结构化树逐行对齐，
内容按 UE 对象层级组织（资产 → 导出对象/图/节点 → 属性 → 列表项/值），而不是"一条条路径行"。
默认只展开有变更的分支，派生/内部数据折叠；点实体头的「展开完整对象」可看到该对象两侧完整结构化内容与
未变上下文（服务端快照 gzip+base64 内嵌，ABP +0.3% / CR +2.2% 报告体积）。「平铺两栏」开关可切回 v4 的
扁平行对照；打开报告默认落在该视图（无差异时回退概览）。

ABP_10001 旧版本→新版本 实测：79 条变更 → **126 行结构化视图 / 11 个实体组**（默认可见行数），
ControlRig 自定义 pin、变量读取节点、MouthRotation 删除按对象层级一眼可见：

![结构化双栏：默认视图（左 base / 右 mine，逐行对齐）](docs/images/structured-two-pane.png)

「展开完整对象」后可见完整对象结构与灰色未变上下文（下图为关闭「只看变更」时）：

![展开完整对象：两侧完整结构化内容 + 未变上下文](docs/images/structured-expanded-object.png)

CR_10001 同样默认结构化双栏（匿名 RigVM pin 内部导出折叠成 `◇` 组，变量/节点/连线可读）：

![结构化双栏：CR 资产（匿名 RigVM pin 折叠、变量/节点/连线可读）](docs/images/structured-cr.png)

### ControlRig diff 示例

ControlRig（CR）资产经安全解析后同样输出语义 diff（默认精简、两栏）。CR_10001 旧版本→新版本 实测：
`ShoulderLOffset/RShoulderROffset` 变量、RigVM 图节点（AddShoulderL/R、SetShoulderTranslation、
GetShoulderR 等）与 Links 变化均可读，diff 约 1.2s / 峰值 62MB：

![CR 语义 diff：两栏精简模式](docs/images/cr-safe-diff.png)

## 快速开始

### 安装配置

双击 `UAssetExporter.exe`（或执行 `UAssetExporter setup`），自动注册为 TortoiseSVN / TortoiseGit
的 `.uasset` / `.umap` diff viewer。配置成功后会弹出提示框。

配置完成后，在 TortoiseSVN/TortoiseGit 中对资产执行 **Diff** 时，会生成**单文件 HTML 报告**并用系统默认浏览器打开：
报告默认落在**结构化双栏**语义 diff（左 base / 右 mine 同构结构化树逐行对齐，默认精简；顶部可切「完整」或
「平铺两栏」，实体头可「展开完整对象」看两侧完整内容与上下文），并附带蓝图 / 动画蓝图 node graph diff
（概览 / 语义 diff / 节点列表 / Node Graph 四个视图）。升级到本版本后请**重新运行一次 `UAssetExporter setup`**
以迁移旧的 diff 命令；报告写入 `%TEMP%\UAssetExporter\tortoise\<hash>\diff.html`（同一资产对重复 diff 覆盖同一文件）。

> 发布包根目录另附 **`注册TortoiseDiff.bat`**：双击即执行 `UAssetExporter.exe setup`（与手动命令等价），
> 适合首次使用，或在移动/重新解压发布目录后重新注册（注册命令会指向 bat 同目录的 exe）。

> 仍可通过 `diff --gui` 使用旧的外部 diff 工具模式（导出 YAML 后调用 TortoiseGUI/VS Code）。

## 命令行用法

### setup — 注册为 Tortoise diff 工具

```
UAssetExporter setup
```

会写入以下命令（`.uasset` 与 `.umap` 各一条）：

```
"<exe路径>" diff --base %base --mine %mine --tortoise
```

`--tortoise` 模式：生成完整 HTML 报告并用默认浏览器打开；退出码恒 0（Tortoise 兼容）；
环境变量 `UASSET_EXPORTER_DISABLE_GUI=1` 可禁止自动打开浏览器（仅生成报告）。

### export — 导出为 YAML

```
UAssetExporter export --asset=<path> --output=<path> [--blueprint-detail=<level>] [--engine-version=<ver>]
```

### diff — 比较两个 uasset/umap 文件

```
UAssetExporter diff --base=<path> --mine=<path> [--blueprint-detail=<level>] [--engine-version=<ver>]
                    [--format=<format>] [--output=<path>] [--quiet] [--gui] [--tortoise]
                    [--diff-mode=<mode>] [--ignore=<glob>...] [--ignore-file=<path>] [--ignore-payloads]
```

- 不指定 `--format/--output/--quiet/--gui/--tortoise`：旧 GUI 模式（兼容旧版 Tortoise 注册；退出码恒 0）。
- 指定 `--format=console|text|markdown|json|html`：报告模式（不启动 GUI；退出码 0/1/2）。
  `html` 生成单文件自包含可视化报告（结构化双栏语义 diff + 节点列表 + node graph；见
  [docs/blueprint-graph-diff.md](docs/blueprint-graph-diff.md)）。
- `--diff-mode=concise|full`：语义 diff 展示模式（默认 `concise`，隐藏 UE 序列化机制噪声；见下文）。
- `--tortoise`：生成 HTML 报告并自动用默认浏览器打开（Tortoise 集成用；与 `--format/--output/--quiet/--gui` 互斥；退出码恒 0）。
- `--quiet`：只返回退出码，不输出内容。
- `--gui`：强制 GUI 模式。
- `--output=<path>`：把报告写入文件；单独出现时默认 text 格式（`.html`/`.htm` 结尾时自动按 html 处理）。

### 参数说明

| 参数 | 说明 | 默认值 |
|------|------|--------|
| `--asset=<path>` | uasset/umap 文件路径（export 用） | - |
| `--output=<path>` | export: 输出 YAML 路径；diff: 报告输出路径（`.html`/`.htm` 结尾且未指定 `--format` 时自动按 html 处理） | - |
| `--base=<path>` | 基准版本文件路径（diff 用） | - |
| `--mine=<path>` | 当前版本文件路径（diff 用） | - |
| `--blueprint-detail=<level>` | 蓝图详细程度：`minimal` \| `full` | `minimal` |
| `--engine-version=<ver>` | UE 版本：5.0 - 5.6 | `5.6` |
| `--format=<format>` | diff 报告格式：console \| text \| markdown \| json \| html | - |
| `--diff-mode=<mode>` | 语义 diff 展示模式：`concise`（隐藏序列化机制噪声）\| `full`（全量历史行为） | `concise` |
| `--quiet` | diff 只返回退出码 | - |
| `--gui` | diff 强制外部 GUI 工具 | - |
| `--tortoise` | Tortoise 集成模式：生成 HTML 报告并用默认浏览器打开（退出码恒 0；`UASSET_EXPORTER_DISABLE_GUI=1` 可禁止打开） | - |
| `--ignore=<glob>` | diff 忽略规则（可重复；`*`/`?` 通配） | - |
| `--ignore-file=<path>` | diff 忽略规则文件（每行一条，`#` 注释） | - |
| `--ignore-payloads` | 忽略所有二进制载荷兜底差异 | - |

#### --blueprint-detail 模式区别

- **minimal**（默认，适合日常 Tortoise diff）：
  - 字节码输出 NodeCount + BytecodeSize + BytecodeHash；
  - `ExtrasHash` 仅对**没有任何 Properties** 的不透明导出输出（如 BulkData 描述块）；
  - 不含 K2Node 未解码 pin/连线字节 hash，避免跨存档索引重编号造成的大量伪差异。
- **full**（需要字节级完整性时）：
  - 字节码额外输出全部节点类型列表；
  - 所有 Extras 非空的导出都输出 `ExtrasHash` / `ExtrasSize`，可检测未解码图数据（pin/连线）变化；
    注意：字节级 hash 在资产重新序列化/名字表变化时可能产生伪差异，建议配合 `--ignore-payloads` 使用。

#### --diff-mode 精简/完整模式

| 分类 | 精简模式（默认） | 完整模式 |
|------|------------------|----------|
| imports 表 | 按**值集合**比较：只输出真正新增/删除的 import 路径（`Imports[+ /Script/CoreUObject.Vector]`） | 按下标比较，含索引漂移（`Imports[110]: A -> B`） |
| 序列化簿记 | 隐藏 `PathSegmentStartIndex` / `PathSegmentCount`（FPropertyPathSegment 数组下标/长度，由数组位置推导） | 展示 |
| 二进制兜底 | 隐藏并聚合计数：`RawSerialHash/Size`、`ExtrasHash/Size`、`RawDataHash/Size`、`Payloads.*` | 展示（单独二进制分组） |
| 存档派生元信息 | 隐藏 `Package.ImportCount/ExportCount/NameCount/RecordedEngineVersion` | 展示 |
| 图覆盖噪声（R2） | 隐藏 `graphCovered`：图节点/图导出对象、`.Properties.Nodes[...]` 节点引用、`Graphs[...]` 派生统计、`Functions[...]` 尾号漂移（由图 diff/Node Graph 覆盖） | 展示（`category=graphCovered`） |
| 其余（用户语义） | 全部展示（`Package.ObjectVersion/PackageFlags` 等保守算语义） | 全部展示 |

- **只影响展示，不影响退出码**：只要存在任一未被 `--ignore` 的原始差异，两种模式退出码同为 `1`。
- console / text / markdown 末尾会显示「精简模式，隐藏 N 条」及分类明细；JSON 额外输出
  `diffMode` / `categories` / `counts.full` / `counts.concise` / `hidden`，每条 change 带 `category` / `noise` 字段。
  > JSON 的 `summary` 恒为**全量口径**（与退出码一致）；默认精简模式下 `changes[]` 为精简投影，
  > 展示条数请用 `counts.concise`。需要全量 changes 列表时加 `--diff-mode=full`。
  > `categories` / `hidden` 固定包含全部 6 个分类键（含 R2 新增的 `graphCovered`，值为 0 也输出），属语义合约增量。
- 实测 ABP_10001 旧版本→新版本：完整 278 条 → 精简 8 条（隐藏 271 条 = imports 57 + 序列化簿记 48 + 二进制兜底 92
  + 存档元信息 3 + 图覆盖 71）。
- 判定原则「宁可保守」：不确定的字段一律按语义保留；规则可通过代码里的 `ConciseDiffRules` 配置。

#### 忽略规则的路径语法

diff 路径形如 `DefaultProperties.GlitchPostProcessMaterial`、`Exports[Name=DT_Items].Rows["80001"].MeleeDamage`、
`OtherExports[Name=K2Node_CallFunction_0,Owner=AddPitch].Properties.NodePosX`。忽略规则写 glob 即可（`*` 匹配段内任意字符，**不跨 `.`**；`**` 可跨段；规则命中某个路径段时其子孙路径也忽略）：

```
# .uassetdiffignore
Payloads.*                    # 包级载荷全部忽略
OtherExports[**].RawSerialHash   # 所有导出兜底字节 hash
**.NodePosX                   # 任意深度的 NodePosX（蓝图节点位置变化）
Exports[Name=DT_Items].Rows["80001"].*   # 只忽略某一行
```

### 示例

```bash
# 导出为 YAML
UAssetExporter export --asset=BP_Character.uasset --output=BP_Character.yaml
UAssetExporter export --asset=BP_Character.uasset --output=BP_Character.yaml --blueprint-detail=full

# 终端查看语义差异（有差异退出码 1）
UAssetExporter diff --base=BP_Character_old.uasset --mine=BP_Character_new.uasset --format=console

# 生成 JSON 供 CI / 工具消费
UAssetExporter diff --base=old.uasset --mine=new.uasset --format=json --output=diff.json

# 忽略载荷兜底差异，只看语义变化
UAssetExporter diff --base=old.umap --mine=new.umap --format=console --ignore-payloads

# 生成蓝图 node graph 可视化 diff 报告（单文件 HTML，双击即可用浏览器打开）
UAssetExporter diff --base=BP_old.uasset --mine=BP_new.uasset --format=html --output=bp-diff.html

# --output 以 .html 结尾时自动按 html 处理
UAssetExporter diff --base=BP_old.uasset --mine=BP_new.uasset --output=bp-diff.html

# Tortoise 集成模式：生成报告并用默认浏览器打开（退出码恒 0）
UAssetExporter diff --base=BP_old.uasset --mine=BP_new.uasset --tortoise

# 只想生成报告、不自动打开浏览器（测试/无头场景）
$env:UASSET_EXPORTER_DISABLE_GUI = '1'
UAssetExporter diff --base=BP_old.uasset --mine=BP_new.uasset --tortoise

# 只看退出码（CI 门禁）
UAssetExporter diff --base=old.uasset --mine=new.uasset --quiet

# 精简 / 完整模式（默认精简；完整模式查看全部历史条目）
UAssetExporter diff --base=ABP_old.uasset --mine=ABP_new.uasset --format=console --diff-mode=full

# 单文件 HTML 报告（语义 diff 默认结构化双栏 + 精简，可切平铺两栏/完整；含动画状态机图）
UAssetExporter diff --base=ABP_old.uasset --mine=ABP_new.uasset --format=html --output=abp-diff.html
```

## 解析看门狗与安全解析（大资产 / 异常包保护）

仅 `export` / `diff` 的解析阶段启用（`--help`/`setup` 不启用）。两层保护：

1. **两阶段安全解析**（`Parsing/`）：先只读包级结构，再按 UAssetAPI 相同依赖顺序逐导出语义解析；
   已知无法语义解析的类（`RigVMLink` / `RigHierarchy` / `RigVM`）直接按原始字节保留，
   单导出异常 fail-closed 回退原始字节（保留 hash/size），不再让个别 ControlRig 资产把整个进程拖爆。
   实测 `CR_Mannequin_Body.uasset`（17 MB / 2151 导出）从「约 300 秒 / 10 GB+」降到 **约 13 秒 / 峰值 323 MB**。
2. **进程级看门狗**：超时 / 内存超限时输出可操作错误并以退出码 2 中止。

| 环境变量 | 说明 | 默认值 |
|---------|------|--------|
| `UASSET_EXPORTER_TIMEOUT_SECONDS` | 单文件解析超时（秒） | `600` |
| `UASSET_EXPORTER_MAX_MEMORY_MB` | 单文件解析内存上限（MB） | `max(4096, 70% 可用内存)` |
| `UASSET_EXPORTER_PARSE_GC_INTERVAL` | 安全解析每多少个导出检查一次托管堆（触发 GC） | `32` |
| `UASSET_EXPORTER_PARSE_SOFT_LIMIT_MB` | 托管堆软上限（MB），超过先强制 GC | `1536` |
| `UASSET_EXPORTER_PARSE_HARD_LIMIT_MB` | 托管堆硬上限（MB），GC 后仍超过则中止剩余导出的语义解析（保留原始字节，加载不失败） | `3072` |
| `UASSET_EXPORTER_RAW_ONLY_CLASSES` | 追加「只按原始字节处理」的导出类名（逗号分隔），用于未知自定义序列化类 | - |

## 编译与测试

需要 [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0)。

```bash
# Debug 编译
dotnet build src/UAssetExporter/UAssetExporter.csproj

# 运行测试（xUnit，257 用例：确定性、已知差异、盲区篡改检测、CLI 退出码/Tortoise 模式、
# 蓝图图提取/图 diff/HTML 报告、图 diff 噪声分类（引用解析/ExportName/GUID 漂移/值归一化）、
# 语义 diff 图覆盖分类（graphCovered）、ABP 动画状态机、CR 安全解析等价性、精简/完整模式、
# 结构化双栏/快照 presentation/平铺两栏兼容、SearchableNamesMap 容错、InstancedStruct 解码等）
dotnet test tests/UAssetExporter.Tests/UAssetExporter.Tests.csproj

# 前端结构化双栏纯函数单测（path 解析/树构建/快照解码/友好值）
cd tools/graph-viewer; node --test tools/graph-viewer/test

# Release 编译 + 打包（推荐）
publish.bat
```

`publish.bat` 会执行自包含 Release 编译，并把**产物、README、`注册TortoiseDiff.bat`（双击注册脚本）**
一起打包为 `publish/UAssetExporter-v<版本号>.zip`；版本号取自 `UAssetExporter.csproj` 的 `<Version>`
（当前为 `2.3.0`），同时写入 exe 的程序集/文件版本。发版前只需改 csproj 里的 `<Version>`，zip 名会自动跟着变；
以后每次发布都会自动包含该注册脚本。

测试语料在 `tests/fixtures/`（UE 模板演示资产，来源见 `tests/README.md`）；全量冒烟脚本见
`tests/smoke/smoke-export.ps1`。

## 已知限制

- **UAssetAPI 1.1.0 SearchableNamesMap 缺陷**：包内 SearchableNamesMap 段含 2 个及以上 collection 时（资产用到
  GameplayTag / GameplayAttribute 就会写入该段），UAssetAPI 读到这里会抛
  `At least one object must implement IComparable.`（`SortedDictionary<FPackageIndex, …>` 默认比较器，而
  `FPackageIndex` 未实现 `IComparable`），整包加载失败。工具用 `Parsing/SearchableNamesTolerantAsset`
  捕获该异常后自读该段并补完尾部两节（不落临时文件、不改原资产）；该段本身不导出（内容由属性派生）。
  上游修复后该容错可移除。
- **ControlRig / UAssetAPI 自定义序列化类**：`RigVMLink` / `RigHierarchy` / `RigVM` 三类导出 UAssetAPI 1.1.0
  无法语义解析，工具按原始字节保留（`RawSerialHash` / `RawDataHash`）；这些导出内部的差异只能到字节级，
  其余导出（RigVM 节点属性、ControlRig 变量、图数据等）仍为语义 diff。可用 `UASSET_EXPORTER_RAW_ONLY_CLASSES`
  追加其它已知病态类名。若未知病态类触发内存异常，安全解析会 fail-closed 回退并在 stderr 给出警告。
- 二进制载荷兜底 hash 是**字节级**检测：资产整体重新序列化（名字表索引变化等）时，可能报告部分
  `Binary payload changes` 伪差异；精简模式默认已把这类条目归为噪声隐藏，需要逐字节核对时用 `--diff-mode=full`。
- 纹理像素、网格顶点等大块数据不做逆向下采样/解码，只提供 hash + 大小以检测“是否变化”；
  MovieScene 动画通道为通道级摘要（可检测变化，不逐关键帧展开）。
- **ABP 动画状态机语义**：`StateMachines` 节覆盖机器/状态/过渡 from→to/规则图节点摘要/绑定动画节点；
  规则图内部 pin 连线变化请以 HTML 的 Node Graph 视图为准；AnimGraph 顶层普通节点属性变化仍由既有
  `OtherExports` 与图 diff 承担。状态机连线变化依赖节点 Extras 解码，非编辑器来源/严重损坏的资产可能降级为 warning。
- **蓝图 node graph diff**：仅支持**编辑器保存**的 loose `.uasset`（cooked/发布包图数据被剥离）；
  实测 UE 5.6.1；`--ignore*` 忽略规则只作用于语义 diff、不影响图 diff；节点标题为启发式展示，
  不参与差异判定（对象引用解析后常见节点标题已可读）；超大蓝图（上千节点）渲染性能有限。**大图可读性**：
  Node Graph 默认聚焦变更包围盒，可 `F` 聚焦变更、`[`/`]` 上一处/下一处、滚轮缩放/拖拽，或 `0` 看全图。
  **噪声口径**：纯噪声变化（仅 `ExportName` 漂移 / 仅引脚显示元数据 / 仅位置移动）不计入 `HasChanges`，
  但会出现在 `graphSummary.noise` 计数中；仅位置变化的节点仍会计入 `nodesPositionChanged`，
  报告默认「只看真实改动」时会被折叠。
- **HTML 报告体积 / 耗时**：动画蓝图报告内嵌全部图数据（含动画节点属性）与结构化前端资源，ABP_10001 约
  1.17 MB、CR_10001 约 503 KB（相对上一版 +4.7% / +13.5%，其中快照数据仅 +0.3% / +2.2%）；
  单文件仍可 `file://` 直接打开。HTML/`--tortoise` 模式会为图提取再加载一次两侧资产（语义导出 + 图提取各一次），
  CR 类资产报告耗时约为 console 的 2 倍（约 2.3s）；安全解析的降级提示可能在 stderr 出现两次（两次加载各一条），不影响结果。
- **结构化双栏范围**：默认只对「被 diff 触及的对象」内嵌完整快照（单实体 ≤16KB；`AnimBlueprintExtension_*`
  等编译派生实体不嵌），因此未改动对象不能展开完整内容，但变更行与祖先层级始终可见；CR 匿名 RigVM pin
  在 P0 仍显示导出名（如 `A#38`），可读 owner 名（`AddShoulderL.A`）在 P1 元数据增强中补齐。
- **P2 规划**：最早期版本「导出两份 YAML 用外部 diff 工具看结构化文本」的体验仍可通过 `diff --gui` 使用；
  内置的「原始 YAML 全文两栏」对照模式（P2）尚未实现，当前结构化双栏以对象/属性语义树替代全文文本对照。
- **Tortoise 模式（`--tortoise`）**：报告写在 `%TEMP%\UAssetExporter\tortoise\<hash>\diff.html` 并用默认浏览器打开；
  同一资产对重复 diff 覆盖同一文件；设置 `UASSET_EXPORTER_DISABLE_GUI=1` 可禁止自动打开（只生成报告）。
  升级后需重新运行 `UAssetExporter setup` 以迁移旧注册命令（注册命令未变，仍带 `--tortoise`）。
- 旧外部 GUI 模式（`--gui`）依赖系统已安装 TortoiseSVN / TortoiseGit / VS Code 之一。

## 技术架构

| 组件 | 说明 |
|------|------|
| [UAssetAPI](https://github.com/atenfyr/UAssetAPI) | .uasset 文件解析库，支持 UE4/UE5（1.1.0 支持 UE5.6/5.7） |
| [YamlDotNet](https://github.com/aaubry/YamlDotNet) | YAML 序列化 |
| [docopt.net](https://github.com/docopt/docopt.net) | 命令行参数解析 |
| .NET 8 | 运行时，发布时自包含无需用户安装 |

代码结构：

```
src/UAssetExporter/
├── Program.cs                 # CLI（setup/export/diff；--format=html / --tortoise / --diff-mode）
├── Exporters/                 # 资产导出器（Generic / Blueprint / AnimBlueprint）+ 包载荷/兜底 hash
├── AnimGraph/                 # ABP 动画状态机语义提取（state machine / states / transitions / 规则图）
├── Converters/                # PropertyData → 可序列化对象、引用解析、确定性格式化
├── Diff/                      # 对象树 diff 引擎、路径、忽略规则、格式化器、解析看门狗、精简/完整分类
├── Parsing/                   # 统一加载入口 + 两阶段安全解析（逐导出一致性顺序、内存预算、fail-closed）
│                              #   + SearchableNamesTolerantAsset（UAssetAPI SearchableNamesMap 缺陷容错）
├── Presentation/              # S1 结构化快照（被改动对象完整子树 → gzip+base64，供「展开完整对象」）
├── BlueprintGraph/            # 蓝图/动画图数据静态解码（Extras/pin/连线）、图语义 diff、噪声治理（R1）、HTML 报告渲染
├── Resources/GraphViewer/     # HTML 报告内嵌 viewer 资源（压缩产物，随程序集嵌入）
└── DiffToolFinder.cs / TortoiseDiffSetup.cs   # 外部 GUI diff 工具与 Tortoise 注册
tools/graph-viewer/            # HTML 报告前端可读源码（app.js / structured.cjs / diff.js / styles / 模板）
                               # + terser/csso 压缩脚本（改 UI 时改这里）
```

> HTML 报告前端：`Resources/GraphViewer/` 是压缩产物；可读源码与压缩脚本在 `tools/graph-viewer/`，
> 修改 UI 后在该目录执行 `npm install && node minify.mjs` 重新生成资源（见 `tools/graph-viewer/README.md`）。

## License

[MIT](LICENSE)

