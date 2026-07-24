# UAssetExporter

将 Unreal Engine 的 `.uasset` 文件导出为可读的 YAML 格式，便于版本对比和内容审查。

## 功能特性

- 导出 uasset 为结构化 YAML，支持属性、DataTable、蓝图节点等
- diff 两个 uasset 文件，自动调用外部 diff 工具展示差异
- 完整覆盖对游戏逻辑有影响的数据，确保 uasset 变更不会静默丢失

### 导出覆盖范围

| 数据类型 | 导出方式 |
|---------|---------|
| Export 对象属性 | 完整序列化为 YAML |
| DataTable 行数据 | 完整序列化 |
| 蓝图节点（K2Node/EdGraph） | 完整输出属性（含连线） |
| 蓝图字节码 | BytecodeHash（Full 模式额外输出节点类型列表） |
| Import Table（外部依赖） | 完整路径列表 |
| 非 NormalExport 块 | MD5 hash 兜底 |
| 大字节数组 / 未知二进制属性 | MD5 hash |

## 命令行用法

### export — 导出为 YAML

```
UAssetExporter export --asset=<path> --output=<path> [--blueprint-detail=<level>] [--engine-version=<ver>]
```

### diff — 比较两个 uasset 文件

```
UAssetExporter diff --base=<path> --mine=<path> [--blueprint-detail=<level>] [--engine-version=<ver>]
```

### 参数说明

| 参数 | 说明 | 默认值 |
|------|------|--------|
| `--asset=<path>` | uasset 文件路径（export 用） | - |
| `--output=<path>` | 输出 YAML 文件路径（export 用） | - |
| `--base=<path>` | 基准 uasset 文件路径（diff 用） | - |
| `--mine=<path>` | 当前 uasset 文件路径（diff 用） | - |
| `--blueprint-detail=<level>` | 蓝图详细程度：`minimal` \| `full` | `minimal` |
| `--engine-version=<ver>` | UE 版本：5.0 - 5.6 | `5.6` |

#### --blueprint-detail 模式区别

- **minimal**：字节码输出 NodeCount + BytecodeSize + BytecodeHash，能检测变化但不展示细节
- **full**：字节码额外输出全部节点类型列表，可看到具体变化

### 示例

```bash
# 导出为 YAML
UAssetExporter export --asset=BP_Character.uasset --output=BP_Character.yaml
UAssetExporter export --asset=BP_Character.uasset --output=BP_Character.yaml --blueprint-detail=full

# 比较两个版本的差异
UAssetExporter diff --base=BP_Character_old.uasset --mine=BP_Character_new.uasset
```

## 编译方法

需要 [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0)。

```bash
# Debug 编译
dotnet build src/UAssetExporter/UAssetExporter.csproj

# Release 编译（自包含，无需目标机器安装 .NET）
dotnet publish src/UAssetExporter/UAssetExporter.csproj -c Release -r win-x64 --self-contained
```

编译产物位于 `src/UAssetExporter/bin/` 对应目录下。
