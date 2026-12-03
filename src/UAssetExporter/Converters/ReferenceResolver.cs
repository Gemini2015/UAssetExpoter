using UAssetAPI;
using UAssetAPI.UnrealTypes;

namespace UAssetExporter.Converters;

/// <summary>
/// 将 FPackageIndex 解析为可读的路径字符串
/// </summary>
public class ReferenceResolver
{
    private readonly UAsset _asset;

    public ReferenceResolver(UAsset asset)
    {
        _asset = asset;
    }

    /// <summary>
    /// 解析 Hard Reference (ObjectProperty) 为 TObjectPtr[path] 格式
    /// </summary>
    public string ResolveHardReference(FPackageIndex index)
    {
        if (index == null || index.Index == 0)
            return "null";

        var path = ResolvePath(index);
        return $"TObjectPtr[{path}]";
    }

    /// <summary>
    /// 解析 Soft Reference 为 TSoftObjectPtr[path] 格式
    /// </summary>
    public string ResolveSoftReference(string? assetPath, string? subPath = null)
    {
        if (string.IsNullOrEmpty(assetPath))
            return "null";

        var result = assetPath;
        if (!string.IsNullOrEmpty(subPath))
            result += $".{subPath}";

        return $"TSoftObjectPtr[{result}]";
    }

    /// <summary>
    /// 解析 FPackageIndex 为完整路径
    /// </summary>
    public string ResolvePath(FPackageIndex index)
    {
        if (index == null || index.Index == 0)
            return "null";

        if (index.IsImport())
            return ResolveImportPath(index);

        if (index.IsExport())
            return ResolveExportPath(index);

        return "null";
    }

    private string ResolveImportPath(FPackageIndex index)
    {
        var import = index.ToImport(_asset);
        if (import == null)
            return $"<unresolved_import:{index.Index.ToString(System.Globalization.CultureInfo.InvariantCulture)}>";

        var parts = new List<string>();
        parts.Add(import.ObjectName.ToString());

        var current = import.OuterIndex;
        while (current != null && current.Index != 0)
        {
            if (current.IsImport())
            {
                var outer = current.ToImport(_asset);
                if (outer == null) break;
                parts.Add(outer.ObjectName.ToString());
                current = outer.OuterIndex;
            }
            else
            {
                break;
            }
        }

        parts.Reverse();
        return string.Join(".", parts);
    }

    private string ResolveExportPath(FPackageIndex index)
    {
        var export = index.ToExport(_asset);
        if (export == null)
            return $"<unresolved_export:{index.Index.ToString(System.Globalization.CultureInfo.InvariantCulture)}>";

        return export.ObjectName.ToString();
    }

    /// <summary>
    /// 获取 Export 的类名
    /// </summary>
    public string GetExportClassName(FPackageIndex classIndex)
    {
        if (classIndex == null || classIndex.Index == 0)
            return "Object";

        if (classIndex.IsImport())
        {
            var import = classIndex.ToImport(_asset);
            return import?.ObjectName.ToString() ?? "Unknown";
        }

        if (classIndex.IsExport())
        {
            var export = classIndex.ToExport(_asset);
            return export?.ObjectName.ToString() ?? "Unknown";
        }

        return "Unknown";
    }

    /// <summary>
    /// 获取所有 Import 条目的路径列表（去重 + Ordinal 排序，契约 A 确定性要求）
    /// </summary>
    public List<string> GetAllImportPathsSortedDistinct()
    {
        return GetAllImportPaths()
            .Where(p => !string.IsNullOrEmpty(p) && p != "None")
            .Distinct(StringComparer.Ordinal)
            .OrderBy(p => p, StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>
    /// 获取所有 Import 条目的路径列表（外部依赖）
    /// </summary>
    public List<string> GetAllImportPaths()
    {
        var paths = new List<string>();
        if (_asset.Imports == null) return paths;

        for (int i = 0; i < _asset.Imports.Count; i++)
        {
            var import = _asset.Imports[i];
            // 构建完整路径
            var parts = new List<string>();
            parts.Add(import.ObjectName.ToString());

            var current = import.OuterIndex;
            while (current != null && current.Index != 0)
            {
                if (current.IsImport())
                {
                    var outer = current.ToImport(_asset);
                    if (outer == null) break;
                    parts.Add(outer.ObjectName.ToString());
                    current = outer.OuterIndex;
                }
                else break;
            }

            parts.Reverse();
            paths.Add(string.Join(".", parts));
        }

        return paths;
    }
}
