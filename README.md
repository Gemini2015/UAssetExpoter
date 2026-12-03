# UAssetExporter

将 Unreal Engine 的 `.uasset` / `.umap` 导出为可读 YAML，并直接对两个资产做**语义化 diff**，
便于版本对比、内容审查和接入 TortoiseSVN / TortoiseGit。

## 功能特性

- **导出**：uasset/umap → 结构化 YAML，覆盖属性、DataTable 行、蓝图节点、蓝图字节码、Import Table、
  包级载荷（BulkData / Trailer / AdditionalFiles）等。
- **内置 diff**：无需外部工具即可输出可读的语义化差异报告（console / text / markdown / json / html），
  带明确退出码（CI 可直接使用）、glob 忽略规则、二进制载荷单独分区。
- **蓝图 node graph 可视化 diff**：`diff --format=html` 生成**单文件自包含 HTML 报告**（无外网依赖、双击可开），
  档 2 节点列表 diff + 档 3 节点/pin/连线拓扑 diff（离线静态解析 Extras，无需 UE 编辑器）；详见
  [docs/blueprint-graph-diff.md](docs/blueprint-graph-diff.md)。
- **兜底覆盖**：对 UAssetAPI 无法语义解码的二进制载荷输出稳定 hash（`RawDataHash` / `RawSerialHash` /
  `Payloads.*` / `ExtrasHash`），保证网格、纹理、音频等大块数据的变化不会被静默丢失。
- **Tortoise 集成**：一条 `setup` 命令注册为 `.uasset` / `.umap` 的 diff viewer。
- **健壮性**：解析看门狗（超时 / 内存）防止异常资产拖垮机器；临时文件并发安全；确定性输出。

### 导出覆盖范围

| 数据类型 | 导出方式 |
|---------|---------|
| Export 对象属性 | 完整序列化为 YAML（覆盖 UAssetAPI 1.1.0 全部 129 个 PropertyData 子类） |
| DataTable 行数据 | 完整序列化，行键排序，行增删/值变化均可检测 |
| 蓝图节点（K2Node/EdGraph） | 输出属性与 `Owner` 归属；`full` 模式额外输出未解码字节的 `ExtrasHash`（含 pin/连线数据） |
| 蓝图字节码 | `nodeCount` / `bytecodeSize` / `bytecodeHash`（`full` 模式额外输出节点类型列表） |
| Import Table（外部依赖） | 去重 + 排序后的完整路径列表（普通资产与蓝图都输出） |
| RawExport 原始数据 | `RawDataHash` + `RawDataSize`（如骨骼网格/静态网格主体数据） |
| 无法语义覆盖的 Export 字节 | `RawSerialHash` + `RawSerialSize` 兜底 |
| NormalExport 附加字节 | `ExtrasHash` + `ExtrasSize`（`full` 模式输出全部；`minimal` 模式仅不透明导出） |
| 包级载荷 | `Payloads.BulkData` / `Payloads.Trailer` / `Payloads.AdditionalFiles`（hash + 大小） |
| 包元信息 | `Package`（引擎版本、ObjectVersion、PackageFlags、Import/Export 数量） |
| 引用 | 硬引用 `TObjectPtr[...]`、软引用 `TSoftObjectPtr[...]`、Delegate/Weak/Class/Interface 等 |
| 大字节数组 / 未知二进制属性 | 确定性 hash + 大小（不再是无信息占位） |

### diff 能力

- 按对象模型递归比较（不是逐行文本 diff）：字典按键、列表按 `Owner/Name`、`Name` 或 `Name/Class`
  身份匹配；导出增删、属性改动、载荷变化分别归类。
- 输出分区：`Added` / `Removed` / `Changed` / `Binary payload changes`，末尾给出汇总。
- **蓝图 node graph diff（`--format=html`）**：额外静态解析蓝图图结构并生成单文件 HTML 报告：
  - 档 2 节点列表 diff：节点增删/移动/属性变化；
  - 档 3 node graph diff：节点 + pin + 连线的并排/叠加可视化，6 类变更高亮与 pin/连线明细；
  - 图 diff 与语义 diff 并列展示；非蓝图/空图/cooked 资产自动降级并提示。
- 退出码：`0` 无差异、`1` 有差异（语义 diff 或图 diff 任一有变化）、`2` 出错（报告模式；GUI 模式兼容旧行为恒返回 0）。
  忽略规则：`--ignore=<glob>`（可重复）、`--ignore-file=<path>`、`--ignore-payloads`（只作用于语义 diff，不影响图 diff）。

### 蓝图 node graph 可视化 diff

`diff --format=html` 会在语义 diff 之外，**离线静态解析**两个资产的蓝图图数据（节点/pin/连线）并生成
单文件自包含 HTML 报告：档 2 节点列表 diff + 档 3 node graph 并排/叠加 diff。无需 UE 编辑器、无外网依赖，
双击即可在浏览器中查看；非蓝图/空图资产自动降级。详见 [docs/blueprint-graph-diff.md](docs/blueprint-graph-diff.md)。

![Node Graph diff 示例：连线改指变更（+2/−2 连线）](docs/images/blueprint-graph-diff-level3.png)

## 快速开始

### 安装配置

双击 `UAssetExporter.exe`（或执行 `UAssetExporter setup`），自动注册为 TortoiseSVN / TortoiseGit
的 `.uasset` / `.umap` diff viewer。配置成功后会弹出提示框。

配置完成后，在 TortoiseSVN/TortoiseGit 中对资产执行 diff 时，会自动调用本工具比较（默认 GUI 模式：
导出两份 YAML 后调用 TortoiseGUI / VS Code 展示；找不到 GUI 工具时自动降级为文本报告）。

## 命令行用法

### setup — 注册为 Tortoise diff 工具

```
UAssetExporter setup
```

会写入以下命令（`.uasset` 与 `.umap` 各一条）：

```
"<exe路径>" diff --base %base --mine %mine
```

### export — 导出为 YAML

```
UAssetExporter export --asset=<path> --output=<path> [--blueprint-detail=<level>] [--engine-version=<ver>]
```

### diff — 比较两个 uasset/umap 文件

```
UAssetExporter diff --base=<path> --mine=<path> [--blueprint-detail=<level>] [--engine-version=<ver>]
                    [--format=<format>] [--output=<path>] [--quiet] [--gui]
                    [--ignore=<glob>...] [--ignore-file=<path>] [--ignore-payloads]
```

- 不指定 `--format/--output/--quiet/--gui`：GUI 模式（兼容 Tortoise；退出码恒 0）。
- 指定 `--format=console|text|markdown|json|html`：报告模式（不启动 GUI；退出码 0/1/2）。
  `html` 生成单文件自包含可视化报告（档 2 节点列表 + 档 3 node graph；见
  [docs/blueprint-graph-diff.md](docs/blueprint-graph-diff.md)）。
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
| `--quiet` | diff 只返回退出码 | - |
| `--gui` | diff 强制外部 GUI 工具 | - |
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

# 只看退出码（CI 门禁）
UAssetExporter diff --base=old.uasset --mine=new.uasset --quiet
```

## 解析看门狗（大资产 / 异常包保护）

仅 `export` / `diff` 的解析阶段启用（`--help`/`setup` 不启用）。超限时输出可操作错误并以退出码 2 中止，
避免 UAssetAPI 在个别控制绑定（ControlRig）资产上解析放大拖爆内存或长时间无响应：

| 环境变量 | 说明 | 默认值 |
|---------|------|--------|
| `UASSET_EXPORTER_TIMEOUT_SECONDS` | 单文件解析超时（秒） | `600` |
| `UASSET_EXPORTER_MAX_MEMORY_MB` | 单文件解析内存上限（MB） | `max(4096, 70% 可用内存)` |

## 编译与测试

需要 [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0)。

```bash
# Debug 编译
dotnet build src/UAssetExporter/UAssetExporter.csproj

# 运行测试（xUnit，102 用例：确定性、已知差异、盲区篡改检测、CLI 退出码/`--gui` 互斥、蓝图图提取/图 diff/HTML 报告等）
dotnet test tests/UAssetExporter.Tests/UAssetExporter.Tests.csproj

# Release 编译 + 打包（推荐）
publish.bat
```

`publish.bat` 会执行自包含 Release 编译，并将产物和 README 打包为 `publish/UAssetExporter.zip`。

测试语料在 `tests/fixtures/`（UE 模板演示资产，来源见 `tests/README.md`）；全量冒烟脚本见
`tests/smoke/smoke-export.ps1`。

## 已知限制

- UAssetAPI 1.1.0 对部分 ControlRig 类资产（如 `CR_Mannequin_Body.uasset`）解析存在内存放大/耗时数分钟的
  问题，属库缺陷；本工具通过看门狗（默认 600s / 自适应内存）保护机器，可用环境变量提高阈值后重试。
- 二进制载荷兜底 hash 是**字节级**检测：资产整体重新序列化（名字表索引变化等）时，可能报告部分
  `Binary payload changes` 伪差异；需要只看语义变化时加 `--ignore-payloads`。
- 纹理像素、网格顶点等大块数据不做逆向下采样/解码，只提供 hash + 大小以检测“是否变化”；
  MovieScene 动画通道为通道级摘要（可检测变化，不逐关键帧展开）。
- **蓝图 node graph diff**：仅支持**编辑器保存**的 loose `.uasset`（cooked/发布包图数据被剥离）；
  实测 UE 5.6.1；`--ignore*` 忽略规则只作用于语义 diff、不影响图 diff；节点标题为启发式展示，
  不参与差异判定；超大蓝图（上千节点）渲染性能有限。**大图可读性**：档 3 默认按整图 Fit，节点多时
  视图缩放很小；可滚轮缩放/拖拽，或勾选“只看有变更的节点”后再查看/`Fit`。
- GUI 模式依赖系统已安装 TortoiseSVN / TortoiseGit / VS Code 之一。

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
├── Program.cs                 # CLI（setup/export/diff）
├── Exporters/                 # 资产导出器（Generic / Blueprint）+ 包载荷/兜底 hash
├── Converters/                # PropertyData → 可序列化对象、引用解析、确定性格式化
├── Diff/                      # 对象树 diff 引擎、路径、忽略规则、格式化器、解析看门狗
├── BlueprintGraph/            # 蓝图图数据静态解码（Extras/pin/连线）、图语义 diff、HTML 报告渲染
├── Resources/GraphViewer/     # HTML 报告内嵌 viewer 资源（模板/JS/CSS，无外部依赖）
└── DiffToolFinder.cs / TortoiseDiffSetup.cs   # 外部 GUI diff 工具与 Tortoise 注册
```

## License

[MIT](LICENSE)

