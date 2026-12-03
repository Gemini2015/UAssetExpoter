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
│   ├── IgnoreAndFormatTests.cs     # 契约 §5.7 忽略规则/格式化（含 binary 分组、Owner+Name 身份路径）
│   └── CliTests.cs                 # 契约 §5.8 CLI 集成与退出码（含 legacy GUI、--gui 互斥/接线、watchdog 环境变量）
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
- 单资产默认超时 90s（正常资产 <2s）。`Characters\Mannequins\Rigs\CR_Mannequin_Body.uasset`（16.27MB
  ControlRig，UAssetAPI 已知慢资产，实测约 288~322s）列入 `-KnownHangAssets`，超时只记 known-hang 不算失败。
- 每次运行会清空 `artifacts/tmp/smoke/`（脚本已校验该目录必须在 `<repo>\artifacts\tmp` 下）。
- `-KnownLimitationAssets` 默认列入 5 个 ControlRig 资产；实测当前构建下只有
  `CR_Mannequin_Body.uasset` 超过 90s（记为 known-limitation），另外 4 个可在 90s 内正常导出
  （成功时正常计入“成功”），不会误报为失败。

## 最近一次验证结果（2026-12-03，最终交付）

- `dotnet test tests\UAssetExporter.Tests\UAssetExporter.Tests.csproj --no-build`：
  **62 通过 / 0 失败 / 0 跳过**（约 16s）。
  （T5 Minor 修复后追加 3 个 `--gui` 回归：`--gui --format` / `--gui --output` 互斥 exit=2，
  `--gui` + `UASSET_EXPORTER_DISABLE_GUI=1` 走 GUI 路径 exit=0 且输出 `Base YAML:`。）
- 全量 smoke（`tests/smoke/smoke-export.ps1`）：536 个 `*.uasset|*.umap`，
  **成功 535 / 失败 0 / known-limitation 1**，耗时 482.2s。
  - known-limitation：`Characters\Mannequins\Rigs\CR_Mannequin_Body.uasset`
    （16.27MB ControlRig，UAssetAPI 解析慢，实测约 288~322s；90s 超时后杀进程树，不算失败）。
  - 结果文件：`artifacts/tmp/smoke/smoke-result.txt`（535 个 YAML 产物，0 个空文件）。