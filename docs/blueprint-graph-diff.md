# 蓝图 node graph diff（档 2 / 档 3 可视化）

> 本文说明 UAssetExporter 的蓝图 node graph diff 能力：如何生成、报告里有什么、工作原理、支持范围与限制。
> 设计依据与可行性论证见 `docs/blueprint-diff-feasibility.md`（Round-1 调研报告）。

## 1. 能力概览

`UAssetExporter diff` 新增 `--format=html`：会额外**离线静态解析**两个 `.uasset` 的蓝图图数据，生成一份
**单文件自包含 HTML 报告**（无需服务器、无外网依赖，双击即可用浏览器查看）：

| 视图 | 能力 | 说明 |
|---|---|---|
| 档 2 · 节点列表 diff | 节点级增删/移动/属性变化 | 不重建 pin/连线；节点级审查、快速定位 |
| 档 3 · Node Graph diff | 节点 + pin + 连线的并排/叠加 node graph | 6 类变更高亮（新增/删除/移动/属性/pin/连线），点击节点看 pin/连线明细 |
| 语义 diff 摘要 | 原有 uasset 语义 diff | 与 graph diff 并列展示（CDO/组件/导入/载荷等） |

![Node Graph diff 示例：真实字节变异的连线改指（+2/−2 连线）](images/blueprint-graph-diff-level3.png)

## 2. 快速开始

```powershell
# 生成单文件 HTML 报告（推荐显式 --format=html）
UAssetExporter diff --base=old.uasset --mine=new.uasset --format=html --output=diff.html

# --output 以 .html/.htm 结尾且未指定 --format 时，自动按 html 处理
UAssetExporter diff --base=old.uasset --mine=new.uasset --output=diff.html
```

- 报告写入 `--output` 指定路径；未指定时输出到 stdout（建议总是给 `--output`）。
- 退出码：`0` 无差异；`1` 有差异（语义 diff 或图 diff 任一有变化）；`2` 解析/生成错误。
  与其它格式一致，可直接用于 CI 门禁（`--quiet` 只返回退出码）。
- TortoiseSVN/TortoiseGit 的既有 `setup` 注册保持旧行为（legacy GUI diff）；需要可视化 graph diff 时，
  在 Tortoise 的 diff 命令里使用 `diff --format=html --output=%temp%\xxx.html`（或作为自定义 diff 工具配置）。

### 报告内容

- **Header**：base/mine 资产路径与文件名、数据来源徽标（`static-extras-decoder`）、两侧图/节点/pin/连线统计、
  图 diff 计数、语义 diff 摘要。
- **档 2 页**：按函数图分组的节点列表 diff（新增/删除/移动/属性变化），支持过滤/搜索/隐藏未变更/节点明细。
- **档 3 页**：Side-by-side 并排或 Overlay 叠加渲染 node graph；滚轮缩放、拖拽平移、Fit、只看变更；
  图例与 pin 类别配色；点击节点联动右侧 pin/连线明细；空图/数据不足/非蓝图资产显示降级提示。
- **语义 diff 明细**：可展开的前 N 条非 binary 变更（路径/旧值/新值）。
- **Warnings/限制**：解析警告（版本假设、非蓝图、cooked 包等）与已知限制说明。

![档 2：节点列表 diff（真实字节变异：节点移动）](images/blueprint-graph-diff-level2.png)

## 3. 工作原理

1. **解析**：沿用 UAssetAPI 解析 `.uasset` 的包结构（Export/Import/NameMap/tagged properties）；
2. **图提取**：从 `UEdGraph` 导出对象识别图与节点（NodeGuid/NodePosX-Y/类名/属性），
   从 `NormalExport.Extras` 静态解码每个节点的 `UEdGraphPin` 数组与 `LinkedTo` 拓扑
   （pin 身份 = `(nodeGuid, pinGuid)`），形成与引擎无关的 `GraphDocument`（schema 见 `GraphContracts.cs`）；
3. **语义 diff**：按 `nodeGuid` 匹配节点、`(nodeGuid,pinGuid)` 匹配 pin、无向逻辑边去重后比较连线；
   输出 `GraphDiffSummary`（节点/位置/属性/pin/连线计数）；
4. **报告**：把两侧 `GraphDocument`、图 diff 摘要、语义 diff 摘要内嵌进单文件 HTML（内嵌 viewer 资源），
   浏览器端渲染与交互。

性能（UE 5.6.1、本机实测）：**131 节点蓝图解码约 7–12ms/资产**；HTML 生成约 2–13ms；典型报告约 650KB。
回归测试：`dotnet test tests/UAssetExporter.Tests -c Release` 共 **102 个用例**（既有 62 + 图能力新增 40，约 36s）。

## 4. 支持范围与限制

- **只支持编辑器保存的 loose `.uasset`**：cooked/发布包中蓝图图数据会被剥离，无法做 node graph diff；
- 实测引擎版本：**UE 5.6.1**（`--engine-version=5.0..5.6` 走同一解码器与版本门控，旧版布局未实测覆盖）；
  包内缺失 CustomVersion 条目时按“现代布局假设 + warning”解析（fail-open），关键布局不可识别时失败并告警；
- `--ignore/--ignore-file/--ignore-payloads` **只作用于语义 diff**，不改变图 diff；
- 非蓝图资产（DataTable/网格/纹理等）：报告正常生成，graph 区显示“不支持图解析”的降级提示，语义 diff 仍展示；
- 节点标题为启发式（如函数/变量 member name），仅用于展示，不参与差异判定；
- **大图可读性**：档 3 默认按整图 Fit，节点多/坐标跨度大时视图缩放很小；可滚轮缩放、拖拽平移，
  或勾选“只看有变更的节点”后再查看/`Fit`；
- 超大蓝图（上千节点）报告与渲染会变慢，当前按百节点量级优化；
- 不做三路合并（merge）。

## 5. 相关文件

| 路径 | 说明 |
|---|---|
| `src/UAssetExporter/BlueprintGraph/` | 静态解码、图提取、图语义 diff（`GraphCodec/PinDecoder/VersionGates/BlueprintGraphExtractor/GraphDiffEngine`） |
| `src/UAssetExporter/BlueprintGraph/Render/GraphHtmlReport.cs` | HTML 报告生成入口 |
| `src/UAssetExporter/Resources/GraphViewer/` | 内嵌 viewer 资源（模板/JS/CSS，无外部依赖） |
| `src/UAssetExporter/BlueprintGraph/GraphContracts.cs` | 数据模型与 JSON 约定 |
| `tests/UAssetExporter.Tests/Graph*Tests.cs` | 图提取/图 diff/HTML/CLI 回归测试 |

## 6. 验证

- 解码结果已与 UE 编辑器 commandlet 导出的 ground truth 在 8 个资产上逐项一致（图/节点/pin/连线与位置：
  311 节点 / 1249 pin / 662 有向连线）；`title`（启发式 vs 引擎运行时文本）与 1 处夹具缺依赖导致的
  `defaultObject` 空值为**已知非语义差异**，详见 Round-1 报告（`docs/blueprint-diff-feasibility.md` §6.1）；
- Round-2 生产化回归：102 个 xUnit 用例全绿（含提取基线 131/554/292、图 diff 全 0/变异检出、
  HTML 自包含与降级、CLI 退出码矩阵）；构建/测试/CLI/HTML/发布由独立验证代理复核
  （验证产物 `artifacts/blueprint-diff-poc/round2/verify/REPORT.md` 为本地记录，不入库）。