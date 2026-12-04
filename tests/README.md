# 测试工程与语料（T3）

本目录是 `UAssetExporter` 的 xUnit 测试工程（`UAssetExporter.Tests`）与测试语料，
对应 `docs/iteration-1.md` §5 契约 C。

## 目录

```
tests/
├── README.md                       # 本文件
├── fixtures/                       # 测试夹具（uasset 二进制，禁止修改）
│   ├── BP_CameraGlitch_old.uasset
│   ├── BP_CameraGlitch_new.uasset
│   ├── DT_Items_old.uasset
│   ├── DT_Items_new.uasset
│   ├── BP_Player_10001_1.uasset
│   ├── BP_Player_10001_2.uasset
│   ├── ABP_10001_old.uasset   # 旧版本 ABP（动画状态机）
│   ├── ABP_10001_new.uasset   # 新版本 ABP
│   ├── CR_10003_old.uasset    # 旧版本 ControlRig（RigVM 安全解析）
│   ├── CR_10003_new.uasset    # 新版本 ControlRig
│   ├── SM_Cube.uasset
│   └── T_GridChecker_A.uasset
├── UAssetExporter.Tests/           # xUnit 测试工程
│   ├── TestPaths.cs                # 夹具/临时目录定位（从输出目录向上找 UAssetExporter.sln）
│   ├── ExportHarness.cs            # 加载 + 选择导出器 + ExportSerializer.SerializeYaml
│   ├── ExportGraph.cs              # 导出字典的递归检索辅助
│   ├── DeterminismTests.cs         # 契约 §5.1 确定性
│   ├── KnownDifferencesTests.cs    # 契约 §5.2 三对语料已知差异
│   ├── ReflexivityTests.cs         # 契约 §5.3 自反性
│   ├── TamperDetectionTests.cs     # 契约 §5.4/§5.5 盲区兜底（篡改字节）
│   ├── NewFieldsTests.cs           # 契约 §5.6 新增字段存在性
│   ├── IgnoreAndFormatTests.cs     # 忽略规则/格式化/精简-完整模式（含 binary 分组、Owner+Name 身份路径）
│   ├── DiffModeTests.cs            # --diff-mode 分类规则、JSON 双模式口径、两栏 HTML 标记
│   ├── GraphExtractorTests.cs / GraphDiffTests.cs / GraphHtmlReportTests.cs / GraphCliTests.cs
│   ├── AnimGraphTests.cs           # ABP 图提取、StateMachines 语义、真实对无伪差异、变体检出
│   ├── SafeParseTests.cs / SafeParseEquivalenceTests.cs / SafeParseDegradationTests.cs
│   ├── SafeParseControlRigTests.cs / SafeParseControlRigCliTests.cs  # CR 安全解析/等价性/降级
│   ├── PresentationSnapshotTests.cs  # S1 结构化快照：gzip 解码/schema/rawRef/噪声/确定性/CLI 接线
│   └── CliTests.cs                 # CLI 集成与退出码（含 legacy GUI、--gui 互斥/接线、watchdog 环境变量）
├── ../tools/graph-viewer/test/     # 前端结构化双栏纯函数单测（node --test）
│   └── structured.test.mjs         # path 解析/实体键/树构建/快照解码/友好值
└── smoke/
    └── smoke-export.ps1            # 全 Content 冒烟导出脚本（不纳入 xunit）
```

## 夹具来源

夹具均为 **UE 模板/演示工程语料**，从本仓库旁的 UE 工程目录（`<repo>\..`）复制，
复制后不再修改：

| 夹具 | 来源 | 用途 |
|---|---|---|
| `BP_CameraGlitch_old.uasset` / `_new.uasset` | `..\tests\`（演示工程 diff 语料） | 已知差异（`GlitchPostProcessMaterial`、新增 `DesaturationPostProcessMaterial`）、确定性、CLI |
| `BP_Player_10001_1.uasset` / `2.uasset` | `..\tests\` | 已知差异（`EnergySprintDrain` 25→10、删除 `SprintRechargeAmount`）、ExtrasHash 兜底 |
| `DT_Items_old.uasset` / `_new.uasset` | `..\tests\` | 已知差异（`Rows["80001"].MeleeDamage` 10→30；计划初稿写 90001 是笔误，lead 已修订）、DataTable 确定性 |
| `SM_Cube.uasset` | `..\Content\LevelPrototyping\Meshes\` | RawExport 数据区篡改 → `RawDataHash`；Trailer 载荷篡改 → `Payloads.Trailer`；RawSerialHash/ExtrasHash |
| `T_GridChecker_A.uasset` | `..\Content\LevelPrototyping\Textures\` | 纹理内联载荷篡改 → `Payloads.AdditionalFiles` |
| `ABP_10001_old.uasset` / `_new.uasset` | 内部项目真实语料 相邻两个版本 | ABP 动画状态机图提取（60 图/277 节点）、`StateMachines` 语义无伪差异、图 diff 真实变更 |
| `CR_10003_old.uasset` / `_new.uasset` | 内部项目真实语料 相邻两个版本 | ControlRig 安全解析（RigVM 病态类回退 + 语义 diff 成功）、安全/全量解析等价性 |

SHA256（复制时的校验值，可用于确认夹具未被篡改）：

```
BP_CameraGlitch_old.uasset B809778161DFAFC8592DA3A4A8512DBDDFF7F3E8B01F9B7FA1B9AAD464DDB45E
BP_CameraGlitch_new.uasset EF47E5227BF460B47B4D6293F5E3D596C128E57C176879113C6BB9222E7085A5
DT_Items_old.uasset        537C76BB6BA5A21EA91AE34B70BDE9A0B146A7B74F6063388B596CBBF58ECB7D
DT_Items_new.uasset        F9E0EF1220676458B1A7C5F0E0FC3BE8808EBC190B5736EDDD5C03CF855F957D
BP_Player_10001_1.uasset   08C5BA699BE0520AD6B2BEEB0AADF8B7DC94664CF83B39D6EB688194789FD766
BP_Player_10001_2.uasset   36C28B2C7AED3CEA9ACE49426AA5FC2A98CC0F32535B8581B37BF0E9A6103B5B
SM_Cube.uasset             4680317A8C87F983E077F6C0A6B93FFAA0BA4DBDDBC810960D4553E6AD380A89
T_GridChecker_A.uasset     BB8334767064B107EC4F4407EF1365E8B9E2DFEFF5984E66D4A6232254DDD02A
ABP_10001_old.uasset       9C3182CDD1D81386B57F60A2EA959849A7D4EFE55279B99AFC8A804DE245994F
ABP_10001_new.uasset       6ACC82B7E69D9ABED6D76FDA65BBA17E1A08665087BD44C1F7DCF8E8BAE5055E
CR_10003_old.uasset        7DD009DB47A97E555FA004606DB50DCC3DD5F39D28CF0875B45CB1825D30ED4A
CR_10003_new.uasset        4E9302A234C54588BD9AEA8A2B534C70E051011CEC73EC3682179037C74A3D00
```

## 运行方式

```powershell
# 全部测试（会同时构建主工程；测试内 CLI 用例直接运行 src\UAssetExporter\bin\Debug\net8.0\UAssetExporter.dll）
dotnet test tests\UAssetExporter.Tests\UAssetExporter.Tests.csproj -v m

# 只跑某一类
dotnet test tests\UAssetExporter.Tests\UAssetExporter.Tests.csproj --filter "FullyQualifiedName~DeterminismTests"
```

- 测试临时产物只写 `artifacts/tmp/xunit/<用例名>-<guid>/`（`artifacts/` 已在 `.gitignore` 中）。
- 夹具缺失时用例会以明确的 `FileNotFoundException` 失败，并提示本文件位置；正常检出不会缺失。
- 整个测试套目标 <60s（BP_Player 408KB，逐用例会走导出缓存，只有确定性/自反性用例做两次独立导出）。

## 篡改测试原理（契约 §5.4 / §5.5）

测试**不修改 `tests/fixtures/` 中的夹具本体**：每个用例先把夹具复制到
`artifacts/tmp/xunit/...` 唯一临时目录，再在副本上翻转 1 个字节，最后分别导出原件与副本，
用 `DiffEngine.Compare` 断言差异被检测到（`IsBinary == true` 且路径命中 `Payloads.*` /
`RawDataHash` / `RawSerialHash`）。

字节定位（由 UAssetAPI 读取的包结构推导，实测有效）：

| 用例 | 目标区域 | 偏移计算 |
|---|---|---|
| `SM_Cube` RawExport 数据 | 主网格 `RawExport.Data` | `SerialOffset + SerialSize - 1`（取 Data 长度最大的 RawExport） |
| `SM_Cube` Trailer | 包级 Trailer（1,084 字节） | `fileLength - AdditionalFiles.Length - Trailer.Length + k` |
| `T_GridChecker_A` AdditionalFiles | 包级 AdditionalFiles（2,876 字节，纹理内联数据） | `fileLength - AdditionalFiles.Length + k` |

> **实测契约修正（2026-12-03，lead 已确认）**：`T_GridChecker_A.uasset` 是 UE5.0 包
> （无 PayloadToc），尾部 2,876 字节被 UAssetAPI 归入 `asset.AdditionalFiles`，
> **`asset.Trailer` 为 null**，因此契约 §5.5 中“T_GridChecker_A 翻转 Trailer”无法按字面执行；
> 用例改为翻转其 AdditionalFiles 区并断言 `Payloads.AdditionalFiles` 变化，
> 另用 `SM_Cube`（Trailer=1,084 字节）覆盖 `Payloads.Trailer` 变化。
> 两个用例都能证明“包级载荷变更不再静默”。

若某次字节翻转导致 UAssetAPI 解析失败（当前两个用例均不会），
则用例失败信息会给出偏移与异常；可换载荷区中部偏移重试，仍不行则将该用例标记 skip 并在
`artifacts/tmp/smoke/smoke-result.txt`/报告中说明。

## 全 Content 冒烟

```powershell
pwsh -NoProfile -File tests\smoke\smoke-export.ps1
```

递归 `<repo>\..\Content` 下全部 `*.uasset` / `*.umap`（跳过 `bin/obj`），逐个调用
Debug 版导出器导出到 `artifacts/tmp/smoke/`，单个失败不中断，最后把成功/失败/known-hang 统计与清单写到
`artifacts/tmp/smoke/smoke-result.txt`。

脚本的进程管理约定（2026-12-03 修复，避免悬挂子进程/误报）：

- 运行前把 `src\UAssetExporter\bin\Debug\net8.0` 复制到 `artifacts/tmp/smoke-exporter/` 快照并从快照运行，
  避免其他 agent 构建替换 DLL 造成 `FileLoadException (0x80070020)` 假失败，也避免冒烟进程长期持有构建输出写锁。
- 每个资产用 `Process.Start` + `WaitForExit(timeoutMs)`；超时先 `taskkill /T /F` 杀进程树、再
  `Kill(entireProcessTree: true)` 兜底，记为 `TIMEOUT`（已知慢资产记 `KNOWN-HANG`）。
- 单资产默认超时 90s（正常资产 <2s）。`Characters\Mannequins\Rigs\CR_Mannequin_Body.uasset`（17MB ControlRig）
  在第四轮安全解析后实测约 13.4s / 峰值 323MB（旧版约 288–322s / 10GB+），已可正常导出；脚本中历史
  `-KnownHangAssets` 名单保留但不再触发。
- 每次运行会清空 `artifacts/tmp/smoke/`（脚本已校验该目录必须在 `<repo>\artifacts\tmp` 下）。
- `-KnownLimitationAssets` 名单保留作兼容；第四轮后 5 个 ControlRig 资产均可在 90s 内正常导出。

## 最近一次验证结果（2026-12-04，第五轮 P0「结构化双栏」交付）

- `dotnet test tests\UAssetExporter.Tests\UAssetExporter.Tests.csproj --nologo -v q`：
  **188 通过 / 0 失败 / 0 跳过**（174 基线 + 14 新增：S1 快照 schema/rawRef/噪声/确定性/CLI 接线；
  资源预算用例已按用户确认上调至 170,000B，实测 166,367B）。
- 前端纯函数单测：`cd tools/graph-viewer && node --test test/structured.test.mjs` —— **19/19 通过**。
- 真实语料端到端（相邻两个版本，内部项目真实语料；`--format=html`）：
  - ABP_10001：默认结构化双栏（126 行 / 11 实体组，默认激活 semantic tab）；`presentation` 9 实体 /
    46 个变更 4 元组 / 559 节点（gzip 2,468B → base64 3,292 字符）；报告 1,167,826B（+4.69%，快照仅 +0.30%）；
    生成约 2.3s；展开完整对象（深度链接）headless 验证通过。
  - CR_10001：结构化双栏 190 行 / 39 实体组；`presentation` 151 实体 / 803 个 4 元组 / 1,662 节点
    （gzip 8,276B → base64 11,036 字符）；报告 503,194B（+13.47%，快照仅 +2.24%）；生成约 2.3s。
  - 平铺两栏回归：`.dl-row/.sem-row` 各 79（ABP）/803（CR）条；稳定标记与文案全部保留。
  - 无语义差异报告自动回退概览；`--format=json` 无 presentation 字段（旧契约不变）；
    `--tortoise` 报告同样内嵌可解压快照、exit=0。
- 大 ControlRig / ABP 图提取 / CR 安全解析等既有能力回归全绿。
- 证据：`artifacts/tmp/lead-recon/round5/acceptance-summary.json`（20 项全 PASS）、
  `artifacts/tmp/frontend/REPORT.md`、`artifacts/tmp/backend/REPORT.md`、`artifacts/tmp/verify/round5/REPORT.md`。