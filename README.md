# UAssetExporter

将 Unreal Engine 的 `.uasset` 文件导出为可读的 YAML 格式，便于版本对比和内容审查。

## 功能特性

- 导出 uasset 为结构化 YAML，支持属性、DataTable、蓝图节点等
- diff 两个 uasset 文件，自动调用外部 diff 工具展示差异
- 一键注册为 TortoiseSVN / TortoiseGit 的 .uasset diff viewer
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

## 快速开始

### 安装配置

双击 `UAssetExporter.exe`（或执行 `UAssetExporter setup`），自动注册为 TortoiseSVN / TortoiseGit 的 `.uasset` diff viewer。配置成功后会弹出提示框。

配置完成后，在 TortoiseSVN/TortoiseGit 中对 `.uasset` 文件执行 diff 操作时，会自动调用本工具进行比较。

## 命令行用法

### setup — 注册为 Tortoise diff 工具

```
UAssetExporter setup
```

双击 exe 等同于执行此命令。会将以下命令写入注册表：

```
"<exe路径>" diff --base %base --mine %mine
```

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

# Release 编译 + 打包（推荐）
publish.bat
```

`publish.bat` 会执行自包含 Release 编译，并将产物和 README 打包为 `publish/UAssetExporter.zip`。

## 技术架构

| 组件 | 说明 |
|------|------|
| [UAssetAPI](https://github.com/atenfyr/UAssetAPI) | .uasset 文件解析库，支持 UE4/UE5 |
| [YamlDotNet](https://github.com/aaubry/YamlDotNet) | YAML 序列化 |
| [docopt.net](https://github.com/docopt/docopt.net) | 命令行参数解析 |
| .NET 8 | 运行时，发布时自包含无需用户安装 |

## License

[MIT](LICENSE)
