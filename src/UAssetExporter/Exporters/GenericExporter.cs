using UAssetAPI;
using UAssetAPI.ExportTypes;
using UAssetExporter.Converters;

namespace UAssetExporter.Exporters;

/// <summary>
/// 通用资产导出器，遍历所有 Export 的属性。
/// 契约 A：顶部 Package/Payloads/Imports；每个导出条目带 Extras/RawData/RawSerial 兜底 hash。
/// </summary>
public class GenericExporter : IAssetExporter
{
    public virtual Dictionary<string, object?> Export(UAsset asset, ExportOptions options)
    {
        var resolver = new ReferenceResolver(asset);
        var converter = new PropertyConverter(asset, resolver);
        using var rawReader = new RawByteReader(asset.FilePath);

        var result = new Dictionary<string, object?>
        {
            ["AssetPath"] = AssetExportCommon.GetAssetPath(asset),
            ["AssetClass"] = AssetExportCommon.GetAssetClass(asset, resolver),
            ["EngineVersion"] = asset.GetEngineVersion().ToString(),
        };

        AssetExportCommon.AddPackageInfo(result, asset);
        AssetExportCommon.AddPayloads(result, asset);
        AssetExportCommon.AddImports(result, resolver, options);

        var exports = new List<Dictionary<string, object?>>();

        if (asset.Exports != null)
        {
            foreach (var export in asset.Exports)
            {
                if (export == null) continue;
                if (ShouldSkipExport(AssetExportCommon.SafeExportName(export))) continue;

                try
                {
                    Dictionary<string, object?> entry;
                    if (export is NormalExport normalExport)
                        entry = ExportSingleObject(normalExport, resolver, converter, rawReader, options);
                    else
                        entry = AssetExportCommon.BuildFallbackEntry(export, resolver, rawReader, options, semanticDataCovered: false);

                    exports.Add(entry);
                }
                catch (Exception ex)
                {
                    // 单个导出失败不得让整份导出失败
                    exports.Add(AssetExportCommon.BuildErrorEntry(export, resolver, rawReader, options, ex));
                }
            }
        }

        if (exports.Count > 0)
            result["Exports"] = exports;

        return result;
    }

    protected Dictionary<string, object?> ExportSingleObject(
        NormalExport export,
        ReferenceResolver resolver,
        PropertyConverter converter,
        RawByteReader rawReader,
        ExportOptions options)
    {
        var name = AssetExportCommon.SafeExportName(export);
        var className = AssetExportCommon.SafeClassName(export, resolver);
        var data = new Dictionary<string, object?>
        {
            ["Name"] = name,
            ["Class"] = className,
        };

        var semanticDataCovered = false;

        if (export.Data != null && export.Data.Count > 0)
        {
            var properties = converter.ConvertProperties(export.Data);
            if (properties.Count > 0)
            {
                data["Properties"] = properties;
                semanticDataCovered = true;
            }
        }

        // DataTable 的行数据存储在 Table 属性中，需要额外导出（契约 A：Rows 按键排序）
        if (export is DataTableExport dataTableExport && dataTableExport.Table?.Data != null)
        {
            var rows = new Dictionary<string, object?>();
            foreach (var row in dataTableExport.Table.Data)
            {
                var rowName = SafeRowName(row.Name);
                if (rows.ContainsKey(rowName))
                {
                    var unique = rowName;
                    var counter = 1;
                    while (rows.ContainsKey(unique))
                        unique = rowName + "#" + (counter++).ToString(System.Globalization.CultureInfo.InvariantCulture);
                    rowName = unique;
                }
                try
                {
                    rows[rowName] = converter.ConvertProperties(row.Value);
                }
                catch (Exception ex)
                {
                    rows[rowName] = new Dictionary<string, object?>
                    {
                        ["Error"] = "convert-failed: " + ex.GetType().Name,
                    };
                }
            }

            if (rows.Count > 0)
            {
                data["Rows"] = options.StableOrdering
                    ? new SortedDictionary<string, object?>(rows, StringComparer.Ordinal)
                    : rows;
                semanticDataCovered = true;
            }
        }

        AssetExportCommon.AddExportHashes(data, export, rawReader, semanticDataCovered, options);
        return data;
    }

    protected virtual bool ShouldSkipExport(string name)
    {
        return false;
    }

    private static string SafeRowName(object? name)
    {
        try
        {
            var value = name?.ToString();
            return string.IsNullOrEmpty(value) ? "None" : value;
        }
        catch
        {
            return "None";
        }
    }
}