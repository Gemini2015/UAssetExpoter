# UAssetExporter 迭代计划 — 增强 uasset diff 能力（Round 1）

> 本文档是 Agent 团队的共享契约。所有实现/测试/验证都必须以本文档为准。
> 工作区根目录：`<repo>`（下称 `<repo>`）。
> UE 工程根目录：`<ue-project-root>`；测试语料：`<repo>\..\tests` 与 `<repo>\..\Content`。

## 0. 目标

把 UAssetExporter 从“能导出、能拉起 GUI diff”提升为**可独立完成语义化 uasset 对比**的工具：

1. **消除静默盲区**：RawExport.Data、NormalExport.Extras、包级 Trailer/AdditionalFiles/BulkData 目前完全不可见
   （15MB 骨骼网格、纹理像素数据变更无法被 diff 发现）。
2. **内置 diff 能力**：不依赖外部 GUI 也能输出可读的语义化差异报告 + 明确退出码，支持
   console / text / markdown / json 与忽略规则；GUI 模式保持向后兼容。
3. **可回归**：为上述能力建立 xUnit 测试与“篡改字节即可感知”的验收测试。
4. **文档与发布**：README 更新、publish 打包、`.umap` 注册支持。

## 1. 基线证据（2026-12-03 已实测）

- `<repo>\README.md` 声称“完整覆盖对游戏逻辑有影响的数据”，但实测：
  - `Content\Characters\Mannequins\Meshes\SKM_Manny_Simple.uasset`：主资产是 `RawExport`，
    `Data = byte[11,951,534]`，当前导出 YAML 仅 1.4KB 且**无任何 hash**（`Extras` 为 0 字节，
    GenericExporter 只对非 NormalExport 的 `Extras` 做 hash）→ 网格变更不可见。
  - `Content\Weapons\Pistol\Textures\T_Pistol_D.uasset`：像素数据在 `asset.Trailer`（782,566 字节），
    当前完全不导出；`NormalExport.Extras` 56 字节（FByteBulkData 头）也不导出。
  - `Content\Weapons\Rifle\Meshes\SM_Rifle.uasset`：主 `RawExport.Data = 3,368` 字节不可见。
  - 蓝图导出器（`BlueprintExporter`）不输出 Import Table；非 NormalExport 直接丢弃。
  - `AssetClass` 取 `Exports[0]` 的类，导致网格显示 `AnimCurveMetaData`、umap 显示 `Blueprint`。
- `diff` 子命令只会写临时 YAML 并调用 Tortoise/VSCode；没有文本/JSON 报告，退出码永远是 0，
  临时文件路径固定（`%TEMP%\UAssetExporter\base_<name>.yaml`，并发会互相覆盖）。
- 无测试工程（`tests\UAssetExporter.Tests` 原为空目录）。
- 语料与已知期望（`<repo>\..\tests`）：
  - `BP_CameraGlitch_old/new.uasset`：`GlitchPostProcessMaterial` 由 `M_HurtGlitch` → `M_HurtGlitch_01`，
    新增 `DesaturationPostProcessMaterial`。
  - `BP_Player_10001_1/2.uasset`：`EnergySprintDrain` 25→10，删除 `SprintRechargeAmount`。
  - `DT_Items_old/new.uasset`：`Rows["80001"].MeleeDamage` 10→30（注意不是 90001；90001 行两侧同为 10，
    T3 已实测确认）。
  - 同文件导出两次字节级一致（确定性基线 OK）。
- 工具链：.NET SDK 11.0.100，可构建 net8.0；nuget.org 可达；UAssetAPI 1.1.0 已是最新（支持 UE5.6/5.7）。

## 2. 交付物与分工

| 任务 | 负责人 | 写入范围 |
|---|---|---|
| T1 导出覆盖率与确定性 | `exporter` | `src/UAssetExporter/Converters/**`、`src/UAssetExporter/Exporters/**` |
| T2 内置 Diff 引擎 + CLI + umap 注册 | `diff` | `src/UAssetExporter/Diff/**`（新）、`src/UAssetExporter/Program.cs`、`DiffToolFinder.cs`、`TortoiseDiffSetup.cs` |
| T3 测试工程与语料 | `tests` | `tests/**` |
| T4 验证者预研（期望/篡改夹具/脚本） | `verifier` | `artifacts/verify/**` |
| T5 Round-1 独立验证（依赖 T1/T2/T3） | `verifier` | `artifacts/verify/**` |
| T6 集成、文档、发布、git | `lead`（root） | 根目录文件、`.gitignore`、`README.md`、`publish.bat`、`*.sln`、`*.csproj` |

**协调规则**
- 只写自己范围内的文件；需要改别人范围时先给 lead 发消息，不要直接改。
- 不执行任何改变 git 状态的命令（commit/checkout/stash/clean/reset）；commit 由 lead 统一做。
- 临时脚本/产物只写 `artifacts/tmp/`（自建目录）或各自 `artifacts/verify/`；禁止写工作区之外。
- 所有路径用字面量绝对路径或 `Join-Path`；禁止 `"$变量\文件名"`。
- 并发构建可能抢 `obj/bin` 锁：`dotnet build` 失败先重试（最多 5 次，间隔 3s），仍失败再报告。
- 不要启动长期后台服务；不要动 `publish/`（lead 最后发布）。

## 3. 契约 A：导出输出格式（T1 实现，T2/T3/T4 依赖）

保持现有输出键与语义**向后兼容**，在两类导出器（Generic/Blueprint）顶部增加：

```yaml
AssetPath: /Game/...
AssetClass: SkeletalMesh        # 修正：取 bIsAsset 的导出（无则包名同名导出，再退化为 Exports[0]）
EngineVersion: VER_UE5_6
Package:
  RecordedEngineVersion: "5.5.0-..."   # asset.RecordedEngineVersion，ToString 稳定形式
  ObjectVersion: VER_UE4_...
  ObjectVersionUE5: PACKAGE_SAVED_HASH
  PackageFlags: PKG_...
  ImportCount: 15
  ExportCount: 7
Payloads:                        # 仅非空项；格式 "md5[<32位小写hex>] (<N> bytes)"
  BulkData: "..."                # asset.BulkData 非 null 时
  AdditionalFiles: "md5[...] (4 bytes)"
  Trailer: "md5[...] (782566 bytes)"
  AppendedNullBytes: 0           # asset.AppendedNullBytes != 0 时输出
Imports:                         # 两类导出器都输出；去重 + 按 Ordinal 排序
  - /Game/...
```

每个导出对象（Generic 的 `Exports`、Blueprint 的 `OtherExports`、`Components`）增加兜底字段：

- `ExtrasHash` / `ExtrasSize`：任意 Export 的 `Extras.Length > 0` 时输出；
  值格式 `ExtrasHash: "md5[<hex>]"`、`ExtrasSize: <N>`。
- 非 `NormalExport`（如 `RawExport`）：
  - 有 `Data` 字节（`RawExport.Data` 等，通过反射/类型判断/`IEnumerable<byte>`）且非空：
    `RawDataHash: "md5[<hex>]"`、`RawDataSize: <N>`；
  - 兜底：`SerialSize > 0` 且能从原文件读到 `[SerialOffset, SerialOffset+SerialSize)`：
    `RawSerialHash: "md5[<hex>]"`、`RawSerialSize: <N>`。
- `NormalExport` 且 `Data` 为空、`Extras` 为空、`SerialSize > 0`：输出 `RawSerialHash/RawSerialSize`
  作为“该导出字节级兜底”（语义已覆盖的导出不要重复输出，避免噪音）。
- 新增的兜底字段必须**确定性**（同一文件多次导出一致）。

其它 T1 要求：

- **确定性**：Imports 去重排序；`DataTable.Rows` 按键排序；`MapPropertyData` 键排序；
  所有 float/double/紧凑结构体格式化使用 `CultureInfo.InvariantCulture`（修掉 locale 隐患）。
- **鲁棒性**：单个属性转换异常不得让整份导出失败：捕获后输出稳定占位串（含类型名 + 原始哈希），
  并在最终报告说明。单个导出同样兜底。
- **属性类型覆盖**：用反射枚举 `UAssetAPI.PropertyTypes.*` 的 `PropertyData` 子类，补齐明显缺口
  （至少：Delegate/MulticastDelegate、WeakObject、LazyObject、SoftClass、Class、Interface、
  FieldPath、Optional 等；能解析引用就解析引用）。未知类型走确定性兜底，禁止 `RawValue.ToString()`
  这类可能不稳定输出作为唯一信息（必须附带 hash）。
- **AssetClass 修正**（见上）。
- 新增 `src/UAssetExporter/Exporters/ExportSerializer.cs` 已由 lead 放置，统一 YAML 序列化；
  T1 可以扩展但不要删除；T2 也是唯一序列化入口。
- 不修改 `Program.cs`（T2 负责）。`ExportOptions` 可以新增带默认值属性
  （如 `IncludeRawHashes = true`、`StableOrdering = true`），Program 不传也必须默认开启。

## 4. 契约 B：Diff 引擎与 CLI（T2 实现，T3/T4 依赖 API）

新增 `src/UAssetExporter/Diff/`（namespace `UAssetExporter.Diff`），全部 public、可单测、无进程/全局状态：

```csharp
public enum ChangeKind { Added, Removed, Changed }
public sealed record DiffEntry(string Path, ChangeKind Kind, object? BaseValue, object? MineValue, bool IsBinary);
public sealed class DiffOptions {
    public IReadOnlyList<string> IgnorePatterns { get; init; } = Array.Empty<string>();
    public bool IgnorePayloads { get; init; }
    public int MaxValueLength { get; init; } = 160;
}
public sealed class DiffSummary {
    public int Changed, Added, Removed, Ignored, BinaryChanged; // 至少这些
    public IReadOnlyDictionary<string,int> Sections { get; }    // 顶层段 -> 变更数
}
public sealed class DiffReport {
    public IReadOnlyList<DiffEntry> Changes { get; }
    public IReadOnlyList<DiffEntry> Ignored { get; }
    public DiffSummary Summary { get; }
    public bool HasChanges { get; }             // 仅统计未忽略的 Changes
}
public static class DiffEngine {
    public static DiffReport Compare(IReadOnlyDictionary<string,object?> baseRoot,
                                     IReadOnlyDictionary<string,object?> mineRoot,
                                     DiffOptions options);
}
public static class DiffFormatters { public static string Format(string name, DiffReport r, ...); } // console|text|markdown|json
```

路径与匹配规则：

- 字典：`Parent.Key`；Key 含 `.`/空格/特殊字符时用 `Parent["key"]`；根下直接用 `Key`。
- 列表若元素全是含 `Name` 的字典 → 按 `Name` 匹配，段写作 `Props[Name=EventGraph]`；
  否则按下标匹配 `List[3]`，并给出 Added/Removed。
- 叶值比较：标量用稳定序列化（数字 invariant）；字典/列表继续递归。
- `IsBinary`：路径以 `Payloads.` 开头，或末段属于
  `ExtrasHash/ExtrasSize/RawDataHash/RawDataSize/RawSerialHash/RawSerialSize`。
- 忽略规则：`--ignore=<glob>` 可重复、`--ignore-file=<path>`（每行一条，`#` 注释）。
  glob 支持 `*`（任意段内字符）与 `?`；匹配规则：整路径 glob 匹配，或路径以 `pattern.` 开头。
  被忽略的差异进入 `Ignored`，不影响 `HasChanges`。`--ignore-payloads` 等价于忽略所有 `IsBinary`。
- 输出格式：
  - `console`：分组可读报告（`+`/`-`/`~`），末尾汇总；无差异输出 `No differences.`。
  - `text`：同 console 但无颜色/ANSI 控制符。
  - `markdown`：`# UAsset Diff`、`## Added/Removed/Changed`、代码围栏；无差异时一行说明。
  - `json`：System.Text.Json：`{base, mine, hasChanges, summary:{changed,added,removed,ignored,binaryChanged}, changes:[{path,kind,base,mine,binary}], ignored:[...]}`。
- CLI（`Program.cs` docopt）：
  ```
  UAssetExporter diff --base=<path> --mine=<path> [--blueprint-detail=<level>] [--engine-version=<ver>]
                      [--format=<console|text|markdown|json>] [--output=<path>] [--quiet]
                      [--gui] [--ignore=<glob>...] [--ignore-file=<path>] [--ignore-payloads]
  ```
  - 无 `--format/--quiet/--output/--gui`：**保持旧行为**（写 YAML 到唯一临时目录 + 调 GUI；
    找不到 GUI 工具时不再报错退出，改为输出 text 报告并返回语义退出码）。
  - 指定 `--format`：不启动 GUI，输出到 stdout 或 `--output` 文件。
  - 退出码：0 = 无（未忽略）差异；1 = 有差异；2 = 错误（文件缺失/解析失败/参数错误）。
    `--quiet` 不输出内容只返回退出码。
  - GUI 模式临时目录唯一：`%TEMP%\UAssetExporter\<8位hash>-<pid>\`（或等价方案），并发不覆盖。
  - 保留现有 `export`/`setup` 行为不变（除统一用 `ExportSerializer`）。
- Tortoise：`TortoiseDiffSetup` 同时注册 `.uasset` 与 `.umap`（同一命令）；`imports` 兼容 C# 内置。
- 解析失败：输出明确错误（含文件与异常摘要），退出码 2；不要抛未捕获异常。

## 5. 契约 C：测试（T3 实现）

- 工程已由 lead 创建：`tests/UAssetExporter.Tests/UAssetExporter.Tests.csproj`（xunit + ProjectReference 主工程），
  已加入 `UAssetExporter.sln`；T3 只在该目录内工作。
- 夹具：复制到 `tests/fixtures/`（保持从 `<repo>\..\tests` 与 `<repo>\..\Content` 拷贝）：
  `BP_CameraGlitch_old/new.uasset`、`DT_Items_old/new.uasset`、`BP_Player_10001_1/2.uasset`、
  `SM_Cube.uasset`、`T_GridChecker_A.uasset`（缺失时测试 Skip 并提示，但本机应存在）。
  另写 `tests/README.md` 说明夹具来源与运行方式。
- 必需测试（xunit，尽量快，整套 <60s）：
  1. 确定性：每个夹具导出两次，YAML 字节一致。
  2. 已知差异：三对语料经 `DiffEngine` 得到预期路径/值（见 §1），且 `HasChanges == true`。
  3. 自反性：同一资产导出两次比较 `HasChanges == false`。
  4. 盲区兜底：`SM_Cube` 复制到临时目录后翻转其 `RawExport.Data` 内 1 字节 → `DiffEngine`/导出
     能检测到 `RawDataHash` 变化（用 UAssetAPI 取 SerialOffset 定位；不得修改夹具本体）。
  5. 包载荷：`T_GridChecker_A` 复制后翻转文件末尾 `AdditionalFiles` 区 1 字节 → `Payloads.AdditionalFiles` 变化可检测；
     `SM_Cube`（Trailer 1,084 字节）复制后翻转 Trailer 区 1 字节 → `Payloads.Trailer` 变化可检测（实测
     `T_GridChecker_A` 的尾部载荷归入 `AdditionalFiles` 而非 `Trailer`，UE5.0 包无 PayloadToc；`T_Pistol_D`
     的 Trailer 为 782,566 字节，可用于验证者的大样本）。
  6. 新增字段存在性：`ExtrasHash`（如 CDO 的 4 字节 Extras）、`Imports`、`Package`、
     `RawDataHash`/`RawSerialHash` 至少各一例。
  7. 忽略规则/格式化：DiffOptions 忽略后 `HasChanges` 变化；json/markdown 输出结构正确。
  8. CLI 集成（启动已构建 exe 或 `dotnet <dll>`）：`diff --format=json` 有差异退出码 1 且 JSON 可解析；
     同文件退出码 0；`--quiet` 无输出；缺失文件退出码 2。
- 另提供 `tests/smoke/smoke-export.ps1`：遍历 `<repo>\..\Content` 全部 `*.uasset|*.umap` 导出到
  `artifacts/tmp/smoke/`，统计失败清单（不纳入默认 xunit；T3 在交付前跑一次并报告结果）。

## 6. 验收标准（T5 verifier 独立复核）

1. `dotnet build UAssetExporter.sln -c Release` 0 error；`dotnet test` 全绿（或列明 skip）。
2. 三对语料的 diff 报告包含 §1 期望变更（路径 + 值），退出码正确。
3. 篡改测试（自行独立构造，不复用 T3 代码）：翻转 `SM_Rifle`/`SM_Cube` 的 RawExport 数据 1 字节、
   翻转 `T_Pistol_D`（Trailer 782,566B）/`SM_Cube`（Trailer 1,084B）的 Trailer 1 字节、翻转
   `T_GridChecker_A` 的 AdditionalFiles 区 1 字节 → 均能报告差异；未篡改副本 → 无差异。
4. 全 `Content` 冒烟导出无崩溃（记录成功/失败清单，允许已知不支持的少量资产但必须列明）。
5. 向后兼容：旧 YAML 顶层键（AssetPath/AssetClass/EngineVersion/DefaultProperties/Components/Graphs/
   OtherExports/Exports/Imports）仍存在且含义未变；`diff` 不指定新参数的行为不劣于旧版。
6. 代码审查：无 locale 相关格式化、无未捕获异常路径、临时文件并发安全、忽略规则与退出码语义正确。
7. README 与实现一致（lead 负责 README，verifier 检查）。
交付：`artifacts/verify/REPORT-round1.md`（缺陷分级 + 复现命令 + 证据），并给 lead 发消息。

## 7. 非目标（本轮不做）

- 不逆向解码纹理像素/网格顶点（只做内容 hash 保底 + 尺寸，检测得到变化即可）。
- 不做 GUI 自绘 diff 窗口；仍复用 Tortoise/VSCode。
- 不升级 UAssetAPI；不改变 `setup` 注册表键名语义（仅增加 `.umap`）。
- 不引入远程依赖/网络功能；diff 缓存建议记录到 backlog，不阻塞本轮。

## 8. 契约 v2 修订汇总（实现期间冻结，最终交付以此为准）

实现过程中根据实测数据冻结的修订（README 与代码已同步；旧版 §3/§4 中与之冲突的表述作废）：

1. **ExtrasHash 分级**（BP binary 噪音 136 → 1）：
   - `blueprint-detail=minimal`（默认）：仅对**没有任何 Properties 的不透明导出**输出 `ExtrasHash/ExtrasSize`；
     有 Properties 的导出不再输出（其 Extras 多为 K2Node pin/连线字节，含 FName/索引，跨存档重编号会产生大面积伪差异）。
   - `blueprint-detail=full`：所有 Extras 非空的导出都输出 `ExtrasHash/ExtrasSize`（显式选择字节级完整覆盖）。
   - `RawDataHash/RawSerialHash/Package.Payloads` 不受分级影响，始终输出（网格/纹理盲区兜底）。
2. **Blueprint OtherExports 身份**：跳过已由 `Graphs` 覆盖的 `FunctionExport`；`K2Node*`/`EdGraphNode*`
   条目新增 `Owner`（最近外层导出名）；`Graphs` 条目补 `FunctionFlags`。diff 路径形如
   `OtherExports[Name=K2Node_CallFunction_0,Owner=AddPitch]`。
3. **Diff 引擎**：列表身份键优先级 `Owner+Name > Name > Class`，重复身份按出现顺序配对并加 `#2` 序号
   （不再整体退化为下标匹配）；console/text/markdown 增加独立的 “Binary payload changes” 分区
   （数量 + 前 10 条 + N more），JSON 完整不截断；语义分区不含 binary。
4. **CLI/退出码**：legacy GUI 模式退出码恒 0（Tortoise 兼容）；报告模式（`--format/--output/--quiet`）0/1/2；
   `--gui` 强制 GUI，且与 `--format/--output/--quiet` 互斥（同时出现 → 退出码 2）。
5. **解析看门狗**：默认 `UASSET_EXPORTER_TIMEOUT_SECONDS=600`、
   `UASSET_EXPORTER_MAX_MEMORY_MB=max(4096, 70% 可用内存)`（而非固定 4GB，避免误杀峰值 10–27GB 的
   ControlRig 资产）；仅 export/diff 解析阶段启用，`--help/setup` 不启用；超限 exit=2 且消息含 env 名与建议。
6. **忽略规则 glob 语义**：`*` 仅匹配段内字符（不跨 `.`），`?` 段内单字符，`**` 可跨段；
   规则命中某路径段时其子孙路径也忽略（见 README 示例）。
7. **实测事实修正**：DT 变更行为 `Rows["80001"].MeleeDamage` 10→30（90001 两侧均 10）；
   `T_GridChecker_A` 尾部 2,876B 归入 `AdditionalFiles`（Trailer 为 null），Trailer 用例改用
   `T_Pistol_D`(782,566B)/`SM_Cube`(1,084B)。

## 9. Round-1 实现与验证结果（2026-12-03）

- 交付：导出覆盖率兜底（RawData/RawSerial/Extras/Payloads/Package/Imports、AssetClass 修正、
  129 个 PropertyData 类型、确定性格式化、单属性/单导出异常兜底）；内置 Diff 引擎 + CLI
  （console/text/markdown/json、退出码、忽略规则、二进制分区）；解析看门狗；`.umap` 注册；
  xUnit 测试工程（59 用例）+ 全 Content 冒烟脚本；README/help 重写。
- `dotnet build UAssetExporter.sln -c Release`：0 error / 0 warning。
- `dotnet test`：62/62 通过（确定性、三对语料期望、自反性、RawExport/Trailer/AdditionalFiles 篡改检测、`--gui` 互斥/legacy 路径、
  新字段、忽略/格式化、CLI 退出码/看门狗/legacy GUI）。
- 独立验证（`verifier`，不复用实现者自测）：原始 38 项矩阵 37 PASS / 0 FAIL / 1 SKIP（GUI 人工项），
  契约 v2 补充矩阵 W1–W10 在收尾修复后全部 PASS；独立字节篡改 5/5 被准确检测、对照 5/5 无差异；
  三对语料期望、JSON schema、向后兼容（535 个基线资产旧顶层键全保留）、8 资产导出确定性均通过。
- 全 Content 冒烟：536 资产 → 535 成功 / 0 失败 / 1 已知限制
  （`CR_Mannequin_Body.uasset`：UAssetAPI 1.1.0 解析放大 ~10–27GB、~288–322s，基线同样如此；
  看门狗默认 600s/自适应内存下可完成，冒烟按超时计 known limitation）。
- 已知限制（README 已声明）：ControlRig 重资产解析慢/内存大（可用 env 提高看门狗阈值）；
  字节级兜底 hash 在资产重序列化/名字表重编号时可能产生伪差异（`--ignore-payloads` 可只保留语义差异）；
  纹理像素/网格顶点不解码，只做 hash + 大小检测；MovieScene 为通道级摘要。
- 验证证据（本地、不入库）：`artifacts/verify/REPORT-round1.md`、
  `artifacts/verify/round1-evidence/*.json`、`artifacts/tmp/exporter/smoke-final-summary.txt`。

