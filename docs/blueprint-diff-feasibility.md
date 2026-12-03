# uasset 蓝图 diff 可行性调研（三档目标评估）

> 调研日期：2026-12-03
> 工作区：`E:\workspace\UE\diff_demo\UAssetExporter`（下文路径除特别说明均相对此目录）
> 关联 UE 工程：`E:\workspace\UE\diff_demo`（UE 5.6.1）；引擎：`G:\EpicGames\UE_5.6`（5.6.1-44394996，源码引用相对 `Engine/Source/`）
> 产物索引：`artifacts/blueprint-diff-poc/`；可视化 demo：`artifacts/blueprint-diff-poc/viewer/index.html`（可直接 file:// 打开）
> 独立验证：`artifacts/blueprint-diff-poc/verify/REPORT.md`
>
> **Round-2 落地状态（2026-12-03）**：本报告的档 2/档 3 方案已在生产工具中实现并验证——`diff --format=html`
> 生成单文件自包含的节点列表 + node graph 可视化报告。使用说明见 [blueprint-graph-diff.md](blueprint-graph-diff.md)；
> 实现代码在 `src/UAssetExporter/BlueprintGraph/` 与 `src/UAssetExporter/Resources/GraphViewer/`。
>
> **Round-3 落地状态（2026-12-03）**：Tortoise 完整整合（`setup` 注册 `diff --tortoise`，浏览器打开报告）、
> HTML 报告重做（精简/四视图/完整语义 diff/交互增强）、119 个测试全绿；详见 [blueprint-graph-diff.md](blueprint-graph-diff.md)。

## 0. 结论速览（TL;DR）

**结论：三档中「档 3 — 完整的基于 node graph 的可视化 diff」可行，推荐以“离线静态解析”为主路线、以“编辑器辅助”为校准/高保真兜底；档 2 可低成本立即落地；档 1 对蓝图审查没有实用价值。**

| 档 | 目标 | 判定 | 核心证据 |
|---|---|---|---|
| 1 | 完全无法 diff | **不可用**（仅字节/哈希层面的“diff”） | 真实版本对 `BP_Player_10001_1 vs _2` 的图语义完全一致，但字节级 ExtrasHash 报 130 条“差异”（其中 125 条同尺寸、5 条 ExtrasSize 变化），**100% 为序列化噪声**；无法区分真实变化与重序列化伪差异 |
| 2 | 仅节点列表的可视化 diff | **可达（低成本）** | 现有 `UAssetExporter --blueprint-detail=full` 已提供节点类名/NodeGuid/Owner（图归属）/NodePosX-Y/属性/图列表；POC 已产出节点列表 diff 可视化（`viewer` 档 2 页） |
| 3 | 完整基于 node graph 的可视化 diff | **可达（已做 POC 实证）** | 静态解析 POC：8 个资产与 UE 编辑器 ground truth **311/311 节点、1249/1249 pin、662/662 有向连线**完全一致（玩家资产 131/131 节点 pin 块字节级回写 exact）；受控变异（节点移动/pin 默认值/已连线 pin 默认值/连线改指）全部检出；可视化 demo 可并排渲染节点+pin+连线并高亮 6 类变更 |

关键数字：

- **静态解码保真度**：8 资产（4 Content + 4 夹具）对编辑器 truth 逐字段一致率 100%（节点/位置/pin/连线；`title` 为 display-only 启发式；2 个 pin 的 `defaultObject` 差异来自缺依赖环境规范化，均已归因）；
- **字节级证据**：8 资产 **311/311 节点 `fullExtrasRoundTripExact`**，302,120 Extras 字节全部消费（pin 块 301,638 逐字节回写一致 + 尾部原生块 482 解码回写一致；玩家资产单资产 134,622 B = pin 块 134,417 + 尾部 205）；连线对称性 0 违例、unresolved 0、GUID 重复 0；
- **伪差异消除**：真实版本对字节视角 130 条 `ExtrasHash` + 5 处 `ExtrasSize` 差异 → 语义视角 **0 条图差异**（静态解析与编辑器原生 diff 结论一致）；
- **真实变化检出**：move / pin-default / **default-on-linked-pin** / link-rewire 四类受控字节变异均被静态 diff 检出并可视化；其中“已连线 pin 的默认值变化”引擎原生 diff 会漏报，而本方案能检出；
- **可视化 demo**：档 2 节点列表视图 + 档 3 并排/叠加 node-graph 视图（含缩放平移、变更明细、色码图例、噪声消除对照），已产出 11 张截图。

主要限制（详见 §6.1、§9）：只支持**编辑器保存**的 uasset（cooked/发布包图数据被剥离）；实测基于 UE 5.6.1，跨版本门控在“包内缺 CustomVersion 条目”时当前是 fail-open（现代布局假设 + warning），产品化需收紧；空图/非蓝图资产的 CLI 退出码与 batch 统计尚未 fail-closed；节点标题是启发式（仅展示用）；超大图渲染需虚拟化优化。

## 1. 问题定义与三档目标

`.uasset` 是 UE 的二进制包格式，蓝图资产内部同时包含：
- **对象属性（tagged properties）**：节点配置、NodePosX/Y、NodeGuid、CDO 默认值、组件层级等；
- **非反射字节（untagged/Extras）**：`UEdGraphNode` 在属性之后追加的 pin 定义与连线拓扑；
- **字节码（ScriptBytecode）**、Import/Export 表、NameMap、包级载荷等。

按可视化深度定义三档（与 `artifacts/blueprint-diff-poc/CONTRACT.md` 一致）：

| 档 | 名称 | 判定标准 |
|---|---|---|
| 1 | 完全无法 diff | 只能判断“文件变了/没变”（整文件或字节块 hash），无法给出语义/结构差异；真实图变化被字节噪声淹没 |
| 2 | 仅节点列表的可视化 diff | 能按 graph 列出节点（新增/删除/修改：类名、标题、位置、属性）并以可视化列表/卡片呈现；不重建 pin/连线拓扑 |
| 3 | 完整基于 node graph 的可视化 diff | 能重建每个图的节点、pin 与连线拓扑，并渲染并排 node graph，标注节点/引脚/连线级别的增删改；位置与连接关系忠实于资产 |

## 2. 评估方法

- **实证优先**：每个结论配可复跑命令与产物，三档判定可追溯到 `artifacts/blueprint-diff-poc/` 下证据文件；
- **证据分级**：A 级＝本机可复现实测（POC 运行、篡改检测、与编辑器 ground truth 对比）；B 级＝引擎源码/官方实现证据（可引用行号）；C 级＝外部二手资料（`research/prior-art.md`）；
- **用例**：真实新旧资产对（`BP_Player_10001_1/2`、`BP_CameraGlitch_old/new`）+ Content 真实蓝图 + 受控字节变异副本 + 空图对照；
- **独立验证**：T5 以独立于实现者的视角复核并输出 `verify/REPORT.md`（不复用实现者自测结论）。

## 3. 关键技术事实（已验证）

### 3.1 pin/连线在包内的位置与格式

UE 源码显示 `UEdGraphNode::Serialize` 在 `Super::Serialize`（写入 tagged properties）之后调用 `UEdGraphPin::SerializeAsOwningNode(Ar, Pins)`：

- `Engine/Source/Runtime/Engine/Private/EdGraph/EdGraphNode.cpp:210-261`（`UEdGraphNode::Serialize`；line 256-259 调 pin 序列化）
- `Engine/Source/Runtime/Engine/Private/EdGraph/EdGraphPin.cpp:861`（`SerializeAsOwningNode`）、`:1887`（`SerializePinArray`）、`:1956`（`SerializePin`）、`:1670-1792`（`UEdGraphPin::Serialize` 字段序）
- `Engine/Source/Runtime/Engine/Classes/EdGraph/EdGraphNode.h:293`（`Pins`）、`EdGraphPin.h:283+`（`UEdGraphPin`）、`:76`（`FEdGraphPinType`）
- 连线目标以「目标节点 UObject 指针 + 目标 pin 的 FGuid」引用；pin 数组前还有每个 pin 的 `(bool 非null, owner UObject, FGuid)` wrapper；
- 旧版资产由 `FBlueprintsObjectVersion::EdGraphPinOptimized` 区分（EdGraphNode.cpp:242/256），更早版本 pin 在 `UEdGraphPin_Deprecated` 中；
- K2Node 子类在 pin 块之后还有自己的 native 序列化块（如 `UK2Node_EditablePinBase` 的 `TArray<FUserPinInfo>`、`K2Node_DynamicCast` 的 `PureState`），POC 已一并解码并回写。

结论：pin/连线数据位于 `UAssetAPI` 的 `NormalExport.Extras`；静态解析在格式层面可行，难点在完整覆盖 FArchive 编码（bool/FPackageIndex/FName/FGuid/FString/FText/FEdGraphPinType）与跨版本门控。

### 3.2 引擎原生蓝图 graph diff（档 3 的“现成引擎实现”）

- `FGraphDiffControl::DiffGraphs(OldGraph, NewGraph, DiffsOut)` 为 static（`Engine/Source/Editor/GraphEditor/Public/GraphDiffControl.h:132`），比较维度由 `EDiffFlags` 控制（NodeExistance/NodeMovement/NodeComment/NodePins/NodeSpecificDiffs，同文件 29-46）；
- 差异结构 `FDiffSingleResult`（`Engine/Source/Runtime/Engine/Public/DiffResults.h`），含 36 种 `EDiffType`（NODE_ADDED/REMOVED/MOVED、PIN_LINKEDTO_*、PIN_DEFAULT_VALUE、NODE_PIN_COUNT、TIMELINE_* 等）与加法/删除/修改/MINOR 分类；
- 原生 UI `SBlueprintDiff`（`Editor/Kismet/...`）在 `SBlueprintDiff.cpp:666` 调 `DiffGraphs`，三栏呈现（差异树 + 旧/新并排图 + 色码 + Next/Prev + 锁定缩放）；
- 两版本同时加载的包名冲突由引擎 `DiffUtils::LoadPackageForDiff`（temp package + instancing context）解决（`Editor/UnrealEd/Public/DiffUtils.h:369`、`Private/DiffUtils.cpp:1270`）；
- `-diff` 命令行与 `IAssetTools::DiffAssets` 最终打开 UI，不适合无头/CI；语义 diff 算法本身可无头复用（T2 已实证）。

### 3.3 现有工具与真实资产基线（实测）

**档 2 所需数据已存在。** `BP_Player_10001_1` full 模式导出中：4 个 EdGraph（EventGraph 92 节点 / DebugFlashlightPos 32 / AddPitch 5 / UserConstructionScript 2）；131 个图节点导出全部有 NodeGuid 与 Owner，124 个有 NodePosX/Y（其余为默认 0 未输出）；`EdGraph.Nodes` 恰好列出全部 131 个节点。

**档 1（字节 hash）不可用（决定性证据）。** 同一资产对 `BP_Player_10001_1 vs _2`：

- 节点列表/位置/NodeGuid 完全一致（0 节点增删、0 属性变化）；
- full 模式报出 130 条 `OtherExports.*.ExtrasHash` 变化（131 个带 Extras 的导出中仅 1 个 comment 未报）；
- 其中 **125 条 Extras 大小完全相同、仅 hash 不同**（NameMap 索引重编号等），仅 5 个节点 ExtrasSize 变化
  （`K2Node_Event_1` 679→690、`K2Node_Event_2` 691→696、`K2Node_EnhancedInputAction_1` 2911→2668、`K2Node_CallFunction_54` 2821→2739、`K2Node_CallParentFunction_2` 954→873）；
- **编辑器 ground truth 复核**：两版 truth JSON 12907 行中仅 assetPath/fileName 两行不同，131 节点/554 pin/位置/默认值/连线完全一致 → 图语义差异 **0**，上述 130 条差异 **100% 是图序列化噪声**（机制可由 null pin 槽数量/FName 重编号解释，POC 的 `PinDecode` 会解析并回写 NullPinSlots）。
- **注意区分非图变化**：同一版本对在**非图数据**上有 2 处真实变化——`EnergyComponent.EnergySprintDrain` 25→10、`SprintRechargeAmount` 被删除（SCS 组件默认值，不是节点图数据）；现有工具的语义层已正确报出，不应与上面的图噪声混为一谈。
- **对照组** `BP_CameraGlitch_old/new`：双方 1 graph/0 nodes 空图（真实空图，非加载失败），图 diff 0；仅 CDO/Import/SceneThumbnailInfo 变化。

## 4. 档 1 评估：完全无法 diff（仅字节层）——判定：不可用

- 理由：真实用例上 96%+ 的字节“差异”是重序列化噪声；图完全没变的版本对也会报 130 条差异，无法区分“真实逻辑变化”与“NameMap/索引重编号/FText 等价写法”。
- 可用的部分：字节/哈希可作“资产是否变化”的最后兜底（现有工具的 `RawDataHash`/`Payloads` 已覆盖），但不能作为蓝图 diff 的语义依据。
- 证据：§3.3；`editor-truth/comparison.md` §0.2/§2.1；`extractor/out/BP_Player_10001_1_vs_2.semantic-diff.{json,md}`。

## 5. 档 2 评估：仅节点列表的可视化 diff——判定：可达（低成本）

- **数据来源已具备**：现有 `UAssetExporter export --blueprint-detail=full` 提供节点类名、NodeGuid、Owner（图归属）、NodePosX/Y、节点属性、图列表；`diff --format=json` 已提供语义化属性 diff。
- **POC 交付**：
  - `extractor/YamlNormalizer.cs`：把现有 full YAML 规范化为契约 graph JSON（`source="yaml-normalized"`），证明档 2 数据今天即可用；
  - `viewer/index.html?tab=level2`：节点列表 diff 可视化（函数图分组、新增/删除/修改过滤、搜索、点击行看节点级明细、右侧统计）；
  - 已用真实版本对（`real-static-bp-player-10001`）演示：节点级 0 差异 + “档 2 盲区”callout（只报 pin/连线变化数量、不渲染拓扑，提示切档 3）。
- **局限（档 2 的边界）**：pin 默认值/结构变化、连线拓扑变化完全不可见；`BP_Player_10001_1/2` 正是典型案例——节点列表无差异，而字节层 5 个节点 ExtrasSize 变化（实际是序列化噪声，但真实场景中 pin/连线变化同样会落入盲区）。
- 结论：档 2 是“低成本可落地”的一档（预计 2-3 人日产品化），但不足以满足蓝图审查需求——连线和 pin 是蓝图逻辑的核心。

## 6. 档 3 评估：完整 node graph 可视化 diff——判定：可行（POC 已实证）

### 6.1 路线 A（主推）：纯静态解析（C# / UAssetExporter 内实现）

**实现**：POC 工程 `artifacts/blueprint-diff-poc/extractor/`（C# .NET 8，复用 UAssetAPI 1.1.0 的 NameMap/Export/Import 表 + 自实现 Extras 解码器）：
- 解析 `UEdGraphNode` 的 Extras：pin 数组、pin 类型、默认值、`LinkedTo` 拓扑、SubPins/ParentPin、FText（`PinFriendlyName` 支持 None/Base/NamedFormat/ArgumentFormat/OrderedFormat）、K2Node 子类尾块（`FUserPinInfo`、`PureState`）；
- 版本门控从**包内 CustomVersionContainer** 读取（`EdGraphPinOptimized`、`PinsStoreFName`、`EdGraphPinContainerType`、`PinTypeIncludesUObjectWrapperFlag`、`BlueprintPinsUseRealNumbers=29`、`SerializeFloatPinDefaultValuesAsSinglePrecision=36`、`EdGraphPinSourceIndex=50`）；
  需如实说明当前策略：**包内缺失对应 CustomVersion 条目时 fail-open**——回退“现代布局”假设并输出 warning（POC 实现如此）；
  **关键布局/字段在解析中不可识别时才 fail-closed**（拒绝继续并给出明确错误）。产品化时应把“缺失版本且非目标引擎版本”的包直接拒绝或降级档 2；
- 输出 CONTRACT v1 graph JSON（nodeGuid/pinGuid 统一 UE `FGuid::ToString` 形式）+ 语义 diff（按 GUID 规范化比较，非字节比较）。

**验证证据（A 级）**：

1. **与编辑器 ground truth 逐字段一致**（8 资产，`extractor/comparison-truth.md`、`editor-truth/comparison.md` §0.1）：
   - 合计 **17 个图 / 311 节点 / 1249 pin / 662 有向连线** 与 truth 完全一致（17/17 图配对），pin 语义属性差异 0；
   - `BP_Player_10001_1`：4 graphs / 131 nodes / 554 pins / 292 directed links，nodeGuid/pinGuid/位置/默认值/连线集合全部一致；
   - `BP_FirstPersonCharacter` 10/31/16、`BP_ShooterCharacter` 27/74/42、`UI_Shooter`（WidgetBlueprint）9/30/20 等 Content 资产一致；
   - 剩余差异仅 `title`（编辑器 `GetNodeTitle()` 运行时文本 vs 磁盘 member name 启发式，display-only）与 **2 个 pin** 的 `defaultObject` 空值（玩家资产两个版本各 1 处，夹具缺依赖导致；编辑器侧规范化），均已归因。
2. **字节级回写（最强正确性证据）**：8 资产 **311/311 节点 `fullExtrasRoundTripExact`**，共 302,120 Extras 字节全部消费
   （pin 块 301,638 逐字节回写一致 + 尾部原生块 482 解码回写一致：`UK2Node_EditablePinBase.TArray<FUserPinInfo>` 9 处、`K2Node_DynamicCast.PureState` 5 处）；
   玩家资产 134,622 字节 = pin 块 134,417 + 尾部 205；连线对称性 0 违例、unresolved 0、跨图 0、节点 GUID 重复 0。
3. **伪差异消除**：`BP_Player_10001_1 vs _2` 语义 diff = **0**（`semanticallyEqual=true`，所有 metric 为 0），与编辑器原生 diff、truth 对比三方一致。
4. **受控变异检出**（`extractor/out/*.mutation.json` + `diff-*.md`）：
   | 变异 | 字节级改动 | 静态解码 diff 结果 |
   |---|---|---|
   | move | `K2Node_CallFunction_54` NodePosX 912→1112（4 字节） | 1 node position changed（可视化：ghost 标出移动前位置） |
   | default | `K2Node_CallFunction_11` pin `NewLocation` `"0, 0, 0"`→`"1, 0, 0"`（同长度 7 字节） | 1 pin defaultValue changed |
   | link | EventGraph `ReturnValue`→`FormatText` 两对连线目标互换（4×16 字节） | 4 link added / 4 link removed（双向去重后语义正确） |
   | default-linked | `K2Node_CallFunction_44` 已连线 pin `Roll` `"0.0"`→`"1.0"`（3 字节） | 1 pin defaultValue changed（连线不变） |
   编辑器侧独立复核（`editor-truth/mutants/`）：三方（静态解码 / 编辑器 truth / 引擎原生 diff）对照结果：
   move、对称 link、NODE_COMMENT 均检出（原生分别报 NODE_MOVED / PIN_LINKEDTO_NODE×4 / NODE_COMMENT）；
   hidden struct 父 pin 的默认值、已连线 pin 的默认值，**原生 `FGraphDiffControl` 报 0 差异**（源码口径：hidden pin 被
   `BuildArrayOfRelevantPins` 过滤、defaultValue 只在无连线时比较），而静态解码均能检出；对照实验“未连线标量 pin 默认值”原生
   能报 `PIN_DEFAULT_VALUE`，证明这是**原生口径更保守**而非能力缺陷——POC 更严格，可作为增量价值（展示时建议标注 non-visible/minor）。
   工程注意：单边改 GUID 的非对称 link 变异会让 headless 引擎崩在 `EdGraphPin.cpp:1857`（`GEditor==nullptr`），
   对称改写正常；因此 POC 把“连线对称性”列为硬校验项（12 份产物 asym 全 0）。
5. **批量解析率与健壮性**：对 Content 中 22 个真实蓝图资产批量解析 **22/22 成功**（0 失败、0 warnings）：
   合计 46 图 / 343 节点 / 1137 pin / 648 有向连线；逐资产 `fullExtrasRoundTripExactCount == nodeParsedCount`（全部节点字节级回写 exact），
   非对称连线 0、未解析目标 0；单资产解析耗时 0-84ms（`_batch-report.json`）。空图对照（`BP_CameraGlitch`）解析为 1 graph/0 node，与 truth 一致。

**已知缺口/限制**：
- 只支持编辑器保存的 loose 资产；cooked 包无图数据（`UBlueprint` 图数组在 `WITH_EDITORONLY_DATA`，cooking 还会剥离 NodeComment），需降级提示；
- 版本覆盖：POC 以 UE 5.6.1 实测并通过版本门控框架，但对 UE4 老资产（`UEdGraphPin_Deprecated` 路径）与未来版本需要回归语料；
  当前策略是“缺失 CustomVersion 条目 fail-open + 现代布局假设（warning），关键布局不可识别才 fail-closed”，跨版本漂移风险需在
  产品化时收紧（见 §9 风险 1）；
- **失败策略/退出码（POC 现状，产品化必须修正）**：空图真实资产（如 `BP_CameraGlitch`）输出 1 graph/0 node 且与 truth 一致，
  但 `_stats.success=false` 而 CLI 退出码 0；非蓝图资产（如 `DT_Items_old`、`SM_Cube`）退出码 0、输出 0 graph JSON 并带
  “assuming modern layout”类 warning，没有“该资产不是蓝图/不支持”的显式判定；`extract-batch` 退出码恒 0 且把 0 节点资产计入
  `parsed`。若要用解析率/退出码做 CI 门禁，必须先修这些问题（T5 已列为 Major 2）；
- 节点标题、部分节点专用 diff（Timeline 等）依赖启发式/白名单，展示可接受、不宜作为相等判定；
- **pin GUID 不是全局唯一**（复制粘贴节点会保留 GUID；player 资产中有 47 个跨节点重复），pin 身份必须用 `(nodeGuid, pinGuid)`；
- FText 已覆盖 None/Base/NamedFormat/ArgumentFormat/OrderedFormat 五种 history，其余 fail-closed（实测未出现）；
  尾部原生块仅显式解出 EditablePinBase/DynamicCast 两类，未知块 fail-closed 并 warning（实测 0）；
- 超大型蓝图（上千节点）渲染需虚拟化，当前 SVG 全量渲染在百节点量级流畅；
- 对自定义 K2Node 子类的未知 native 尾块需兜底策略（当前已覆盖实测两类）。

**可行性结论**：静态路线的核心风险（pin/连线格式解码、FText、版本门控、字节正确性）已被 POC 以 A 级证据消除，**档 3 静态路线成立**。

### 6.2 路线 B（兜底/校准）：编辑器辅助（commandlet + 原生语义）

- **无头 commandlet 已验证**：在临时 UE 工程（Content 用 junction 指向真实 Content、夹具复制为 `/Game/Fixtures`，原工程 0 写入）中新增 editor module `GraphDump`：
  - 构建：首建 41.9s、增量 3.9-4.6s；运行：单资产 7.9s、8 资产一次 19.2s（引擎启动 4-6s，DDC 热）；
  - 产出 CONTRACT graph JSON（`source="editor-commandlet"`, `runtimeNormalized=true`），8 资产（4 Content + 4 夹具）成功；
  - Python 路线被否定：`BlueprintEditorLibrary.find_graph` 可拿到 `EdGraph`，但 `Nodes`/`GraphGuid` 为 protected，`UEdGraphPin` 非 UObject 无 Python 绑定 → pin/连线必须 C++；
- **原生语义 diff 可无头复用**：commandlet 内直接调用 `FGraphDiffControl::DiffGraphs`，输出结构化 diff JSON（`native-diff/*.graphdiff.json`）：
  - 版本对 `_1↔_2`：4 图 0 差异；空图 camera 对：0 差异；不同资产对（能力验证）：EventGraph 27 条 NODE_ADDED/NODE_MOVED；
  - 变异验证：NODE_COMMENT / 位置 / 连线类可检出；对**已连线 pin 的默认值变化会漏报**（见 §6.1），且原生 diff 忽略 hidden pin、pin 按数组下标比较；
- **成本与风险**：依赖完整编辑器二进制（数 GB）与引擎版本强耦合（每个版本需重编插件/模块）；启动成本秒级-分钟级；
  headless 稳定性有坑（非对称 link 数据可触发 `EdGraphPin::ResolveReferencesToPin` 的 `GEditor==nullptr` 崩溃，见 §6.1）；
  适合作为 CI 校准/高保真模式，不适合 Tortoise 交互式 diff 主链路；
- 复用方式：`FGraphDiffControl::DiffGraphs`（graph 语义）+ `DiffUtils::CompareUnrelatedObjects`（CDO/默认值）+ `DiffUtils::CompareUnrelatedSCS`（组件树）可拼出“全量无头 diff”；带 UI 的完整 SBlueprintDiff 无头不可行（Slate 强绑定）。

### 6.3 路线对比

| 维度 | 路线 A 静态解析（主推） | 路线 B 编辑器辅助（校准/兜底） |
|---|---|---|
| 依赖 | 仅 .NET + UAssetAPI | UE 编辑器安装（版本锁定）+ 编译插件/commandlet |
| 集成 | 可直接进现有 UAssetExporter / Tortoise / CI | 外部进程 + 多版本构建，Tortoise/CI 需编排 |
| 速度 | 毫秒级 | 秒级～分钟级（引擎启动+加载依赖） |
| 保真度 | 与 truth 字段级一致（POC 实证）；标题为启发式 | 引擎官方语义（标题/pin schema/差异分类最准），但会漏已连线 pin 默认值等 |
| 版本兼容 | 自维护版本门控（POC 已建框架） | 跟随引擎，每版本重编 |
| 部署 | 单文件 exe，零额外依赖 | 需数 GB 引擎 + 插件二进制 |
| 结论 | **产品主链路** | **离线校验/高保真模式** |

## 7. 可视化 Demo（档 2 / 档 3）

- 入口：`artifacts/blueprint-diff-poc/viewer/index.html`（纯前端、零外网依赖、file:// 直接打开；数据用 `<script src>` 加载避免 CORS）。
- 档 2 视图：函数图分组的节点列表 diff（新增/删除/修改过滤、搜索、节点级明细、盲区 callout、“字节视角 vs 语义视角”噪声消除对照）。
- 档 3 视图：节点按 `NodePosX/Y` 布局并排（Side-by-side）/叠加（Overlay）渲染，pin 分组 + 贝塞尔连线，6 类变更色码（新增/删除/移动/属性/pin/连线），点击节点联动右侧 pin/连线明细，滚轮缩放、拖拽平移、Fit、只显示变更节点；pin 类别配色（exec/bool/float/int/string/object/struct）。
- 数据：`viewer/data/` 共 15 个数据集（真实静态解析、编辑器 truth 对照、4 个真实 byte mutant、档 2 数据源、空图对照、单资产大图、
  跨解码器一致性校验、synthetic），manifest 自动加载；构建脚本可复跑（`build-demo-data.js`），diff 单测 16/16 通过。
- 已产出截图（`viewer/screenshots/`，共 11 张）：
  - `level2-nodelist.png`（真实版本对 0 节点差异 + 盲区提示 + “档 1 字节视角 130 条伪差异 → 档 3 语义 0 差异”噪声消除对照）
  - `level3-real-diff-move.png` / `level3-real-diff-default.png` / `level3-real-diff-link.png` / `level3-real-diff-default-linked.png`（真实字节变异：节点移动 / pin 默认值 / 连线改指 / 已连线 pin 默认值）
  - `level3-overlay.png`（叠加模式综合变更）、`level3-large-graph.png`（BP_ShooterCharacter 大图渲染）、`level3-large-graph-readable.png`（小图可读全貌）
  - `level3-empty-graph.png`（空图对照：BP_CameraGlitch 双版本 1 graph/0 node 的空状态渲染）
  - `level2-synthetic-list.png`（合成样例节点增删/移动/属性 diff）、`level3-decoder-consistency.png`（同一资产 static vs editor 双解码器 0 差异，可信度旁证）
- 数据真实性标注：真实静态解析数据（`real-static-*`）/ 编辑器 truth 对照（`real-editor-*`）/ 真实字节变异（`real-static-mutant-*`）/
  JSON 级受控篡改（`mutated-*`）/ 手写合成样例（`sample-*`）在 UI 与 README 中明确区分。

## 8. 验收矩阵（三档判定）与独立验证

### 8.1 三档判定（lead 汇总）

| 档 | 判定 | 验收证据 |
|---|---|---|
| 1 | 不可用（负向结论成立） | 130 条字节伪差异 vs truth 0 语义差异；96%+ 同尺寸 hash 噪声 |
| 2 | 达成 | 现有 full YAML 的 131 节点/4 图/位置/属性数据；viewer 档 2 列表 diff；真实对 0 节点差异演示 |
| 3 | 达成 | 8 资产 17/17 图、311 节点、1249 pin、662 有向连线与 truth 一致；311/311 回写 exact；4 类变异全检出；原生 diff 路线亦可行 |

### 8.2 T5 独立验证结论（`verify/REPORT.md`，独立于实现者复算/重跑/自造变异）

- 判定：**三档结论成立；证据等级 A；Blocker 0 项**。关键数字（311/1249/662、17/17 图、302,120 字节回写 exact、
  22/22 解析率、确定性 SHA256、0 语义差异、130/5 伪差异、原生 diff 漏 hidden/已连线 pin 默认值、viewer 单测 16/16）
  均由 T5 独立重算/重跑复现；T5 **自造**的 2 类字节变异（NodePosX -720→-520、pin default `"Jump"`→`"Xump"`）各只检出预期字段，
  未变异副本 0 差异（详见 REPORT.md §2/§3）。
- 缺陷：**Major 2 项**——(1) 本报告原写“未知版本 fail-closed”与实现不符（实为 fail-open + warning），已在本版 §6.1/§9 修正；
  (2) 空图/非蓝图资产失败策略非 fail-closed、`extract-batch` 退出码恒 0（已作为已知缺口写入 §6.1 与 §9 风险，产品化前必须修）。
  **Minor 6 项**：图对数 14→17、defaultObject 1→2 pin、截图 7→11 张、`_1/_2` 另有 2 处真实 SCS 属性变化未说明、
  131/311 表述混淆、`_stats` warnings 与 graph JSON 不一致——已在 v2 报告中逐项修正。
- 仍有 TODO（不阻塞结论）：重跑 full YAML 独立对齐档 2 数据；其余 7 张截图逐张核对；更多非 `BP_` 前缀资产解析率抽样。
- 详细矩阵、复现命令与 backlog 见 `artifacts/blueprint-diff-poc/verify/REPORT.md`。

## 9. 工作量与风险（估算，以 POC 实测校准）

| 工作项 | 估算 | 说明 |
|---|---|---|
| 档 2 产品化（节点列表 JSON + 可视化报告） | 2-3 人日 | 基于现有 full 导出即可；复用 POC viewer 的列表视图 |
| 档 3 静态主线 MVP（UE5.4-5.6） | 约 1.5-2 周单人 | 解码器产品化（版本门控/容错/回归语料）+ 语义 diff 引擎 + viewer 集成（HTML 报告 / Tortoise GUI 模式）+ 测试 |
| 档 3 静态主线稳健版（含 UE4 老资产/多版本回归） | 约 2-4 周 | 增加版本语料、deprecated pin 路径、自定义节点尾块兜底、性能优化 |
| 编辑器辅助模式（无头 commandlet + 多版本构建） | 3-5 人日 MVP / 带 UI 2-4 人周 | POC 骨架可复用；主要成本在版本矩阵与分发 |
| CI 校准器（用引擎 truth 做离线回归） | 2-3 人日 | 复用 T2 commandlet 与对比脚本 |

主要风险与缓解：

1. **版本漂移**：pin 序列化随引擎版本变化（7 个 CustomVersion 闸门已识别）→ 从包内读版本并**收紧为 fail-closed**：缺失版本条目的包不回退现代布局，而是拒绝或降级档 2；为每个支持版本准备语料。
2. **cooked 资产无图**：明确产品边界（仅编辑器保存的 loose 资产），对 cooked 包提示“不可做图 diff”。
3. **节点标题/专用 diff 语义**：标题仅展示；Timeline 等节点专用检测需白名单补足，避免声称与原生 diff 100% 一致。
4. **FText/对象引用复杂度**：已覆盖 5 种 FText history；缺依赖环境会导致对象引用空值（对比时标注，不作为判定）。
5. **性能/可读性**：超大图需虚拟化/Canvas；默认折叠 minor（移动/注释）降噪。
6. **维护成本**：静态解码器是长期资产，需要语料与回归测试；编辑器 truth 校准可降低风险。
7. **失败策略/退出码（T5 Major 2）**：空图资产 `stats.success=false` 但 CLI 退出码 0；非蓝图资产退出码 0 + 0 graph + warning；
   `extract-batch` 恒 0 且按 loadError 计 parsed。产品化前必须先修（显式 unsupported/empty 状态 + 可配置非零退出码 + batch 汇总口径）。

## 10. 建议与下一步

1. **立即落地档 2**：把节点列表 diff 可视化接入现有 `UAssetExporter`（`diff --format=html` 或 Tortoise GUI 模式），成本低、可先覆盖日常审查。
2. **以静态解析为档 3 主线**：按里程碑推进——(M1) 解码器产品化（迁移 POC + 版本门控 + 容错/回归语料）；
   (M2) 语义 diff 引擎（GUID 配对、6 类变更、minor 分类）；(M3) viewer 集成/报告产物；(M4) 用编辑器 commandlet + truth 做 CI 校准；
   同时先修 T5 提出的失败策略/退出码与版本门控收紧问题（否则 CI 门禁不可靠）。
3. **编辑器辅助作为“校准器/高保真模式”**：不进主链路；用于离线回归语料生成、疑难资产诊断，以及与原生 diff 口径对齐。
4. **明确边界**：只承诺编辑器保存的 loose 资产；cooked 包降级；不做三路 merge（官方 merge 也只是复制粘贴，并发靠文件锁）。
5. **UX 对标原生**：差异树 + 并排图 + 色码 + Next/Prev + 锁定缩放 + 未变灰显 + 删除 ghost + 文本 diff 导出；默认折叠 minor 噪声。

## 附录 A：证据索引

| 证据 | 路径 |
|---|---|
| 共享契约 | `artifacts/blueprint-diff-poc/CONTRACT.md` |
| 静态解析 POC 代码 | `artifacts/blueprint-diff-poc/extractor/`（Codec/PinDecode/AssetExtractor/Mutator/YamlNormalizer） |
| 静态解析产物 | `artifacts/blueprint-diff-poc/extractor/out/`（8 资产 graph JSON + stats + mutants + semantic-diff） |
| 静态 vs truth 对比 | `artifacts/blueprint-diff-poc/extractor/comparison-truth.md` |
| 编辑器 truth + 原生 diff + 对比 | `artifacts/blueprint-diff-poc/editor-truth/`（README.md/comparison.md/out/native-diff/mutants） |
| 可视化 demo | `artifacts/blueprint-diff-poc/viewer/`（index.html + README + screenshots） |
| 外部先例调研 | `artifacts/blueprint-diff-poc/research/prior-art.md` |
| 独立验证 | `artifacts/blueprint-diff-poc/verify/REPORT.md` |

## 附录 B：复现命令（摘要）

```powershell
# 静态解析（POC）
dotnet run --project artifacts/blueprint-diff-poc/extractor -c Release -- export --asset=<uasset> --output=<out.graph.json>
# 语义 diff
dotnet run --project artifacts/blueprint-diff-poc/extractor -c Release -- diff --base=<a.graph.json> --mine=<b.graph.json> --output=<diff.md>
# 可视化 demo：直接打开
Start-Process artifacts/blueprint-diff-poc/viewer/index.html
# 重建 demo 数据/截图
node artifacts/blueprint-diff-poc/viewer/tools/build-demo-data.js
node --test artifacts/blueprint-diff-poc/viewer/tools/diff.test.js
powershell -NoProfile -ExecutionPolicy Bypass -File artifacts/blueprint-diff-poc/viewer/tools/take-screenshots.ps1
# 编辑器 truth（需要 G:\EpicGames\UE_5.6；临时工程在 artifacts/tmp/ue-probe/proj）
<engine>\Engine\Binaries\Win64\UnrealEditor-Cmd.exe <tmp project>.uproject -run=GraphDump -OutDir=<out> -Assets=<comma-separated> -unattended -nosplash -nullrhi -stdout
```

## 附录 C：术语与环境

- **Extras**：UAsset 导出对象中 tagged properties 之后的未反射字节；蓝图节点在此存放 pin 定义与连线。
- **Ubergraph / FunctionGraph / MacroGraph**：蓝图中的事件图 / 函数图 / 宏图。
- **Ground truth**：UE 编辑器加载资产后直接读取运行时对象（节点/Pins/LinkedTo）得到的权威数据；与磁盘字节存在规范化差异，用于校验语义。
- **custom version 门控**：按包内记录的引擎自定义版本决定字段是否存在，保证跨版本解析正确。
- 环境：.NET 8/11 SDK、UAssetAPI 1.1.0、UE 5.6.1（`G:\EpicGames\UE_5.6`）、Node.js（viewer 单测/数据构建）、Edge/Chrome headless（截图）。