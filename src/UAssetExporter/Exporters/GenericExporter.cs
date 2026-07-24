using System.Security.Cryptography;
using UAssetAPI;
using UAssetAPI.ExportTypes;
using UAssetAPI.PropertyTypes.Structs;
using UAssetExporter.Converters;

namespace UAssetExporter.Exporters;

/// <summary>
/// 通用资产导出器，遍历所有 Export 的属性
/// </summary>
public class GenericExporter : IAssetExporter
{
    public virtual Dictionary<string, object?> Export(UAsset asset, ExportOptions options)
    {
        var resolver = new ReferenceResolver(asset);
        var converter = new PropertyConverter(asset, resolver);

        var result = new Dictionary<string, object?>
        {
            ["AssetPath"] = GetAssetPath(asset),
            ["AssetClass"] = GetAssetClass(asset, resolver),
            ["EngineVersion"] = asset.GetEngineVersion().ToString(),
        };

        var exports = new List<Dictionary<string, object?>>();

        foreach (var export in asset.Exports)
        {
            if (export is NormalExport normalExport)
            {
                var exportData = ExportSingleObject(normalExport, resolver, converter);
                if (exportData != null)
                    exports.Add(exportData);
            }
            else
            {
                // 非 NormalExport（如 RawExport）：输出 hash 兜底
                var rawData = ExportRawObject(export, resolver);
                if (rawData != null)
                    exports.Add(rawData);
            }
        }

        if (exports.Count > 0)
            result["Exports"] = exports;

        // Import Table：导出外部依赖列表
        var imports = resolver.GetAllImportPaths();
        if (imports.Count > 0)
            result["Imports"] = imports;

        return result;
    }

    protected Dictionary<string, object?>? ExportSingleObject(
        NormalExport export,
        ReferenceResolver resolver,
        PropertyConverter converter)
    {
        var name = export.ObjectName.ToString();

        // 跳过编辑器专用的元数据对象
        if (ShouldSkipExport(name))
            return null;

        var className = resolver.GetExportClassName(export.ClassIndex);
        var data = new Dictionary<string, object?>
        {
            ["Name"] = name,
            ["Class"] = className,
        };

        if (export.Data != null && export.Data.Count > 0)
        {
            var properties = converter.ConvertProperties(export.Data);
            if (properties.Count > 0)
                data["Properties"] = properties;
        }

        // DataTable 的行数据存储在 Table 属性中，需要额外导出
        if (export is DataTableExport dataTableExport && dataTableExport.Table?.Data != null)
        {
            var rows = new Dictionary<string, object?>();
            foreach (var row in dataTableExport.Table.Data)
            {
                var rowName = row.Name.ToString();
                var rowData = converter.ConvertProperties(row.Value);
                rows[rowName] = rowData;
            }
            if (rows.Count > 0)
                data["Rows"] = rows;
        }

        return data;
    }

    protected virtual bool ShouldSkipExport(string name)
    {
        return false;
    }

    private Dictionary<string, object?>? ExportRawObject(Export export, ReferenceResolver resolver)
    {
        var name = export.ObjectName.ToString();
        if (ShouldSkipExport(name))
            return null;

        var className = resolver.GetExportClassName(export.ClassIndex);
        var data = new Dictionary<string, object?>
        {
            ["Name"] = name,
            ["Class"] = className,
        };

        // 对 Extras 字段计算 hash
        if (export.Extras != null && export.Extras.Length > 0)
        {
            var hash = MD5.HashData(export.Extras);
            data["DataHash"] = $"md5[{Convert.ToHexString(hash).ToLower()}]";
        }

        return data;
    }

    private string GetAssetPath(UAsset asset)
    {
        // UE5 中 FolderName 字段存储的是包的完整路径
        var folderName = asset.FolderName?.ToString();
        if (!string.IsNullOrEmpty(folderName) && folderName != "None" && folderName.StartsWith("/"))
            return folderName;

        // 回退：从文件路径推断
        return Path.GetFileNameWithoutExtension(asset.FilePath) ?? "Unknown";
    }

    private string GetAssetClass(UAsset asset, ReferenceResolver resolver)
    {
        if (asset.Exports.Count > 0)
        {
            var mainExport = asset.Exports[0];
            return resolver.GetExportClassName(mainExport.ClassIndex);
        }
        return "Unknown";
    }
}
