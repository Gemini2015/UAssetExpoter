# UAssetExporter

将 Unreal Engine 的 `.uasset` 文件导出为可读的 YAML 格式，便于版本对比和内容审查。

## 命令行用法

```
UAssetExporter export --asset=<path> --output=<path> [--blueprint-detail=<level>] [--engine-version=<ver>]
```

### 参数说明

| 参数 | 说明 | 默认值 |
|------|------|--------|
| `--asset=<path>` | uasset 文件路径（必须） | - |
| `--output=<path>` | 输出 YAML 文件路径（必须） | - |
| `--blueprint-detail=<level>` | 蓝图详细程度：`minimal` \| `full` | `minimal` |
| `--engine-version=<ver>` | UE 版本：5.0 - 5.6 | `5.6` |

### 示例

```bash
UAssetExporter export --asset=BP_Character.uasset --output=BP_Character.yaml
UAssetExporter export --asset=BP_Character.uasset --output=BP_Character.yaml --blueprint-detail=full --engine-version=5.4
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
