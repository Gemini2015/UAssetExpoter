using UAssetAPI;
using UAssetAPI.ExportTypes;

namespace UAssetExporter.Exporters;

/// <summary>
/// 根据资产类型选择合适的导出器
/// </summary>
public static class AssetExporterFactory
{
    public static IAssetExporter Create(UAsset asset)
    {
        // 动画蓝图优先：需要额外输出 StateMachines 语义节（动画状态机图 / 过渡连线）。
        if (IsAnimBlueprint(asset))
            return new AnimBlueprintExporter();

        // 优先检查主 Export 的类型
        if (asset.Exports.Count > 0)
        {
            var mainExport = asset.Exports[0];

            // ClassExport 表明是蓝图生成类
            if (mainExport is ClassExport)
                return new BlueprintExporter();

            // 检查主 Export 的 ClassIndex 来判断资产类型
            if (mainExport.ClassIndex.IsImport())
            {
                var classImport = mainExport.ClassIndex.ToImport(asset);
                var className = classImport?.ObjectName.ToString() ?? "";

                // Blueprint 相关类型
                if (className is "Blueprint" or "WidgetBlueprint" or "AnimBlueprint")
                    return new BlueprintExporter();
            }
        }

        // 检查是否有 ClassExport（BlueprintGeneratedClass 的实际导出）
        foreach (var export in asset.Exports)
        {
            if (export is ClassExport)
                return new BlueprintExporter();
        }

        // 检查是否有 Default__xxx_C 模式的导出（Blueprint CDO）
        bool hasCDO = false;
        bool hasBlueprintExport = false;
        foreach (var export in asset.Exports)
        {
            var name = export.ObjectName.ToString();
            if (name.StartsWith("Default__") && name.EndsWith("_C"))
                hasCDO = true;

            if (export.ClassIndex.IsImport())
            {
                var classImport = export.ClassIndex.ToImport(asset);
                var className = classImport?.ObjectName.ToString() ?? "";
                if (className is "Blueprint" or "WidgetBlueprint" or "AnimBlueprint")
                    hasBlueprintExport = true;
            }
        }

        if (hasCDO && hasBlueprintExport)
            return new BlueprintExporter();

        return new GenericExporter();
    }

    /// <summary>资产里是否存在 UAnimBlueprint（AnimBlueprint）或动画蓝图生成类导出。</summary>
    private static bool IsAnimBlueprint(UAsset asset)
    {
        if (asset.Exports == null) return false;

        foreach (var export in asset.Exports)
        {
            if (export == null) continue;
            string className = SafeClassName(asset, export);
            if (className == "AnimBlueprint" || className == "AnimBlueprintGeneratedClass")
                return true;
        }

        return false;
    }

    private static string SafeClassName(UAsset asset, Export export)
    {
        try
        {
            if (export.ClassIndex == null) return string.Empty;
            if (export.ClassIndex.IsImport())
                return export.ClassIndex.ToImport(asset)?.ObjectName.ToString() ?? string.Empty;
            if (export.ClassIndex.IsExport())
                return export.ClassIndex.ToExport(asset)?.ObjectName.ToString() ?? string.Empty;
        }
        catch (Exception)
        {
            return string.Empty;
        }

        return string.Empty;
    }
}