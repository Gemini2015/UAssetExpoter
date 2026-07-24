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
        }

        if (exports.Count > 0)
            result["Exports"] = exports;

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
        // 跳过编辑器 metadata
        if (name.StartsWith("EdGraph_", StringComparison.Ordinal))
            return true;
        if (name == "EdGraphSchema_K2")
            return true;

        return false;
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
